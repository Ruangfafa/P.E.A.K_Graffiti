using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PeakGraffiti;

// Decode on a worker. Unity needs bottom-up rows, GDI+ provides BGRA top-down.
internal sealed class Frames
{
    internal readonly int Width, Height;
    internal readonly List<byte[]> Pixels = new List<byte[]>();
    internal readonly List<double> Ends = new List<double>();
    private readonly Action<Frames, byte[], double> emit;
    private readonly ConcurrentQueue<byte[]> reuse;
    internal int Count { get; private set; }
    internal readonly int Expected;

    private Frames(int width, int height, int count, Action<Frames, byte[], double> emit,
        ConcurrentQueue<byte[]> reuse, int textureSize)
    {
        if (width <= 0 || height <= 0 || count < 1)
            throw new InvalidDataException("Unsupported image dimensions or frame count");
        if (width > textureSize || height > textureSize)
            throw new InvalidDataException("Image exceeds GPU texture dimensions");
        this.reuse = reuse;
        Width = width;
        Height = height;
        Expected = count;
        this.emit = emit;
    }

    private void Add(Bitmap canvas, double duration)
    {
        var rect = new Rectangle(0, 0, Width, Height);
        var data = canvas.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int length = checked(Width * Height * 4);
            if (reuse == null || !reuse.TryDequeue(out var bytes) || bytes.Length != length)
                bytes = new byte[length];
            for (int y = 0; y < Height; ++y)
                Marshal.Copy(data.Scan0 + y * data.Stride, bytes, (Height - 1 - y) * Width * 4, Width * 4);
            Count++;
            if (emit != null) { emit(this, bytes, Math.Max(.01, duration)); return; }
            Pixels.Add(bytes);
            Ends.Add((Ends.Count == 0 ? 0 : Ends[Ends.Count - 1]) + Math.Max(.01, duration));
        }
        finally { canvas.UnlockBits(data); }
    }

    internal static Frames Read(string file) => Decode(file, null);

    internal static Frames Decode(string file, Action<Frames, byte[], double> emit,
        ConcurrentQueue<byte[]> reuse = null, int textureSize = int.MaxValue)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (!file.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
        {
            var animated = ReadApng(stream, emit, reuse, textureSize);
            if (animated != null) return animated;
            stream.Position = 0;
        }
        using var image = Image.FromStream(stream);
        bool gif = image.RawFormat.Guid == ImageFormat.Gif.Guid;
        int count = gif ? image.GetFrameCount(FrameDimension.Time) : 1;
        var output = new Frames(image.Width, image.Height, count, emit, reuse, textureSize);
        byte[] delays = count > 1 && Array.IndexOf(image.PropertyIdList, 0x5100) >= 0
            ? image.GetPropertyItem(0x5100).Value : Array.Empty<byte>();
        using var canvas = new Bitmap(output.Width, output.Height);
        for (int i = 0; i < count; ++i)
        {
            if (count > 1) image.SelectActiveFrame(FrameDimension.Time, i);
            using (var g = Graphics.FromImage(canvas))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(image, 0, 0, output.Width, output.Height);
            }
            int cs = delays.Length >= 4 * (i + 1) ? BitConverter.ToInt32(delays, i * 4) : 0;
            output.Add(canvas, cs > 0 ? cs * .01 : .1);
        }
        return output;
    }

    private static readonly byte[] Signature = {137,80,78,71,13,10,26,10};
    private static int Int(byte[] b, int i) =>
        (b[i] << 24) | (b[i+1] << 16) | (b[i+2] << 8) | b[i+3];

    private static void WriteInt(Stream stream, uint n)
    {
        for (int shift = 24; shift >= 0; shift -= 8) stream.WriteByte((byte)(n >> shift));
    }

    private static void Chunk(Stream stream, string type, byte[] bytes, int start = 0)
    {
        WriteInt(stream, (uint)(bytes.Length - start));
        var tag = Encoding.ASCII.GetBytes(type);
        stream.Write(tag, 0, 4);
        stream.Write(bytes, start, bytes.Length - start);
        uint crc = uint.MaxValue;
        void Feed(byte value)
        {
            crc ^= value;
            for (int k = 0; k < 8; k++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        }
        foreach (byte b in tag) Feed(b);
        for (int i = start; i < bytes.Length; i++) Feed(bytes[i]);
        WriteInt(stream, ~crc);
    }

    // Rebuild each APNG subframe as an ordinary PNG for the platform decoder.
    private static Frames ReadApng(Stream stream, Action<Frames, byte[], double> emit,
        ConcurrentQueue<byte[]> reuse, int textureSize)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);
        foreach (byte b in Signature) if (reader.ReadByte() != b) throw new InvalidDataException();
        byte[] header = null, control = null;
        using var shared = new MemoryStream();
        using var frame = new MemoryStream();
        Frames output = null;
        Bitmap canvas = null;
        int count = 0;

        void Finish()
        {
            if (control == null) return;
            if (output.Count >= count) throw new InvalidDataException();
            Chunk(frame, "IEND", Array.Empty<byte>());
            frame.Position = 0;
            using var image = Image.FromStream(frame);
            int x = Int(control, 12), y = Int(control, 16);
            var rect = new Rectangle(x, y, image.Width, image.Height);
            using var previous = control[24] == 2 ? (Bitmap)canvas.Clone() : null;
            using (var g = Graphics.FromImage(canvas))
            {
                g.CompositingMode = control[25] == 0 ? CompositingMode.SourceCopy : CompositingMode.SourceOver;
                g.DrawImage(image, rect);
            }
            int denominator = control[22] * 256 + control[23];
            output.Add(canvas, (control[20] * 256 + control[21]) / (denominator == 0 ? 100d : denominator));
            using var reset = Graphics.FromImage(canvas);
            reset.CompositingMode = CompositingMode.SourceCopy;
            if (previous != null) reset.DrawImageUnscaled(previous, 0, 0);
            else if (control[24] == 1) reset.FillRectangle(Brushes.Transparent, rect);
        }

        try
        {
            while (true)
            {
                int length = Int(reader.ReadBytes(4), 0);
                string type = Encoding.ASCII.GetString(reader.ReadBytes(4));
                if (length < 0 || length > stream.Length - stream.Position - 4) throw new InvalidDataException();
                if (type == "IDAT" && output == null) return null;
                byte[] data = reader.ReadBytes(length);
                reader.ReadUInt32();
                switch (type)
                {
                    case "IHDR": header = data; break;
                    case "PLTE": case "tRNS": Chunk(shared, type, data); break;
                    case "acTL":
                        if (output != null) throw new InvalidDataException();
                        count = Int(data, 0);
                        output = new Frames(Int(header, 0), Int(header, 4), count, emit, reuse, textureSize);
                        canvas = new Bitmap(output.Width, output.Height);
                        break;
                    case "fcTL":
                        Finish();
                        control = data;
                        for (int i = 4; i <= 8; i += 4)
                        {
                            int size = Int(data, i), offset = Int(data, i + 8);
                            if (size <= 0 || offset < 0 || (long)offset + size > Int(header, i - 4))
                                throw new InvalidDataException();
                        }
                        frame.SetLength(0);
                        frame.Write(Signature, 0, 8);
                        var ihdr = (byte[])header.Clone();
                        Array.Copy(data, 4, ihdr, 0, 8);
                        Chunk(frame, "IHDR", ihdr);
                        shared.WriteTo(frame);
                        break;
                    case "IDAT": if (control != null) Chunk(frame, "IDAT", data); break;
                    case "fdAT": Chunk(frame, "IDAT", data, 4); break;
                    case "IEND":
                        Finish();
                        if (output == null || output.Count != count) throw new InvalidDataException();
                        return output;
                }
            }
        }
        finally { canvas?.Dispose(); }
    }
}
