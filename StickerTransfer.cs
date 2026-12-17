using System;
using System.IO;

namespace PeakGraffiti;

// Only the sender selects a local source. Incoming names, paths and URLs are never used.
internal sealed class StickerTransfer : IDisposable
{
    internal const int Block = 8192;
    private readonly string path;
    private readonly long total;
    private FileStream file;
    internal long Offset { get; private set; }
    internal bool Complete => Offset == total;
    internal string Path => Complete ? path : null;

    internal static byte Format(string source) => System.IO.Path.GetExtension(source).ToLowerInvariant() switch
    {
        ".gif" => 1, ".mp4" => 2, ".png" or ".apng" => 3,
        _ => throw new InvalidDataException("Unknown sticker type")
    };

    internal StickerTransfer(string folder, byte format, long length)
    {
        if (length <= 0) throw new InvalidDataException("Invalid transfer length");
        string ext = format switch
        {
            1 => ".gif", 2 => ".mp4", 3 => ".png",
            _ => throw new InvalidDataException("Invalid transfer type")
        };
        total = length;
        Directory.CreateDirectory(folder);
        path = System.IO.Path.Combine(folder, Guid.NewGuid().ToString("N") + ext);
    }

    internal void Append(long offset, byte[] data)
    {
        if (offset != Offset || data.Length != Math.Min(Block, total - Offset) || data.Length == 0)
            throw new InvalidDataException("Unexpected media block");
        if (offset == 0)
        {
            bool valid = Format(path) switch
            {
                1 => data.Length >= 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F' &&
                     data[3] == '8' && (data[4] == '7' || data[4] == '9') && data[5] == 'a',
                2 => data.Length >= 12 && data[4] == 'f' && data[5] == 't' && data[6] == 'y' && data[7] == 'p',
                _ => data.Length >= 8 && data[0] == 137 && data[1] == 80 && data[2] == 78 && data[3] == 71 &&
                     data[4] == 13 && data[5] == 10 && data[6] == 26 && data[7] == 10
            };
            if (!valid) throw new InvalidDataException("Unexpected media header");
            file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        file.Write(data, 0, data.Length);
        Offset += data.Length;
        if (Complete) { file.Dispose(); file = null; }
    }

    public void Dispose()
    {
        file?.Dispose();
        file = null;
        File.Delete(path);
    }
}
