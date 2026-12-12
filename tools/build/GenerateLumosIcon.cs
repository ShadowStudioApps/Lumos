using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

static class GenerateLumosIcon
{
    static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: GenerateLumosIcon source.jpg destination.ico");
            return 2;
        }

        try
        {
            var frames = new List<byte[]>();
            using (var source = new Bitmap(args[0]))
            {
                foreach (int size in Sizes)
                    using (var frame = MakeFrame(source, size))
                        frames.Add(Encode(frame));
            }

            using (var output = new BinaryWriter(File.Create(args[1])))
            {
                output.Write((ushort)0);
                output.Write((ushort)1);
                output.Write((ushort)Sizes.Length);
                int offset = 6 + 16 * Sizes.Length;
                for (int i = 0; i < Sizes.Length; i++)
                {
                    byte dimension = Sizes[i] == 256 ? (byte)0 : (byte)Sizes[i];
                    output.Write(dimension);
                    output.Write(dimension);
                    output.Write((ushort)0); // Palette count and reserved byte.
                    output.Write((ushort)1);
                    output.Write((ushort)32);
                    output.Write(frames[i].Length);
                    output.Write(offset);
                    offset += frames[i].Length;
                }
                foreach (byte[] frame in frames) output.Write(frame);
            }

            Console.WriteLine("Wrote " + args[1]);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static Bitmap MakeFrame(Bitmap source, int size)
    {
        if (size > 24) return Resize(source, size);

        // Expand the existing bright strokes by a fraction of one output pixel.
        int workingSize = size * 8;
        int radius = size == 16 ? 3 : 2;
        using (var working = Resize(source, workingSize))
        {
            var original = new Color[workingSize, workingSize];
            for (int y = 0; y < workingSize; y++)
                for (int x = 0; x < workingSize; x++) original[x, y] = working.GetPixel(x, y);

            for (int y = radius; y < workingSize - radius; y++)
            {
                for (int x = radius; x < workingSize - radius; x++)
                {
                    Color brightest = original[x, y];
                    int peak = Peak(brightest);
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            if (dx * dx + dy * dy > radius * radius) continue;
                            Color candidate = original[x + dx, y + dy];
                            int level = Peak(candidate);
                            if (level <= peak || level < 85) continue;
                            brightest = candidate;
                            peak = level;
                        }
                    }
                    working.SetPixel(x, y, brightest);
                }
            }
            return Resize(working, size);
        }
    }

    static int Peak(Color color) { return Math.Max(color.R, Math.Max(color.G, color.B)); }

    static Bitmap Resize(Bitmap source, int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        using (var attributes = new ImageAttributes())
        {
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }
        return bitmap;
    }

    static byte[] Encode(Bitmap bitmap)
    {
        using (var stream = new MemoryStream())
        {
            if (bitmap.Width == 256)
            {
                bitmap.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }

            using (var output = new BinaryWriter(stream))
            {
                int size = bitmap.Width;
                int maskStride = ((size + 31) / 32) * 4;
                output.Write(40); // BITMAPINFOHEADER size.
                output.Write(size);
                output.Write(size * 2); // Color pixels and the AND mask.
                output.Write((ushort)1);
                output.Write((ushort)32);
                output.Write(0); // BI_RGB.
                output.Write(size * size * 4);
                for (int i = 0; i < 4; i++) output.Write(0);
                for (int y = size - 1; y >= 0; y--)
                {
                    for (int x = 0; x < size; x++)
                    {
                        Color pixel = bitmap.GetPixel(x, y);
                        output.Write(pixel.B);
                        output.Write(pixel.G);
                        output.Write(pixel.R);
                        output.Write(pixel.A);
                    }
                }
                output.Write(new byte[size * maskStride]); // The owner's artwork has an opaque background.
                return stream.ToArray();
            }
        }
    }
}
