using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AndroidImageCamera.Models;

namespace AndroidImageCamera.Services;

internal static class ImageComposer
{
    public static DrawingImage Preview(BitmapSource source, ImageFraming framing, bool fillWall = false)
    {
        if (fillWall)
        {
            source = CropWallPoster(source, framing);
            framing = ImageFraming.Centered;
        }
        var bounds = FrameBounds(source, framing, 600);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
            Draw(context, source, framing, bounds);
        var preview = new DrawingImage(drawing);
        preview.Freeze();
        return preview;
    }

    public static BitmapSource CropWallPoster(BitmapSource source, ImageFraming framing)
    {
        // The built-in room's wall poster is square. Crop in source pixels before PNG encoding.
        var turns = framing.QuarterTurns % 4;
        if (turns != 0)
            source = new TransformedBitmap(source, new RotateTransform(turns * 90));

        var edge = Math.Max(1, (int)Math.Round(Math.Min(source.PixelWidth, source.PixelHeight) / Math.Max(1, framing.Zoom)));
        var x = CropOrigin(source.PixelWidth, edge, framing.X);
        var y = CropOrigin(source.PixelHeight, edge, framing.Y);
        if (source.PixelWidth == edge && source.PixelHeight == edge)
            return source;

        return new CroppedBitmap(source, new Int32Rect(x, y, edge, edge));
    }

    public static BitmapSource Render(BitmapSource source, ImageFraming framing)
    {
        var bounds = FrameBounds(source, framing, 1920);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            Draw(context, source, framing, bounds);
        var bitmap = new RenderTargetBitmap((int)bounds.Width, (int)bounds.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Rect FrameBounds(BitmapSource source, ImageFraming framing, int limit)
    {
        var sideways = framing.QuarterTurns % 2 != 0;
        var width = sideways ? source.PixelHeight : source.PixelWidth;
        var height = sideways ? source.PixelWidth : source.PixelHeight;
        var scale = Math.Min(1, (double)limit / Math.Max(width, height));
        return new Rect(0, 0, Math.Max(1, Math.Round(width * scale)), Math.Max(1, Math.Round(height * scale)));
    }

    private static int CropOrigin(int length, int edge, double offset) =>
        (int)Math.Clamp(Math.Round((length - edge) / 2.0 - edge * offset), 0, length - edge);

    private static void Draw(DrawingContext context, BitmapSource source, ImageFraming framing, Rect bounds)
    {
        var sideways = framing.QuarterTurns % 2 != 0;
        var scale = Math.Min((sideways ? bounds.Height : bounds.Width) / source.PixelWidth,
            (sideways ? bounds.Width : bounds.Height) / source.PixelHeight) * framing.Zoom;
        var width = source.PixelWidth * scale;
        var height = source.PixelHeight * scale;

        context.DrawRectangle(Brushes.Black, null, bounds);
        context.PushClip(new RectangleGeometry(bounds));
        context.PushTransform(new TranslateTransform(bounds.Width * (0.5 + framing.X), bounds.Height * (0.5 + framing.Y)));
        context.PushTransform(new RotateTransform(framing.QuarterTurns * 90));
        context.DrawImage(source, new Rect(-width / 2, -height / 2, width, height));
        context.Pop();
        context.Pop();
        context.Pop();
    }
}
