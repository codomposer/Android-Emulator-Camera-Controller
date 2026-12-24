using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AndroidImageCamera.Models;
using AndroidImageCamera.Services;

namespace AndroidImageCamera.Tests;

internal static class Program
{
    private const string TargetAvd = "Medium_Phone_API_37.0";
    private const string Package = "dev.imagecamera.probe";
    private enum CameraTest { FixedImage, SceneMovement, WallFill }

    [STAThread]
    private static int Main(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        var root = Directory.CreateTempSubdirectory("Android Camera Tests ").FullName;
        try
        {
            await UnitTestsAsync(root);
            if (args is ["--integration", var apk])
                await IntegrationTestsAsync(root, Path.GetFullPath(apk), TargetAvd, CameraTest.FixedImage);
            else if (args is ["--scene-integration", var sceneApk])
                await IntegrationTestsAsync(root, Path.GetFullPath(sceneApk), TargetAvd, CameraTest.SceneMovement);
            else if (args is ["--scene-integration", var customApk, var avd])
                await IntegrationTestsAsync(root, Path.GetFullPath(customApk), avd, CameraTest.SceneMovement);
            else if (args is ["--wall-fill-integration", var wallApk])
                await IntegrationTestsAsync(root, Path.GetFullPath(wallApk), TargetAvd, CameraTest.WallFill);
            else if (args is ["--sources-integration", var sourceAvd, var webcam])
                await VerifySourcesAsync(root, sourceAvd, webcam);
            else if (args.Length > 0)
                throw new ArgumentException("Use --integration <apk>, --scene-integration <apk> [avd-name], --wall-fill-integration <apk>, or --sources-integration <avd-name> <webcam-id>.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException exception) { Console.Error.WriteLine($"Test files could not be removed. {exception.Message}"); }
        }
    }

    private static async Task UnitTestsAsync(string root)
    {
        var sdk = new AndroidSdk(Path.Combine(root, "SDK with spaces"));
        Directory.CreateDirectory(Path.GetDirectoryName(sdk.Emulator)!);
        Directory.CreateDirectory(Path.GetDirectoryName(sdk.Adb)!);
        File.WriteAllText(sdk.Emulator, "");
        File.WriteAllText(sdk.Adb, "");
        Check(AndroidSdkService.Detect([null, root, sdk.Root])?.Root == sdk.Root, "SDK detection");
        Check(AndroidSdkService.Detect([root]) is null, "Missing SDK");
        Check(EmulatorService.ParseAvds($"INFO | Emulator\r\n{TargetAvd}\r\nTest-2\n{TargetAvd}\n")
            .SequenceEqual([TargetAvd, "Test-2"]), "AVD parsing");
        Check(AdbService.ParseDevices("List of devices attached\r\nemulator-5560\tdevice\r\nemulator-5562 offline\nUSB001 device")
            .SequenceEqual([new("emulator-5560", "device", null), new("emulator-5562", "offline", null)]), "ADB parsing");
        Check(EmulatorService.BuildArguments(TargetAvd, @"C:\Camera Test\a.png", "back")
            .SequenceEqual([$"@{TargetAvd}", "-camera-back", "imagefile:a.png", "-no-snapshot"]), "Back camera arguments use the staged filename");
        Check(EmulatorService.BuildArguments(TargetAvd, @"C:\Camera Test\a.png", "front")[1] == "-camera-front",
            "Front camera arguments");
        Check(EmulatorService.BuildArguments(TargetAvd, @"C:\Camera Test\a.png", "back", true)
            .SequenceEqual([$"@{TargetAvd}", "-camera-back", "virtualscene", "-virtualscene-poster", "wall=a.png", "-no-snapshot"]),
            "3D scene uses the back camera and the staged wall image");
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(EmulatorService.BuildArguments(TargetAvd, "a.png", "front", true)));
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(EmulatorService.BuildArguments(TargetAvd, "a.png", "side")));
        Check(EmulatorService.ParseWebcams("""
            Camera 'USB Camera' can be specified by label as 'webcam1' or by id as 'device-path' and will use pixel format 'NV12'
            Camera 'webcam0' is connected to device 'Built-in Camera'
            """).SequenceEqual([new("webcam1", "USB Camera"), new("webcam0", "Built-in Camera")]),
            "Webcam discovery parses both output formats");
        Check(EmulatorService.BuildArguments(TargetAvd, null, new(CameraSource.Webcam, CameraSource.VirtualScene, "webcam1"), BootMode.Normal)
            .SequenceEqual([$"@{TargetAvd}", "-camera-front", "webcam1", "-camera-back", "virtualscene"]),
            "Normal boot supports a front webcam and rear scene without a photo");
        Check(EmulatorService.BuildArguments(TargetAvd, null, new(CameraSource.VirtualScene, CameraSource.Webcam, RearWebcam: "webcam0"), BootMode.Cold)
            .SequenceEqual([$"@{TargetAvd}", "-camera-front", "environment", "-camera-back", "webcam0", "-no-snapshot-load"]),
            "Cold boot skips the snapshot and supports a front AVD scene and rear webcam");
        var imageOnFront = new CameraConfiguration(CameraSource.AvdDefault, CameraSource.Webcam, RearWebcam: "webcam1")
            .WithImageOn(CameraFacing.Front);
        Check(EmulatorService.BuildArguments(TargetAvd, "photo.png", imageOnFront, BootMode.Cold)
            .SequenceEqual([$"@{TargetAvd}", "-camera-front", "imagefile:photo.png", "-camera-back", "webcam1", "-no-snapshot-load"]),
            "Show on Front routes the image and preserves the rear webcam");
        Check(EmulatorService.BuildArguments(TargetAvd, "photo.png", imageOnFront.WithImageOn(CameraFacing.Rear), BootMode.Cold)
            .SequenceEqual([$"@{TargetAvd}", "-camera-back", "imagefile:photo.png", "-no-snapshot-load"]),
            "Show on Rear moves the fixed image to the rear camera");
        Check(EmulatorService.BuildArguments(TargetAvd, ("photo.png", "wall.png"),
            new(CameraSource.FixedImage, CameraSource.VirtualScene), BootMode.Cold)
            .SequenceEqual([$"@{TargetAvd}", "-camera-front", "imagefile:photo.png", "-camera-back", "virtualscene",
                "-virtualscene-poster", "wall=wall.png", "-no-snapshot-load"]),
            "Wall crop and front fixed image use separate staged files");
        Check(EmulatorService.BuildLaunchArguments(TargetAvd, new StagedImages(null, "wall.png", "table.png"),
            new(CameraSource.AvdDefault, CameraSource.VirtualScene), BootMode.Normal)
            .SequenceEqual([$"@{TargetAvd}", "-camera-back", "virtualscene",
                "-virtualscene-poster", "wall=wall.png", "-virtualscene-poster", "table=table.png"]),
            "Rear scene can show the photo on the wall and the table");
        Check(EmulatorService.BuildLaunchArguments(TargetAvd, new StagedImages(null, null, "table.png"),
            new(CameraSource.AvdDefault, CameraSource.VirtualScene), BootMode.Normal)
            .SequenceEqual([$"@{TargetAvd}", "-camera-back", "virtualscene", "-virtualscene-poster", "table=table.png"]),
            "Rear scene can show the photo on the table only");
        var shared = new CameraConfiguration(CameraSource.Webcam, CameraSource.Webcam, "webcam1", "webcam1");
        Check(shared.WithSingleWebcam(CameraFacing.Rear) == shared with { Front = CameraSource.AvdDefault },
            "Choosing a webcam for the rear camera moves the front webcam camera to its AVD default");
        Check(shared.WithSingleWebcam(CameraFacing.Front) == shared with { Rear = CameraSource.AvdDefault },
            "Choosing a webcam for the front camera moves the rear webcam camera to its AVD default");
        var separate = shared with { FrontWebcam = "webcam0" };
        Check(separate.WithSingleWebcam(CameraFacing.Rear) == separate with { Front = CameraSource.AvdDefault },
            "Different webcams cannot run on both cameras either");
        var single = new CameraConfiguration(CameraSource.AvdDefault, CameraSource.Webcam, RearWebcam: "webcam1");
        Check(single.WithSingleWebcam(CameraFacing.Front) == single, "One webcam camera stays unchanged");

