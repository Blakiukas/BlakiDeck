using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Ekrano_valdymas;

internal sealed class GifPlayback
{
    private readonly GifBitmapDecoder decoder;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private readonly bool loop;
    private readonly byte[] canvas;
    private byte[]? saved;
    private byte[] pixels = [];
    private int index;
    private bool finished;
    private readonly int stride;
    internal WriteableBitmap Surface { get; }

    internal GifPlayback(string file, bool loop, Action failed)
    {
        this.loop = loop;
        using var stream = File.OpenRead(file);
        decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var meta = decoder.Metadata;
        int width = Read(meta, "/logscrdesc/Width", decoder.Frames[0].PixelWidth);
        int height = Read(meta, "/logscrdesc/Height", decoder.Frames[0].PixelHeight);
        if ((long)width * height > 33554432) throw new InvalidDataException();
        stride = width * 4;
        canvas = new byte[stride * height];
        Surface = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        Draw();
        timer.Tick += (_, _) =>
        {
            try { Advance(); }
            catch { finished = true; Pause(); failed(); }
        };
    }

    private static int Read(BitmapMetadata? meta, string key, int fallback = 0) =>
        meta?.GetQuery(key) is object value ? Convert.ToInt32(value) : fallback;

    internal void Play()
    {
        if (!finished && decoder.Frames.Count > 1) timer.Start();
    }
    internal void Pause() => timer.Stop();

    private Int32Rect bounds;
    private int disposal;
    private void Advance()
    {
        if (++index == decoder.Frames.Count)
        {
            if (!loop) { finished = true; Pause(); return; }
            index = 0;
            Array.Clear(canvas);
        }
        else if (disposal == 2)
        {
            for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                Array.Clear(canvas, y * stride + bounds.X * 4, bounds.Width * 4);
        }
        else if (disposal == 3) saved!.CopyTo(canvas, 0);
        Draw();
    }

    private void Draw()
    {
        var frame = decoder.Frames[index];
        var meta = frame.Metadata as BitmapMetadata;
        int x = Read(meta, "/imgdesc/Left"), y = Read(meta, "/imgdesc/Top");
        int w = frame.PixelWidth, h = frame.PixelHeight;
        if (x + w > Surface.PixelWidth || y + h > Surface.PixelHeight) throw new InvalidDataException();
        bounds = new Int32Rect(x, y, w, h);
        disposal = Read(meta, "/grctlext/Disposal");
        if (disposal == 3) canvas.CopyTo(saved ??= new byte[canvas.Length], 0);

        // GIF transparency is binary. Transparent pixels leave earlier rectangles intact.
        var source = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        if (pixels.Length < w * h * 4) pixels = new byte[w * h * 4];
        source.CopyPixels(pixels, w * 4, 0);
        for (int row = 0; row < h; row++)
        {
            int dest = (y + row) * stride + x * 4;
            for (int i = row * w * 4; i < (row + 1) * w * 4; i += 4, dest += 4)
                if (pixels[i + 3] != 0) Buffer.BlockCopy(pixels, i, canvas, dest, 4);
        }
        Surface.WritePixels(new Int32Rect(0, 0, Surface.PixelWidth, Surface.PixelHeight), canvas, stride, 0);
        int delay = Read(meta, "/grctlext/Delay");
        timer.Interval = TimeSpan.FromMilliseconds(delay == 0 ? 100 : delay * 10);
    }
}
