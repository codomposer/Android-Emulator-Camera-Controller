using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using AndroidImageCamera.Models;

namespace AndroidImageCamera.Services;

internal sealed record ImageItem(string Path, BitmapSource Preview, int Width, int Height, long Bytes)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Details => $"{Width:N0} × {Height:N0} px  ·  {Bytes:N0} bytes";
}

internal sealed class ImageService(string cacheDirectory)
{
    public static string CacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AndroidEmulatorImageCameraController", "CameraImages");

    public static Task<ImageItem> LoadAsync(string path) => Task.Run(() =>
    {
        using var source = Open(path);
        var frame = Decode(source, path);
        var preview = ReadPreview(source, frame, 960);
        return new ImageItem(Path.GetFullPath(path), preview, frame.PixelWidth, frame.PixelHeight, source.Length);
    });

    public static Task<BitmapSource> LoadThumbnailAsync(string path, CancellationToken cancellationToken) => Task.Run<BitmapSource>(() =>
    {
        using var source = Open(path);
        var frame = Decode(source, path, BitmapCacheOption.OnDemand);
        cancellationToken.ThrowIfCancellationRequested();
        return ReadPreview(source, frame, 192);
    }, cancellationToken);

    private static BitmapImage ReadPreview(Stream source, BitmapFrame frame, int maxDimension)
    {
        var preview = new BitmapImage();
        source.Position = 0;
        preview.BeginInit();
        preview.CacheOption = BitmapCacheOption.OnLoad;
        preview.StreamSource = source;
        if (frame.PixelWidth >= frame.PixelHeight && frame.PixelWidth > maxDimension)
            preview.DecodePixelWidth = maxDimension;
        else if (frame.PixelHeight > maxDimension)
            preview.DecodePixelHeight = maxDimension;
        preview.EndInit();
        preview.Freeze();
        return preview;
    }

    public Task<string> PrepareAsync(string path, ImageFraming? framing = null, bool fillWall = false) => Task.Run(() =>
    {
        using var source = Open(path);
        var frame = Decode(source, path);
        Directory.CreateDirectory(cacheDirectory);
        var temporary = Path.Combine(cacheDirectory, $"{Guid.NewGuid():N}.tmp");

        try
        {
            using (var output = File.Create(temporary))
            {
                var png = new PngBitmapEncoder();
                var placement = framing ?? ImageFraming.Centered;
                var cameraImage = fillWall
                    ? ImageComposer.CropWallPoster(frame, placement)
                    : placement != ImageFraming.Centered ? ImageComposer.Render(frame, placement) : frame;
                png.Frames.Add(BitmapFrame.Create(cameraImage, null, null, null));
                png.Save(output);
            }

            string hash;
            using (var input = File.OpenRead(temporary))
                hash = Convert.ToHexString(SHA256.HashData(input));

            var destination = Path.Combine(cacheDirectory, $"{hash}.png");
            try
            {
                File.Move(temporary, destination);
            }
            catch (IOException) when (File.Exists(destination))
            {
                // Identical bytes were already staged.
            }

            return destination;
        }
        finally
        {
            File.Delete(temporary);
        }
    });

    private static FileStream Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Choose a valid image file path.");
        if (!File.Exists(path))
            throw new FileNotFoundException("The image file is missing or inaccessible. Choose another image.");

        return File.OpenRead(path);
    }

    private static BitmapFrame Decode(Stream stream, string path, BitmapCacheOption cacheOption = BitmapCacheOption.OnLoad)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".bmp"))
            throw new InvalidDataException("Choose a JPG, JPEG, PNG, or BMP image.");

        try
        {
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, cacheOption);
            var matches = extension switch
            {
                ".jpg" or ".jpeg" => decoder is JpegBitmapDecoder,
                ".png" => decoder is PngBitmapDecoder,
                _ => decoder is BmpBitmapDecoder
            };
            if (matches && decoder.Frames.Count > 0)
                return decoder.Frames[0];
        }
        catch (Exception exception) when (exception is NotSupportedException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("The image is damaged or could not be decoded.", exception);
        }

        throw new InvalidDataException("The file contents do not match a supported image format.");
    }
}