        var cache = new ImageService(Path.Combine(root, "Camera Cache"));
        foreach (var extension in new[] { "jpg", "jpeg", "png", "bmp" })
        {
            var path = Path.Combine(root, $"Test Image.{extension}");
            var original = WriteImage(path, Colors.Red);
            var item = await ImageService.LoadAsync(path);
            Check(item is { Width: 640, Height: 480 } && item.Preview.IsFrozen && item.Bytes == original.Length, $"Loading {extension}");
            var png = await cache.PrepareAsync(path);
            Check(Path.GetExtension(png) == ".png" && (await ImageService.LoadAsync(png)).Width == 640, $"Staging {extension}");
            Check(File.ReadAllBytes(path).SequenceEqual(original), $"Preserving {extension} original");
        }
        var composed = await cache.PrepareAsync(Path.Combine(root, "Test Image.png"), new ImageFraming(0.25, 0, 0.5, 1));
        var positioned = await ImageService.LoadAsync(composed);
        var thumbnail = await ImageService.LoadThumbnailAsync(composed, CancellationToken.None);
        Check(thumbnail is { PixelWidth: 144, PixelHeight: 192, IsFrozen: true }, "Portrait hover thumbnail is size-limited and usable by the UI");
        Check(positioned is { Width: 480, Height: 640 }, "Rotation swaps camera frame dimensions");
        Check(Sample(positioned.Preview, 30, 320).R == 0 && Sample(positioned.Preview, 360, 320).R > 240,
            "Camera framing moves the image right and exposes the background");
        byte[] row = [255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 255, 255];
        var bands = BitmapSource.Create(4, 2, 96, 96, PixelFormats.Bgr24, null, row.Concat(row).ToArray(), 12);
        var wallCrop = ImageComposer.CropWallPoster(bands, ImageFraming.Centered);
        Check(wallCrop is { PixelWidth: 2, PixelHeight: 2 } && Sample(wallCrop, 0, 0) == Sample(bands, 1, 0) &&
            Sample(wallCrop, 1, 0) == Sample(bands, 2, 0), "Square wall crop retains exact source pixels");
        var pannedWallCrop = ImageComposer.CropWallPoster(bands, new ImageFraming(1, 0, 1));
        Check(Sample(pannedWallCrop, 0, 0) == Sample(bands, 0, 0), "Wall crop clamps panning at the image edge");
        var poster = await cache.PrepareAsync(Path.Combine(root, "Test Image.png"), fillWall: true);
        var stagedWall = await ImageService.LoadAsync(poster);
        Check(stagedWall is { Width: 480, Height: 480 }, "Wall crop is staged as a square PNG at source scale");
        var bad = Path.Combine(root, "bad.png");
        await File.WriteAllTextAsync(bad, "not an image");
        await ThrowsAsync<InvalidDataException>(() => ImageService.LoadAsync(bad));
        var unsupported = Path.Combine(root, "test.gif");
        File.Copy(Path.Combine(root, "Test Image.png"), unsupported);
        await ThrowsAsync<InvalidDataException>(() => ImageService.LoadAsync(unsupported));
        await ThrowsAsync<ArgumentException>(() => ImageService.LoadAsync("relative.png"));

