using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace PeakGraffiti;

internal sealed class StickerSync : IDisposable
{
    private const byte Code = 183;
    private const string Protocol = "ruangfafa.graffiti.1";
    private const int Thumbnail = 48, Window = 8;
    private enum Kind { Hello, Reply, Place, Request, Block, Fade }

    private sealed class Download
    {
        internal Media Media;
        internal StickerTransfer Transfer;
        internal double Retry;
    }

    private sealed class Upload
    {
        internal int Actor, Left;
        internal Media Media;
        internal FileStream Stream;
    }

    private sealed class Waiting
    {
        internal Spray Spray;
        internal double Retry;
    }

    private readonly List<Spray> sprays;
    private readonly Transform parent;
    private readonly Action<string> warn;
    private readonly MeshSurface surfaces;
    private readonly string folder;
    private readonly HashSet<int> peers = new();
    private readonly Dictionary<(int actor, Guid asset), Download> files = new();
    private readonly Queue<Upload> sends = new();
    private readonly Queue<(int actor, object[] message)> inbox = new();
    private readonly List<(int actor, Guid asset)> unused = new();
    private readonly List<Waiting> waiting = new();
    private LoadBalancingClient client;
    private Room room;
    private int scene, sequence;
    private string level;
    private double hello, sendAt;
    private bool online => room != null;

    internal StickerSync(List<Spray> sprays, Transform parent, Action<string> warn)
    {
        this.sprays = sprays;
        this.parent = parent;
        this.warn = warn;
        surfaces = new MeshSurface(warn);
        folder = Path.Combine(Application.temporaryCachePath, "PEAK-Graffiti", Guid.NewGuid().ToString("N"));
    }

    private bool Send(int actor, Kind kind, params object[] args)
    {
        var options = actor > 0 ? new RaiseEventOptions { TargetActors = new[] { actor } } :
            new RaiseEventOptions { Receivers = ReceiverGroup.Others };
        return PhotonNetwork.RaiseEvent(Code, new object[] { Protocol, level, (int)kind, args },
            options, SendOptions.SendReliable);
    }

    private void Receive(EventData data)
    {
        if (!online || data.Code != Code || data.Sender <= 0 || data.Sender == PhotonNetwork.LocalPlayer.ActorNumber ||
            data.CustomData is not object[] msg || msg.Length != 4 || msg[0] as string != Protocol ||
            msg[1] as string != level || msg[2] is not int || msg[3] is not object[] || inbox.Count >= 256) return;
        inbox.Enqueue((data.Sender, msg));
    }

    private static byte[] Snapshot(Texture texture)
    {
        var old = RenderTexture.active;
        var rt = RenderTexture.GetTemporary(Thumbnail, Thumbnail, 0, RenderTextureFormat.ARGB32);
        var thumb = new Texture2D(Thumbnail, Thumbnail, TextureFormat.RGBA32, false);
        try
        {
            Graphics.Blit(texture, rt);
            RenderTexture.active = rt;
            thumb.ReadPixels(new Rect(0, 0, Thumbnail, Thumbnail), 0, 0, false);
            return thumb.GetRawTextureData();
        }
        finally
        {
            RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(rt);
            Object.Destroy(thumb);
        }
    }

    internal void Commit(Spray spray, float duration)
    {
        spray.Duration = duration;
        spray.Sequence = ++sequence;
        spray.Actor = online ? PhotonNetwork.LocalPlayer.ActorNumber : 0;
        spray.Timestamp = online ? PhotonNetwork.ServerTimestamp : Environment.TickCount;
        sprays.Add(spray);
        Sort();
        foreach (int actor in peers) Announce(spray, actor);
    }

    private void Sort() => sprays.Sort((a,b) => StickerOrder.Compare(a.Timestamp, a.Actor, a.Sequence,
        b.Timestamp, b.Actor, b.Sequence));

    private void Announce(Spray spray, int actor)
    {
        if (spray.Remote || !spray.Alive || spray.Lifetime.Fading || !spray.Media.Texture) return;
        try
        {
            var file = new FileInfo(spray.Media.Path);
            if (!file.Exists || file.LastWriteTimeUtc.Ticks != spray.Media.Stamp) return;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            spray.Placement.Write(writer);
            Send(actor, Kind.Place, spray.Sequence, spray.Timestamp, spray.Duration, spray.Media.Id.ToByteArray(),
                (int)StickerTransfer.Format(file.Name), file.Length, stream.ToArray(), Snapshot(spray.Media.Texture));
        }
        catch (Exception e) { warn(e.Message); }
    }

