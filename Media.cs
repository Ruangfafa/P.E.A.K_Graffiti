using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace PeakGraffiti;

internal sealed class Media : IDisposable
{
    private static readonly SemaphoreSlim Decoder = new SemaphoreSlim(2);
    private Task<Frames> pending;
    private volatile bool disposed;
    private Frames frames;
    private int index = -1;
    private Texture2D image;
    private VideoPlayer video;
    private RenderTexture target;
    private readonly Action<string> log;
    internal readonly string Path;
    internal readonly long Stamp;
    internal bool Failed { get; private set; }
    internal Texture Texture => Failed ? null : video ? (video.frame >= 0 ? target : null) : image;

    internal Media(string path, long stamp, Transform parent, Action<string> log)
    {
        Path = path;
        Stamp = stamp;
        this.log = log;
        if (!path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            pending = Task.Run(async () =>
            {
                await Decoder.WaitAsync().ConfigureAwait(false);
                try { return disposed ? null : Frames.Read(path); }
                catch (Exception ex) { error = ex.Message; return null; }
                finally { Decoder.Release(); }
            });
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

    private string error;
    private void Fail(string message)
    {
        if (disposed || Failed) return;
        Failed = true;
        log(Path + " — " + message);
    }

    private void Prepared(VideoPlayer player)
    {
        if (disposed || Failed) return;
        if (player.width == 0 || player.height == 0) { Fail("Invalid video size"); return; }
        float scale = Mathf.Min(1, 1024f / Math.Max(player.width, player.height));
        target = new RenderTexture(Mathf.Max(1, (int)(player.width * scale)),
            Mathf.Max(1, (int)(player.height * scale)), 0) { wrapMode = TextureWrapMode.Clamp };
        player.targetTexture = target;
        player.Play();
    }

    internal void Tick()
    {
        if (Failed || video) return;
        if (pending != null && pending.IsCompleted)
        {
            frames = pending.Result;
            pending = null;
            if (frames == null) { Fail(error); return; }
            image = new Texture2D(frames.Width, frames.Height, TextureFormat.BGRA32, false)
                { wrapMode = TextureWrapMode.Clamp };
        }
        if (frames == null) return;
        var ends = frames.Ends;
        double time = Time.unscaledTimeAsDouble % ends[ends.Count - 1];
        int next = ends.BinarySearch(time);
        next = next < 0 ? ~next : (next + 1) % ends.Count;
        if (next == index) return;
        index = next;
        image.LoadRawTextureData(frames.Pixels[index]);
        image.Apply(false, ends.Count == 1);
        if (ends.Count == 1) frames = null;
    }

    public void Dispose()
    {
        disposed = true;
        if (video)
        {
            video.Stop();
            video.targetTexture = null;
            Object.Destroy(video.gameObject);
        }
        if (target) { target.Release(); Object.Destroy(target); }
        if (image) Object.Destroy(image);
        frames = null;
    }
}