        var missing = Path.Combine(root, "missing.png");
        var commands = new List<string>();
        Task<CommandResult> Command(string file, string[] arguments)
        {
            commands.Add($"{Path.GetFileName(file)} {string.Join(' ', arguments)}");
            return Task.FromResult(arguments switch
            {
                ["-list-avds"] => new CommandResult(0, TargetAvd, ""),
                ["-help-camera-front"] => new CommandResult(0, "", "imagefile:<filename>"),
                ["-help-camera-back"] => new CommandResult(0, "emulated", ""),
                _ => throw new Exception("A restart must validate its inputs before contacting ADB.")
            });
        }
        var emulator = new EmulatorService(sdk, cache, new(), Command);
        await ThrowsAsync<FileNotFoundException>(() => emulator.RestartEmulatorWithImageAsync(TargetAvd, missing, "front"));
        Check(commands.SequenceEqual(["emulator.exe -list-avds", "emulator.exe -help-camera-front"]), "Switch validates before stopping");
        Check(!await emulator.SupportsImageInputAsync("back"), "Reject unsupported camera mode");
        await ThrowsAsync<InvalidOperationException>(() => emulator.StartEmulatorAsync("Missing_AVD", missing, "front"));

        var store = new SettingsService(Path.Combine(root, "Settings"));
        Check(store.Load().RecentImages.Count == 0, "Default settings");
        var savedFraming = new ImageFraming(0.25, -0.1, 0.75, 1);
        store.Save(new()
        {
            AndroidSdkPath = sdk.Root, SelectedAvd = TargetAvd, CameraDirection = "back", SelectedImage = bad,
            RecentImages = [bad], Framing = savedFraming
        });
        var settings = store.Load();
        Check(settings.AndroidSdkPath == sdk.Root && settings.SelectedAvd == TargetAvd && settings.CameraDirection == "back" &&
              settings.SelectedImage == bad && settings.RecentImages.SequenceEqual([bad]), "Settings round trip");
        Check(settings.Framing == savedFraming, "Framing settings round trip");
        var savedSources = new CameraConfiguration(CameraSource.Webcam, CameraSource.VirtualScene, "webcam1");
        store.Save(new() { Cameras = savedSources });
        Check(store.Load().Cameras == savedSources, "Independent camera settings round trip");
        store.Save(new() { SelectedAvd = "Other" });
        Check(store.Load().SelectedAvd == "Other", "Settings replacement");
    }

    private static async Task VerifySourcesAsync(string root, string avd, string webcam)
    {
        var sdk = AndroidSdkService.Detect() ?? throw new InvalidOperationException("Android SDK not found.");
        var log = new ActivityLog();
        log.Written += entry => Console.WriteLine(entry.Text);
        var emulator = new EmulatorService(sdk, new(Path.Combine(root, "Camera Cache")), log);
        var adb = new AdbService(sdk, log);
        Check((await emulator.GetWebcamsAsync(avd)).Any(device => device.Id == webcam), "Host webcam discovered");
        var configurations = new[]
        {
            (new CameraConfiguration(CameraSource.Webcam, CameraSource.VirtualScene, webcam), BootMode.Cold),
            (new CameraConfiguration(CameraSource.VirtualScene, CameraSource.Webcam, RearWebcam: webcam), BootMode.Normal)
        };
        foreach (var (cameras, bootMode) in configurations)
        {
            Check(await emulator.StartEmulatorAsync(avd, null, cameras, bootMode), $"{bootMode} boot with independent camera sources");
            try
            {
                var serial = (await emulator.GetRunningDevicesAsync()).Single(device => device.AvdName == avd).Serial;
                var result = await adb.RunAsync("-s", serial, "shell", "dumpsys", "media.camera");
                var output = result.RequireSuccess("Reading Android camera devices");
                Check(output.Contains("Facing: Front", StringComparison.OrdinalIgnoreCase) &&
                    output.Contains("Facing: Back", StringComparison.OrdinalIgnoreCase), "Android registers both cameras");
            }
            finally { await emulator.StopEmulatorAsync(avd); }
        }
    }

    private static async Task IntegrationTestsAsync(string root, string apk, string avd, CameraTest scenario)
    {
        if (!File.Exists(apk))
            throw new FileNotFoundException("Build the camera test APK before running integration tests.", apk);

        var scene = scenario != CameraTest.FixedImage;
        var sdk = AndroidSdkService.Detect() ?? throw new InvalidOperationException("Android SDK not found.");
        var log = new ActivityLog();
        log.Written += entry => Console.WriteLine(entry.Text);
        var emulator = new EmulatorService(sdk, new(Path.Combine(root, "Camera Cache")), log);
        var adb = new AdbService(sdk, log);
        var running = await adb.GetDevicesAsync();
        if (running.Any(device => device.AvdName is null || device.AvdName == avd))
            throw new InvalidOperationException("Close the target AVD and wait for other emulators to be identified before testing.");
        Check((await emulator.GetAvailableAvdsAsync()).Contains(avd), "Target AVD discovery");
        Check(scene ? await emulator.SupportsImageInputAsync("back", true) :
            await emulator.SupportsImageInputAsync("front") && await emulator.SupportsImageInputAsync("back"), "Installed emulator camera options");

        var red = Path.Combine(root, "Red Original.bmp");
        var blue = Path.Combine(root, "Blue Original.jpeg");
        WriteImage(red, scene ? Colors.Magenta : Colors.Red);
        if (!scene)
            WriteImage(blue, Colors.Blue);
        var installed = false;
        var ownsAvd = false;
        try
        {
            Check(await emulator.StartEmulatorAsync(avd, red, scene ? "back" : "front", scene), "Emulator startup");
            ownsAvd = true;
            var serial = await SerialAsync();
            await RunAdbAsync("-s", serial, "install", "-r", "-g", apk);
            installed = true;
            if (scene)
                await VerifySceneMovementAsync(serial);
            else
            {
                await VerifyFrameAsync(serial, "front", "red");
                Check(await emulator.RestartEmulatorWithImageAsync(avd, blue, "front"), "Restart with a different image");
                await VerifyFrameAsync(await SerialAsync(), "front", "blue");
                Check(await emulator.RestartEmulatorWithImageAsync(avd, red, "back"), "Restart with back camera");
                serial = await SerialAsync();
                await VerifyFrameAsync(serial, "back", "red");
            }
            await RunAdbAsync("-s", serial, "uninstall", Package);
            installed = false;
            Check(await emulator.StopEmulatorAsync(avd), "Emulator shutdown");
            ownsAvd = false;
            Check(!await emulator.IsEmulatorRunningAsync(avd), "Emulator disconnected");
        }
        finally
        {
            if (ownsAvd && await emulator.IsEmulatorRunningAsync(avd))
            {
                try
                {
                    if (installed)
                        await RunAdbAsync("-s", await SerialAsync(), "uninstall", Package);
                }
                finally { await emulator.StopEmulatorAsync(avd); }
            }
        }

        async Task<string> SerialAsync() => (await adb.GetDevicesAsync()).Single(device => device.AvdName == avd).Serial;

        async Task<string> RunAdbAsync(params string[] arguments) =>
            (await adb.RunAsync(arguments)).RequireSuccess(string.Join(' ', arguments));

        async Task VerifyFrameAsync(string serial, string facing, string color)
        {
            var token = Guid.NewGuid().ToString("N");
            await RunAdbAsync("-s", serial, "shell", "am", "start", "-S", "-n", $"{Package}/.CameraProbeActivity",
                "--es", "facing", facing, "--es", "token", token);
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var lines = AdbService.Lines(await RunAdbAsync("-s", serial, "logcat", "-d", "-s", "ImageCameraProbe:I"));
                var result = Array.FindLast(lines, line => line.Contains(token, StringComparison.Ordinal));
                if (result is not null)
                {
                    Check(result.Contains($"{token} {facing} {color}", StringComparison.Ordinal), $"Camera frame: {result}");
                    return;
                }
                await Task.Delay(1000);
            }
            throw new TimeoutException($"No {facing} camera frame arrived.");
        }

        async Task VerifySceneMovementAsync(string serial)
        {
            var token = Guid.NewGuid().ToString("N");
            await RunAdbAsync("-s", serial, "shell", "am", "start", "-S", "-n", $"{Package}/.CameraProbeActivity",
                "--es", "facing", "back", "--es", "token", token, "--ez", "scene", "true");
            var before = await WaitForPosterSamplesAsync(_ => true);
            var macro = Path.Combine(sdk.Root, "emulator", "resources", "macros", "Walk_to_image_room");
            var result = await RunAdbAsync("-s", serial, "emu", "automation", "play", macro);
            Check(!result.Contains("KO", StringComparison.Ordinal), $"Emulator accepted scene movement: {result.Trim()}");
            var after = await WaitForPosterSamplesAsync(sample => sample.Count > Math.Max(150, before.Count + 15));
            Check(after.Count > before.Count, $"Wall image entered the camera frame as it moved ({before.Count} to {after.Count} samples)");
            await Task.Delay(1500);
            var settled = await WaitForPosterSamplesAsync(sample => sample.Frame > after.Frame && sample.Count > 150);
            if (scenario == CameraTest.WallFill)
            {
                var blank = Path.Combine(root, "Blue Wall.png");
                var portrait = Path.Combine(root, "Portrait Wall.png");
                WriteImage(blank, Colors.Blue);
                WriteImage(portrait, Colors.Magenta, width: 160, height: 640);
                await emulator.UpdateSceneAsync(avd, serial, blank, ImageFraming.Centered);
                var clear = await WaitForPosterSamplesAsync(sample => sample.Frame > settled.Frame && sample.Count < 10);
                await emulator.UpdateSceneAsync(avd, serial, portrait, ImageFraming.Centered);
                var fitted = await WaitForPosterSamplesAsync(sample => sample.Frame > clear.Frame && sample.Count > 100);
                Check(await emulator.UpdateSceneAsync(avd, serial, portrait, ImageFraming.Centered, fillWall: true),
                    "The square wall crop updated while the camera stayed open");
                var filled = await WaitForPosterSamplesAsync(sample => sample.Frame > fitted.Frame && sample.Count > fitted.Count * 1.4);
                Check(await emulator.IsEmulatorRunningAsync(avd), $"Square crop covered more of the poster ({fitted.Count} to {filled.Count} samples)");
                return;
            }

            Check(await emulator.UpdateSceneAsync(avd, serial, red, new ImageFraming(-0.22, 0, 0.45)),
                "Controller moved the wall image left without restarting");
            var left = await WaitForPosterSamplesAsync(sample => sample.Frame > settled.Frame && sample.Count > 10 &&
                sample.Count < settled.Count / 2);
            Check(await emulator.UpdateSceneAsync(avd, serial, red, new ImageFraming(0.22, 0, 0.45)),
                "Controller moved the wall image right without restarting");
            var right = await WaitForPosterSamplesAsync(sample => sample.Frame > left.Frame && sample.Count > 10 &&
                sample.CenterX > left.CenterX + 5);
            Check(await emulator.IsEmulatorRunningAsync(avd), $"Open rear camera saw the image move right ({left.CenterX} to {right.CenterX} px)");

            async Task<(int Frame, int Count, int CenterX)> WaitForPosterSamplesAsync(
                Func<(int Frame, int Count, int CenterX), bool> matches)
            {
                var marker = $"{token} poster=";
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    var lines = AdbService.Lines(await RunAdbAsync("-s", serial, "logcat", "-d", "-s", "ImageCameraProbe:I"));
                    foreach (var line in lines.Reverse())
                    {
                        var index = line.IndexOf(marker, StringComparison.Ordinal);
                        if (index < 0)
                            continue;
                        var values = line[(index + marker.Length)..].Split(',');
                        if (values.Length == 3 && int.TryParse(values[0], out var frame) &&
                            int.TryParse(values[1], out var count) && int.TryParse(values[2], out var centerX) &&
                            matches((frame, count, centerX)))
                            return (frame, count, centerX);
                    }
                    await Task.Delay(1000);
                }
                throw new TimeoutException("No scene frame matched the expected wall image.");
            }
        }
    }

    private static Color Sample(BitmapSource source, int x, int y)
    {
        var pixels = new byte[4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0)
            .CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixels, 4, 0);
        return Color.FromArgb(pixels[3], pixels[2], pixels[1], pixels[0]);
    }

    private static byte[] WriteImage(string path, Color color, int width = 640, int height = 480)
    {
        var pixels = new byte[width * height * 3];
        for (var index = 0; index < pixels.Length; index += 3)
        {
            pixels[index] = color.B;
            pixels[index + 1] = color.G;
            pixels[index + 2] = color.R;
        }
        BitmapEncoder encoder = Path.GetExtension(path) switch
        {
            ".bmp" => new BmpBitmapEncoder(),
            ".jpg" or ".jpeg" => new JpegBitmapEncoder(),
            _ => new PngBitmapEncoder()
        };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3)));
        using (var output = File.Create(path))
            encoder.Save(output);
        return File.ReadAllBytes(path);
    }

    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T)
        {
            Console.WriteLine($"PASS Rejects {typeof(T).Name}");
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string test)
    {
        if (!condition)
            throw new InvalidOperationException($"FAIL {test}");
        Console.WriteLine($"PASS {test}");
    }
}