    internal void Fade(Spray spray)
    {
        foreach (int actor in peers) Send(actor, Kind.Fade, spray.Sequence, PhotonNetwork.ServerTimestamp);
    }

    private static double Age(int timestamp) =>
        Math.Max(0, unchecked(PhotonNetwork.ServerTimestamp - timestamp) / 1000d);

    private void Place(int actor, object[] args, double now)
    {
        if (args.Length != 8 || args[0] is not int seq || args[1] is not int time ||
            args[2] is not float duration || !(duration >= 1 && duration < float.PositiveInfinity) ||
            args[3] is not byte[] id || id.Length != 16 || args[4] is not int format || format < 1 || format > 3 ||
            args[5] is not long total || total <= 0 || args[6] is not byte[] pose || pose.Length != 84 ||
            args[7] is not byte[] pixels || pixels.Length != Thumbnail * Thumbnail * 4 ||
            sprays.Exists(s => s.Actor == actor && s.Sequence == seq) ||
            waiting.Exists(w => w.Spray.Actor == actor && w.Spray.Sequence == seq)) return;
        double age = Age(time);
        if (age >= duration + 5) return;
        using var reader = new BinaryReader(new MemoryStream(pose));
        var placement = new Placement(reader);
        var key = (actor, new Guid(id));
        if (!files.TryGetValue(key, out var file))
        {
            var transfer = new StickerTransfer(folder, (byte)format, total);
            var thumb = new Texture2D(Thumbnail, Thumbnail, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            thumb.LoadRawTextureData(pixels);
            thumb.Apply(false, true);
            file = new Download { Media = new Media(thumb, warn), Transfer = transfer };
            files.Add(key, file);
        }
        var spray = new Spray(file.Media)
        {
            Remote = true, Actor = actor, Timestamp = time, Sequence = seq, Duration = duration,
            Placement = placement
        };
        waiting.Add(new Waiting { Spray = spray });
    }

    // A joiner's map may still be loading when the room announces existing stickers.
    private void RestoreWaiting(double now)
    {
        for (int i = waiting.Count - 1; i >= 0; --i)
        {
            var pending = waiting[i];
            if (now < pending.Retry) continue;
            var spray = pending.Spray;
            var age = Age(spray.Timestamp);
            try
            {
                if (age < spray.Duration + 5 && room.Players.ContainsKey(spray.Actor))
                {
                    if (!spray.Restore(spray.Placement, surfaces))
                    {
                        pending.Retry = now + 2;
                        continue;
                    }
                    spray.Confirm(now - age);
                    sprays.Add(spray);
                    Sort();
                }
            }
            catch (Exception e) { warn("Graffiti placement: " + e.Message); }
            if (spray.Lifetime == null) spray.Dispose();
            waiting.RemoveAt(i);
        }
    }

    private void Request(int actor, Guid asset, long offset)
    {
        // A peer can request only an already placed local asset. Never relay other players' files.
        var source = sprays.Find(s => !s.Remote && s.Media.Id == asset && s.Alive)?.Media;
        if (source == null || offset < 0 || offset % StickerTransfer.Block != 0 ||
            sends.Any(u => u.Actor == actor && u.Media == source)) return;
        var info = new FileInfo(source.Path);
        if (!info.Exists || info.LastWriteTimeUtc.Ticks != source.Stamp || offset >= info.Length) return;
        var stream = File.OpenRead(info.FullName);
        stream.Position = offset;
        int remaining = Window - (int)(offset / StickerTransfer.Block % Window);
        sends.Enqueue(new Upload { Actor = actor, Media = source, Stream = stream, Left = remaining });
    }

    private void Pump(double now)
    {
        if (sends.Count == 0 || now < sendAt) return;
        var upload = sends.Dequeue();
        var stream = upload.Stream;
        bool again = false;
        try
        {
            if (!peers.Contains(upload.Actor) || !sprays.Exists(s => s.Media == upload.Media)) return;
            long offset = stream.Position;
            var data = new byte[(int)Math.Min(StickerTransfer.Block, stream.Length - offset)];
            int read = 0;
            while (read < data.Length)
            {
                int n = stream.Read(data, read, data.Length - read);
                if (n == 0) throw new EndOfStreamException();
                read += n;
            }
            sendAt = now + .05;
            if (!Send(upload.Actor, Kind.Block, upload.Media.Id.ToByteArray(), offset, data)) return;
            again = --upload.Left > 0 && stream.Position < stream.Length;
        }
        finally
        {
            if (again) sends.Enqueue(upload);
            else stream.Dispose();
        }
    }

    private void Handle(int actor, Kind kind, object[] args, double now)
    {
        if (!room.Players.TryGetValue(actor, out var player) || player.IsInactive) return;
        if (kind == Kind.Hello || kind == Kind.Reply)
        {
            if (kind == Kind.Hello) Send(actor, Kind.Reply);
            if (peers.Add(actor))
                foreach (var spray in sprays) Announce(spray, actor);
            return;
        }
        if (!peers.Contains(actor)) return;
        if (kind == Kind.Place) { Place(actor, args, now); return; }
        if (kind == Kind.Fade && args.Length == 2 && args[0] is int seq && args[1] is int time)
        {
            sprays.Find(s => s.Remote && s.Actor == actor && s.Sequence == seq)?.Lifetime.Fade(now - Age(time));
            var pending = waiting.Find(w => w.Spray.Actor == actor && w.Spray.Sequence == seq);
            if (pending != null) { pending.Spray.Dispose(); waiting.Remove(pending); }
            return;
        }
        if (args.Length < 2 || args[0] is not byte[] id || id.Length != 16 || args[1] is not long offset) return;
        var asset = new Guid(id);
        if (kind == Kind.Request) Request(actor, asset, offset);
        if (kind != Kind.Block || args.Length != 3 || args[2] is not byte[] data ||
            !files.TryGetValue((actor,asset), out var file) || file.Transfer.Complete ||
            offset != file.Transfer.Offset) return;
        file.Transfer.Append(offset, data);
        if (file.Transfer.Complete) file.Media.Load(file.Transfer.Path, parent);
        else file.Retry = file.Transfer.Offset % (Window * StickerTransfer.Block) == 0 ? 0 : now + 4;
    }

    internal void Tick(double now)
    {
        if (client != PhotonNetwork.NetworkingClient)
        {
            if (client != null) client.EventReceived -= Receive;
            client = PhotonNetwork.NetworkingClient;
            if (client != null) client.EventReceived += Receive;
        }
        var current = PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode ? PhotonNetwork.CurrentRoom : null;
        var active = SceneManager.GetActiveScene();
        if (!ReferenceEquals(room, current) || scene != active.handle)
        {
            Clear();
            scene = active.handle;
            level = active.name;
            room = current;
            hello = 0;
        }
        if (!online) return;
        if (now >= hello)
        {
            peers.RemoveWhere(id => !room.Players.TryGetValue(id, out var p) || p.IsInactive);
            if (room.PlayerCount > 1) Send(0, Kind.Hello);
            hello = now + 5;
        }
        while (inbox.Count > 0)
        {
            var (actor,msg) = inbox.Dequeue();
            try { Handle(actor, (Kind)(int)msg[2], (object[])msg[3], now); }
            catch (Exception e) { warn("Graffiti sync: " + e.Message); }
        }
        RestoreWaiting(now);
        unused.Clear();
        foreach (var pair in files)
        {
            var file = pair.Value;
            if (!sprays.Exists(s => s.Media == file.Media) && !waiting.Exists(w => w.Spray.Media == file.Media))
            { unused.Add(pair.Key); continue; }
            file.Media.Tick();
            if (!file.Transfer.Complete && now >= file.Retry && peers.Contains(pair.Key.actor))
            {
                Send(pair.Key.actor, Kind.Request, pair.Key.asset.ToByteArray(), file.Transfer.Offset);
                file.Retry = now + 4;
            }
        }
        foreach (var key in unused) Release(key);
        try { Pump(now); } catch (Exception e) { warn(e.Message); }
    }

    private void Release((int,Guid) key)
    {
        var file = files[key];
        files.Remove(key);
        file.Media.Dispose();
        try { file.Transfer.Dispose(); } catch (IOException e) { warn(e.Message); }
    }

    private void Clear()
    {
        foreach (var spray in sprays) spray.Dispose();
        sprays.Clear();
        foreach (var pending in waiting) pending.Spray.Dispose();
        waiting.Clear();
        inbox.Clear();
        peers.Clear();
        while (sends.Count > 0) sends.Dequeue().Stream.Dispose();
        foreach (var key in files.Keys.ToArray()) Release(key);
        surfaces.Reset();
        try { if (Directory.Exists(folder)) Directory.Delete(folder); } catch (IOException) { }
    }

    public void Dispose()
    {
        if (client != null) client.EventReceived -= Receive;
        Clear();
    }
}
