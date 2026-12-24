using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using AndroidImageCamera.Models;

namespace AndroidImageCamera.Services;

internal sealed record StagedImages(string? FixedImage, string? Wall, string? Table);

// A photo shown on the virtual scene's table, with its own framing.
internal sealed record PosterImage(string Path, ImageFraming Framing);

internal sealed class EmulatorService(AndroidSdk sdk, ImageService images, ActivityLog log,
    Func<string, string[], Task<CommandResult>>? runCommand = null)
{
    private readonly AdbService adb = new(sdk, log, runCommand);
    private readonly Func<string, string[], Task<CommandResult>> run = runCommand ?? ProcessService.RunAsync;
    private readonly SemaphoreSlim operationLock = new(1, 1);
    private readonly Dictionary<string, (long Size, DateTime WriteTime, bool Supported)> capabilities = [];
    private readonly ConcurrentDictionary<string, (Task Exit, string Serial, bool UseVirtualScene)> launchedProcesses = new();

    public async Task<List<string>> GetAvailableAvdsAsync()
    {
        RequireEmulator();
        var result = await run(sdk.Emulator, ["-list-avds"]).ConfigureAwait(false);
        return ParseAvds(result.RequireSuccess("AVD discovery"));
    }

    internal static List<string> ParseAvds(string output) => AdbService.Lines(output)
        .Where(line => line.All(character => char.IsLetterOrDigit(character) || character is '_' or '-' or '.'))
        .Distinct(StringComparer.Ordinal).ToList();

    public Task<IReadOnlyList<EmulatorDevice>> GetRunningDevicesAsync() => adb.GetDevicesAsync();

    public async Task<bool> IsEmulatorRunningAsync(string avdName) =>
        (await GetRunningDevicesAsync().ConfigureAwait(false)).Any(device => device.AvdName == avdName);

    public Task<bool> SupportsImageInputAsync(string direction, bool useVirtualScene = false) =>
        SupportsSourceAsync(direction, useVirtualScene ? CameraSource.VirtualScene : CameraSource.FixedImage);

    public async Task<bool> SupportsSourceAsync(string direction, CameraSource source)
    {
        if (source == CameraSource.AvdDefault)
            return true;
        RequireEmulator();
        var option = CameraOption(direction);
        var key = $"{direction}/{source}";
        var file = new FileInfo(sdk.Emulator);
        var size = file.Length;
        var writeTime = file.LastWriteTimeUtc;
        lock (capabilities)
        {
            if (capabilities.TryGetValue(key, out var cached) && cached.Size == size && cached.WriteTime == writeTime)
                return cached.Supported;
        }

        var rearScene = direction == "back" && source == CameraSource.VirtualScene;
        var helpOption = rearScene ? "-help-virtualscene-poster" : $"-help{option}";
        var expectedSyntax = source switch
        {
            CameraSource.FixedImage => "imagefile:<",
            CameraSource.Webcam => "webcam<",
            _ => rearScene ? "<name>=<filename>" : "environment.ini"
        };
        var result = await run(sdk.Emulator, [helpOption]).ConfigureAwait(false);
        var supported = result.ExitCode == 0 && result.Diagnostics.Contains(expectedSyntax, StringComparison.OrdinalIgnoreCase);
        lock (capabilities)
            capabilities[key] = (size, writeTime, supported);
        log.Write("Camera", $"{option} {source} {(supported ? "is available" : "is unavailable")}.");
        return supported;
    }

    public async Task<IReadOnlyList<WebcamDevice>> GetWebcamsAsync(string avdName)
    {
        RequireEmulator();
        var result = await run(sdk.Emulator, [$"@{avdName}", "-webcam-list"]).ConfigureAwait(false);
        result.RequireSuccess("Webcam discovery");
        var webcams = ParseWebcams(result.Diagnostics);
        if (webcams.Count == 0 && !string.IsNullOrWhiteSpace(result.Error))
            log.Write("Camera", result.Error.Trim(), LogLevel.Warning);
        return webcams;
    }

    internal static IReadOnlyList<WebcamDevice> ParseWebcams(string output)
    {
        var current = Regex.Matches(output, @"Camera\s+'([^\r\n]+?)'\s+can be specified by label as\s+'(webcam[0-9]+)'")
            .Select(match => new WebcamDevice(match.Groups[2].Value, match.Groups[1].Value));
        var legacy = Regex.Matches(output, @"Camera\s+'(webcam[0-9]+)'\s+is connected to device\s+'([^\r\n]*)'")
            .Select(match => new WebcamDevice(match.Groups[1].Value, match.Groups[2].Value));
        return current.Concat(legacy)
            .DistinctBy(device => device.Id).ToList();
    }

    public Task<bool> StartEmulatorAsync(string avdName, string imagePath, string cameraDirection, bool useVirtualScene = false,
        ImageFraming? framing = null) =>
        StartEmulatorAsync(avdName, imagePath, SingleCamera(cameraDirection, useVirtualScene), BootMode.WithoutSnapshot, framing);

    public Task<bool> StartEmulatorAsync(string avdName, string? imagePath, CameraConfiguration cameras, BootMode bootMode,
        ImageFraming? framing = null, bool fillWall = false, bool showWall = true, PosterImage? table = null) =>
        RunExclusiveAsync(async () =>
        {
            var preparedImage = await ValidateAndPrepareAsync(avdName, imagePath, cameras, framing, fillWall, showWall, table).ConfigureAwait(false);
            return await StartCoreAsync(avdName, preparedImage, cameras, bootMode).ConfigureAwait(false);
        });

    public Task<bool> StopEmulatorAsync(string avdName) => RunExclusiveAsync(() => StopCoreAsync(avdName));

    public Task<bool> RestartEmulatorWithImageAsync(string avdName, string imagePath, string cameraDirection, bool useVirtualScene = false,
        ImageFraming? framing = null) =>
        RestartEmulatorAsync(avdName, imagePath, SingleCamera(cameraDirection, useVirtualScene), framing);

    public Task<bool> RestartEmulatorAsync(string avdName, string? imagePath, CameraConfiguration cameras,
        ImageFraming? framing = null, bool fillWall = false, bool showWall = true, PosterImage? table = null) =>
        RunExclusiveAsync(async () =>
        {
            var preparedImage = await ValidateAndPrepareAsync(avdName, imagePath, cameras, framing, fillWall, showWall, table).ConfigureAwait(false);
            if (!await StopCoreAsync(avdName).ConfigureAwait(false))
                throw new InvalidOperationException($"{avdName} is no longer connected. Use Launch Emulator.");
            return await StartCoreAsync(avdName, preparedImage, cameras, BootMode.WithoutSnapshot).ConfigureAwait(false);
        });

    public bool CanUpdateScene(string avdName, string serial) =>
        launchedProcesses.TryGetValue(avdName, out var runState) && runState.UseVirtualScene &&
        runState.Serial == serial && !runState.Exit.IsCompleted;

    public Task<bool> UpdateSceneAsync(string avdName, string serial, string? imagePath, ImageFraming framing, bool fillWall = false,
        bool showWall = true, PosterImage? table = null) =>
        RunExclusiveAsync(async () =>
        {
            if (!CanUpdateScene(avdName, serial))
                return false;
            var devices = await GetRunningDevicesAsync().ConfigureAwait(false);
            if (!devices.Any(device => device.AvdName == avdName && device.Serial == serial && device.State == "device"))
                return false;
            var staged = await PreparePostersAsync(imagePath, framing, fillWall, showWall, table).ConfigureAwait(false);
            // Clearing an unselected surface lets the wall and table options change while the camera is open.
            await adb.UpdateSceneImageAsync(serial, "wall", staged.Wall).ConfigureAwait(false);
            await adb.UpdateSceneImageAsync(serial, "table", staged.Table).ConfigureAwait(false);
            return true;
        });

    private async Task<(string? Wall, string? Table)> PreparePostersAsync(string? imagePath, ImageFraming? framing, bool fillWall,
        bool showWall, PosterImage? table)
    {
        // The wall frame is square, so Fill wall crops it; the table poster always shows its whole framed photo.
        var wall = showWall && imagePath is not null
            ? await images.PrepareAsync(imagePath, framing, fillWall).ConfigureAwait(false) : null;
        var tablePoster = table is not null ? await images.PrepareAsync(table.Path, table.Framing).ConfigureAwait(false) : null;
        return (wall, tablePoster);
    }

    private async Task<bool> RunExclusiveAsync(Func<Task<bool>> action)
    {
        await operationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            operationLock.Release();
        }
    }

    private async Task<StagedImages> ValidateAndPrepareAsync(string avdName, string? imagePath,
        CameraConfiguration cameras, ImageFraming? framing, bool fillWall, bool showWall, PosterImage? table)
    {
        if (!(await GetAvailableAvdsAsync().ConfigureAwait(false)).Contains(avdName, StringComparer.Ordinal))
            throw new InvalidOperationException("The selected AVD is unavailable. Refresh the AVD list.");
        if (!await SupportsSourceAsync("front", cameras.Front).ConfigureAwait(false) ||
            !await SupportsSourceAsync("back", cameras.Rear).ConfigureAwait(false))
            throw new InvalidOperationException("The installed emulator does not support the selected camera sources.");
        if (cameras.RequiresImage && imagePath is null)
            throw new InvalidOperationException("Choose an image for the fixed-image camera.");
        if (cameras.Front == CameraSource.Webcam || cameras.Rear == CameraSource.Webcam)
        {
            var webcams = await GetWebcamsAsync(avdName).ConfigureAwait(false);
            if ((cameras.Front == CameraSource.Webcam && !webcams.Any(device => device.Id == cameras.FrontWebcam)) ||
                (cameras.Rear == CameraSource.Webcam && !webcams.Any(device => device.Id == cameras.RearWebcam)))
                throw new InvalidOperationException("A selected webcam is unavailable. Refresh webcams and select an available device.");
            if (cameras.UsesTwoWebcams)
                throw new InvalidOperationException("The emulator can connect a host webcam to only one camera. Choose another source for the other camera.");
        }
        var fixedImage = cameras.RequiresImage ? await images.PrepareAsync(imagePath!, framing).ConfigureAwait(false) : null;
        var scene = cameras.UsesRearScene
            ? await PreparePostersAsync(imagePath, framing, fillWall, showWall, table).ConfigureAwait(false) : default;
        return new(fixedImage, scene.Wall, scene.Table);
    }

    private async Task<bool> StartCoreAsync(string avdName, StagedImages imagePaths,
        CameraConfiguration cameras, BootMode bootMode)
    {
        if (launchedProcesses.TryGetValue(avdName, out var previous) && !previous.Exit.IsCompleted)
            throw new InvalidOperationException($"{avdName} is still running or shutting down. Wait for it to exit before launching.");
        var existing = await GetRunningDevicesAsync().ConfigureAwait(false);
        if (existing.Any(device => device.AvdName == avdName))
            throw new InvalidOperationException($"{avdName} is already running. Use Restart Emulator to apply changes.");
        if (existing.Any(device => device.AvdName is null))
            throw new InvalidOperationException("ADB could not identify a running emulator. Wait for it to connect and refresh devices.");

        var arguments = BuildLaunchArguments(avdName, imagePaths, cameras, bootMode);
        var stagedPaths = new[] { imagePaths.FixedImage, imagePaths.Wall, imagePaths.Table }.OfType<string>().Distinct().ToArray();
        log.Write("Launch", $"emulator.exe {string.Join(' ', arguments)}");
        // The emulator's camera service splits mode values on spaces after parsing its command line.
        var firstImagePath = stagedPaths.FirstOrDefault();
        var process = ProcessService.Start(sdk.Emulator, arguments, firstImagePath is null ? null : Path.GetDirectoryName(firstImagePath));
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var diagnostics = new Queue<string>();
        void Record(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            var message = line;
            foreach (var path in stagedPaths)
                message = message.Replace(path, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)
                    .Replace(path.Replace('\\', '/'), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);
            lock (diagnostics)
            {
                if (diagnostics.Count == 40)
                    diagnostics.Dequeue();
                diagnostics.Enqueue(message);
            }
            if (line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("WARNING", StringComparison.OrdinalIgnoreCase))
                log.Write("Emulator", message, LogLevel.Warning);
        }

        try
        {
            // Child processes can retain the redirected pipes after the emulator process exits.
            process.Exited += (_, _) => exited.TrySetResult();
            process.EnableRaisingEvents = true;
            process.OutputDataReceived += (_, args) => Record(args.Data);
            process.ErrorDataReceived += (_, args) => Record(args.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromMinutes(4))
            {
                if (process.HasExited)
                {
                    await exited.Task.ConfigureAwait(false);
                    throw new InvalidOperationException($"The emulator exited during startup (exit {process.ExitCode}).");
                }

                var devices = await GetRunningDevicesAsync().ConfigureAwait(false);
                var connected = devices.FirstOrDefault(device => device.AvdName == avdName && device.State == "device");
                if (connected is not null && await adb.HasBootedAsync(connected.Serial).ConfigureAwait(false))
                {
                    log.Write("Launch", $"{avdName} booted on {connected.Serial}.");
                    // Keep draining redirected output until the emulator exits.
                    launchedProcesses[avdName] = (ObserveExitAsync(process, avdName, exited.Task), connected.Serial, cameras.UsesRearScene);
                    return true;
                }
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }

            throw new TimeoutException($"{avdName} did not finish booting within four minutes.");
        }
        catch (Exception exception)
        {
            using (process)
                ProcessService.Terminate(process, entireTree: true);
            lock (diagnostics)
                throw new InvalidOperationException($"{exception.Message}{Environment.NewLine}{string.Join(Environment.NewLine, diagnostics)}", exception);
        }
    }

    private async Task ObserveExitAsync(Process process, string avdName, Task exited)
    {
        using (process)
        {
            await exited.ConfigureAwait(false);
            log.Write("Emulator", $"{avdName} exited with code {process.ExitCode}.",
                process.ExitCode == 0 ? LogLevel.Information : LogLevel.Warning);
        }
    }

    private async Task<bool> StopCoreAsync(string avdName)
    {
        var running = (await GetRunningDevicesAsync().ConfigureAwait(false))
            .Where(device => device.AvdName == avdName).ToList();
        if (running.Count == 0)
            return false;
        if (running.Count > 1)
            throw new InvalidOperationException($"Multiple emulators report the AVD {avdName}. Close the extra instance first.");

        var serial = running[0].Serial;
        await adb.StopAsync(running[0]).ConfigureAwait(false);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(45))
        {
            var devices = await GetRunningDevicesAsync().ConfigureAwait(false);
            if (devices.All(device => device.Serial != serial))
            {
                if (launchedProcesses.TryGetValue(avdName, out var runState))
                {
                    try { await runState.Exit.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false); }
                    catch (TimeoutException)
                    {
                        throw new TimeoutException($"{avdName} disconnected from ADB, but the emulator process is still shutting down.");
                    }
                    launchedProcesses.TryRemove(avdName, out _);
                }
                log.Write("Shutdown", $"{avdName} ({serial}) disconnected.");
                return true;
            }
            await Task.Delay(1000).ConfigureAwait(false);
        }

        throw new TimeoutException($"{avdName} ({serial}) did not disconnect after ADB requested shutdown.");
    }

    internal static string[] BuildArguments(string avdName, string stagedImagePath, string direction, bool useVirtualScene = false) =>
        BuildArguments(avdName, stagedImagePath, SingleCamera(direction, useVirtualScene), BootMode.WithoutSnapshot);

    internal static string[] BuildArguments(string avdName, string? stagedImagePath, CameraConfiguration cameras, BootMode bootMode) =>
        BuildArguments(avdName, (stagedImagePath, stagedImagePath), cameras, bootMode);

    internal static string[] BuildArguments(string avdName, (string? FixedImage, string? Poster) imagePaths,
        CameraConfiguration cameras, BootMode bootMode) =>
        BuildLaunchArguments(avdName, new StagedImages(imagePaths.FixedImage, imagePaths.Poster, null), cameras, bootMode);

    internal static string[] BuildLaunchArguments(string avdName, StagedImages imagePaths, CameraConfiguration cameras, BootMode bootMode)
    {
        var arguments = new List<string> { $"@{avdName}" };
        var filename = Path.GetFileName(imagePaths.FixedImage);
        AddCamera("front", cameras.Front, cameras.FrontWebcam);
        AddCamera("back", cameras.Rear, cameras.RearWebcam);
        // Staged images share one directory, which becomes the emulator's working directory.
        if (cameras.UsesRearScene && Path.GetFileName(imagePaths.Wall) is { } wall)
            arguments.AddRange(["-virtualscene-poster", $"wall={wall}"]);
        if (cameras.UsesRearScene && Path.GetFileName(imagePaths.Table) is { } table)
            arguments.AddRange(["-virtualscene-poster", $"table={table}"]);
        if (bootMode == BootMode.Cold)
            arguments.Add("-no-snapshot-load");
        if (bootMode == BootMode.WithoutSnapshot)
            arguments.Add("-no-snapshot");
        return arguments.ToArray();

        void AddCamera(string direction, CameraSource source, string? webcam)
        {
            if (source == CameraSource.AvdDefault)
                return;
            var mode = source switch
            {
                CameraSource.FixedImage when filename is not null => $"imagefile:{filename}",
                CameraSource.Webcam when webcam is not null && Regex.IsMatch(webcam, @"\Awebcam[0-9]+\z") => webcam,
                CameraSource.VirtualScene => direction == "front" ? "environment" : "virtualscene",
                _ => throw new ArgumentException($"Choose a valid source for the {direction} camera.")
            };
            arguments.AddRange([CameraOption(direction), mode]);
        }
    }

    private static CameraConfiguration SingleCamera(string direction, bool useVirtualScene) => (direction, useVirtualScene) switch
    {
        ("front", false) => new(CameraSource.FixedImage, CameraSource.AvdDefault),
        ("back", false) => new(CameraSource.AvdDefault, CameraSource.FixedImage),
        ("back", true) => new(CameraSource.AvdDefault, CameraSource.VirtualScene),
        _ => throw new ArgumentException("Choose a front or rear image camera.")
    };

    private static string CameraOption(string direction) => direction switch
    {
        "front" => "-camera-front",
        "back" => "-camera-back",
        _ => throw new ArgumentException("Choose the front or back camera.")
    };

    private void RequireEmulator()
    {
        if (!sdk.HasEmulator)
            throw new InvalidOperationException("emulator.exe is missing. Choose an SDK with Android Emulator installed.");
    }
}
