using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace PeakGraffiti;

internal sealed class Media : IDisposable
{
    private readonly BlockingCollection<(Frames info, byte[] pixels, double duration)> ready = new(2);
    private readonly ConcurrentQueue<byte[]> reuse = new();
    private readonly int textureSize = SystemInfo.maxTextureSize;
    private readonly CancellationTokenSource cancel = new();
    private double next;
    private bool disposed;
    private Texture2D image;
    private VideoPlayer video;
    private RenderTexture target;
    private readonly Action<string> log;
    internal string Path { get; private set; }
    internal readonly long Stamp;
    internal readonly Guid Id = Guid.NewGuid();
    internal bool Failed { get; private set; }
    private Texture2D fallback;
    internal Texture Texture => Failed ? fallback : video ? (video.frame >= 0 ? target : fallback) : image ? image : fallback;

    internal Media(Texture2D thumbnail, Action<string> log)
    {
        fallback = thumbnail;
        this.log = log;
    }

    internal Media(string path, long stamp, Transform parent, Action<string> log)
    {
        Stamp = stamp;
        this.log = log;
        Load(path, parent);
    }

    internal void Load(string path, Transform parent)
    {
        Path = path;
        if (!path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            // Backpressure keeps long GIFs/APNGs from accumulating decoded frames.
            Task.Factory.StartNew(Decode, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return;
        }

        var host = new GameObject("Graffiti video");
        host.transform.SetParent(parent, false);
        video = host.AddComponent<VideoPlayer>();
        video.playOnAwake = false;
        video.isLooping = true;
        video.audioOutputMode = VideoAudioOutputMode.None;
        video.renderMode = VideoRenderMode.RenderTexture;
        video.errorReceived += (_, message) => Fail(message);
        video.prepareCompleted += Prepared;
        video.url = new Uri(path).AbsoluteUri;
        video.Prepare();
    }

    private volatile string error;
    private void Decode()
    {
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                var result = Frames.Decode(Path, (info, pixels, duration) =>
                    ready.Add((info, pixels, duration), cancel.Token), reuse, textureSize);
                if (result.Count <= 1) return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }
    }

    private void Fail(string message)
    {
        if (disposed || Failed) return;
        Failed = true;
        cancel.Cancel();
        log(Path + " — " + message);
    }

    private void Prepared(VideoPlayer player)
    {
        if (disposed || Failed) return;
        if (player.width == 0 || player.height == 0 || player.width > SystemInfo.maxTextureSize ||
            player.height > SystemInfo.maxTextureSize) { Fail("Unsupported GPU texture size"); return; }
        target = new RenderTexture((int)player.width, (int)player.height, 0) { wrapMode = TextureWrapMode.Clamp };
        player.targetTexture = target;
        player.Play();
    }

    internal void Tick()
    {
        if (Failed || video || Path == null) return;
        if (error != null) { Fail(error); return; }
        double now = Time.unscaledTimeAsDouble;
        if (now < next || !ready.TryTake(out var frame)) return;
        try
        {
            var info = frame.info;
            if (info.Width > SystemInfo.maxTextureSize || info.Height > SystemInfo.maxTextureSize)
            { Fail("Unsupported GPU texture size"); return; }
            if (!image) image = new Texture2D(info.Width, info.Height, TextureFormat.BGRA32, false)
                { wrapMode = TextureWrapMode.Clamp };
            image.LoadRawTextureData(frame.pixels);
            if (info.Expected > 1) reuse.Enqueue(frame.pixels);
            image.Apply(false, info.Expected == 1);
            next = (next == 0 || now - next > .1 ? now : next) + frame.duration;
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    public void Dispose()
    {
        disposed = true;
        cancel.Cancel();
        if (video)
        {
            video.Stop();
            video.targetTexture = null;
            Object.Destroy(video.gameObject);
        }
        if (target) { target.Release(); Object.Destroy(target); }
        if (image) Object.Destroy(image);
        if (fallback) Object.Destroy(fallback);
    }
}
