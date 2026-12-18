using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AndroidImageCamera.Models;
using AndroidImageCamera.Services;
using Microsoft.Win32;

namespace AndroidImageCamera.ViewModels;

internal sealed record CameraChoice(string Label, CameraSource Source);
internal sealed record RecentImage(string Path)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

internal sealed class MainViewModel : INotifyPropertyChanged
{
    private const string PreferredAvd = "Medium_Phone_API_37.0";
    private readonly SettingsService settingsStore = new(SettingsService.DirectoryPath);
    private readonly ImageService images = new(ImageService.CacheDirectory);
    private readonly ActivityLog log = new();
    private readonly Dispatcher dispatcher;
    private readonly AppSettings settings;
    private readonly Func<BootMode?> chooseBootMode;
    private readonly DispatcherTimer poll;
    private readonly DispatcherTimer framingTimer;
    private AndroidSdk? sdk;
    private EmulatorService? emulator;
    private IReadOnlyList<EmulatorDevice> devices = [];
    private ImageItem? image;
    private ImageFraming framing = ImageFraming.Centered;
    private bool updatingFraming;
    private string? selectedAvd;
    private CameraConfiguration cameras;
    private IReadOnlyList<WebcamDevice> webcams = [];
    private string actionStatus = "Detecting Android SDK…";
    private string? busyStatus;
    private string? deviceError;
    private bool busy;
    private bool polling;
    private bool cameraSupported;
    private bool deviceStateKnown;
    private RecentImage? selectedRecent;
    private RecentImage? hoveredRecent;
    private BitmapSource? recentHoverPreview;
    private CancellationTokenSource? hoverRequest;

    public MainViewModel(Dispatcher dispatcher, Func<BootMode?> chooseBootMode)
    {
        this.dispatcher = dispatcher;
        this.chooseBootMode = chooseBootMode;
        log.Written += AppendLog;
        log.Write("Application", "Controller started.");
        try
        {
            settings = settingsStore.Load();
        }
        catch (Exception exception)
        {
            settings = new();
            log.Write("Settings", $"Could not restore settings. {exception.Message}", LogLevel.Warning);
        }

        cameras = settings.Cameras ?? (settings.CameraDirection, settings.UseVirtualScene, settings.SelectedImage) switch
        {
            ("back", true, _) => new(CameraSource.AvdDefault, CameraSource.VirtualScene),
            ("back", _, not null) => new(CameraSource.AvdDefault, CameraSource.FixedImage),
            (_, _, not null) => new(CameraSource.FixedImage, CameraSource.AvdDefault),
            _ => new(CameraSource.AvdDefault, CameraSource.AvdDefault)
        };
        cameras = cameras with
        {
            Front = Enum.IsDefined(cameras.Front) ? cameras.Front : CameraSource.AvdDefault,
            Rear = Enum.IsDefined(cameras.Rear) ? cameras.Rear : CameraSource.AvdDefault
        };
        if (settings.Framing is { } saved && double.IsFinite(saved.X) && double.IsFinite(saved.Y) &&
            double.IsFinite(saved.Zoom))
            framing = new(Math.Clamp(saved.X, -1, 1), Math.Clamp(saved.Y, -1, 1),
                Math.Clamp(saved.Zoom, 0.25, 3), saved.QuarterTurns % 4);
        foreach (var path in (settings.RecentImages ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase).Take(12))
            RecentImages.Add(new(path));

        BrowseSdkCommand = new(BrowseSdkAsync, () => IsIdle);
        RefreshAvdsCommand = new(() => RunAsync("Discovering AVDs…", RefreshAvdsAsync), () => IsIdle && sdk is not null);
        RefreshDevicesCommand = new(() => RunAsync("Refreshing devices…", async () =>
        {
            await RefreshDevicesAsync();
            SetStatus(deviceStateKnown ? "Device list refreshed." : "Could not refresh devices. See Activity log.");
        }), () => IsIdle && sdk?.HasAdb == true);
        ChooseImageCommand = new(ChooseImageAsync, () => IsIdle);
        OpenRecentCommand = new(() => SelectImageAsync(SelectedRecent!.Path), () => IsIdle && SelectedRecent is not null);
        RemoveRecentCommand = new(RemoveRecentAsync, () => IsIdle && SelectedRecent is not null);
        ShowImageOnFrontCommand = new(() => ChangeCameraSourcesAsync(cameras.WithImageOn(CameraFacing.Front)), () => CanFrameImage);
        ShowImageOnRearCommand = new(() => ChangeCameraSourcesAsync(cameras.WithImageOn(CameraFacing.Rear)), () => CanFrameImage);
        RefreshWebcamsCommand = new(() => RunAsync("Finding host webcams…", RefreshWebcamsAsync),
            () => IsIdle && SelectedAvd is not null && sdk?.HasEmulator == true);
        LaunchCommand = new(LaunchAsync, () => CanLaunch && RunningAvd is null && devices.All(device => device.AvdName is not null));
        StopCommand = new(() => OperateAsync(Operation.Stop), () => IsIdle && deviceStateKnown && RunningAvd is not null);
        RestartCommand = new(() => OperateAsync(Operation.Restart), () => CanLaunch && RunningAvd is not null &&
            devices.All(device => device.AvdName is not null) && devices.Count(device => device.AvdName == SelectedAvd) == 1);
        ClearLogCommand = new(() =>
        {
            Entries.Clear();
            return Task.CompletedTask;
        });
        RotateImageCommand = new(() =>
        {
            ChangeFraming(framing with { QuarterTurns = (framing.QuarterTurns + 1) % 4 });
            return Task.CompletedTask;
        }, () => CanFrameImage);
        ResetFramingCommand = new(() =>
        {
            ChangeFraming(ImageFraming.Centered);
            return Task.CompletedTask;
        }, () => CanFrameImage && framing != ImageFraming.Centered);

        poll = new(TimeSpan.FromSeconds(4), DispatcherPriority.Background, OnPoll, dispatcher);
        poll.Stop();
        framingTimer = new(TimeSpan.FromMilliseconds(220), DispatcherPriority.Background, ApplyLatestFraming, dispatcher);
        framingTimer.Stop();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<string> Avds { get; } = [];
    public ObservableCollection<RecentImage> RecentImages { get; } = [];
    public ObservableCollection<LogEntry> Entries { get; } = [];
    public IReadOnlyList<CameraChoice> FrontCameraModes { get; } =
        [new("AVD default", CameraSource.AvdDefault), new("Fixed image", CameraSource.FixedImage),
         new("Host webcam", CameraSource.Webcam), new("Virtual scene (AVD)", CameraSource.VirtualScene)];
    public IReadOnlyList<CameraChoice> RearCameraModes { get; } =
        [new("AVD default", CameraSource.AvdDefault), new("Fixed image", CameraSource.FixedImage),
         new("Host webcam", CameraSource.Webcam), new("Virtual scene (room)", CameraSource.VirtualScene)];
    public IReadOnlyList<WebcamDevice> Webcams => webcams;
    public bool FrontUsesWebcam => cameras.Front == CameraSource.Webcam;
    public bool RearUsesWebcam => cameras.Rear == CameraSource.Webcam;
    public bool FrontUsesEnvironment => cameras.Front == CameraSource.VirtualScene;
    public string CameraInstructions => cameras.UsesRearScene
        ? "In the emulator, hold Shift and use the mouse and W/A/S/D to find the dining room wall."
        : "Restart the emulator to apply camera source changes.";
    public string WebcamStatus => FrontUsesWebcam || RearUsesWebcam
        ? webcams.Count == 0 ? "No host webcam found. Check Windows camera access and refresh." :
            !WebcamSelectionValid ? "Select an available, different webcam for each webcam source." : ""
        : "";
    public string Version => $"v{typeof(MainViewModel).Assembly.GetName().Version!.ToString(3)}";
    public string SdkPath => sdk?.Root ?? "No Android SDK selected";
    public ImageItem? Image
    {
        get => image;
        private set
        {
            if (Set(ref image, value))
                RefreshFraming();
        }
    }
    public DrawingImage? FramedPreview { get; private set; }
    public BitmapSource? RecentHoverPreview
    {
        get => recentHoverPreview;
        private set => Set(ref recentHoverPreview, value);
    }
    public bool CanFrameImage => IsIdle && Image is not null;
    public bool ShowWallFit => cameras.UsesRearScene;
    public bool FillWall
    {
        get => settings.FillWall;
        set
        {
            if (value == settings.FillWall)
                return;
            settings.FillWall = value;
            Notify();
            Notify(nameof(MinimumImageZoom));
            RefreshFraming();
            QueueFramingUpdate();
        }
    }
    public double MinimumImageZoom => ShowWallFit && FillWall ? 1 : 0.25;
    public double ImageZoom
    {
        get => Math.Max(framing.Zoom, MinimumImageZoom);
        set
        {
            var zoom = Math.Clamp(value, MinimumImageZoom, 3);
            if (zoom != ImageZoom)
                ChangeFraming(framing with { Zoom = zoom });
        }
    }
    public string FramingInstructions => CanUpdateLive
        ? "Drag the photo to move it in the open rear camera."
        : cameras.UsesRearScene
            ? "Drag to move the photo. Live framing starts when you launch the 3D scene from this app."
            : cameras.RequiresImage
                ? "Drag to move the photo. Fixed-image cameras apply framing on launch or restart."
                : "Select a fixed-image camera or rear virtual scene to use this photo.";
    public bool IsIdle => !busy;
    public string ActionStatus => busyStatus ?? actionStatus;

    private EmulatorDevice? RunningAvd => devices.FirstOrDefault(device => device.AvdName == SelectedAvd && SelectedAvd is not null);
    private bool WebcamSelectionValid =>
        (!FrontUsesWebcam || webcams.Any(device => device.Id == FrontWebcam)) &&
        (!RearUsesWebcam || webcams.Any(device => device.Id == RearWebcam)) &&
        (!FrontUsesWebcam || !RearUsesWebcam || FrontWebcam != RearWebcam);
    private bool CanLaunch => IsIdle && deviceStateKnown && cameraSupported && SelectedAvd is not null &&
        (!cameras.RequiresImage || Image is not null) && WebcamSelectionValid;
    private bool CanUpdateLive => cameras.UsesRearScene && deviceStateKnown && SelectedAvd is { } avd &&
        RunningAvd is { State: "device" } device && emulator?.CanUpdateScene(avd, device.Serial) == true;

    public string DeviceStatus => deviceError ?? (sdk?.HasAdb != true ? "ADB unavailable" :
        !deviceStateKnown ? "Checking emulator connection…" :
        RunningAvd is { } running ? $"{running.AvdName}  ·  {running.Serial}  ·  {running.State}" :
        devices.Any(device => device.AvdName is null) ? "An emulator is connecting or could not be identified" :
        SelectedAvd is null ? $"{devices.Count} emulator(s) connected" : $"{SelectedAvd} is stopped");

    public string ConnectionStatus => !deviceStateKnown ? "Connection unknown" :
        RunningAvd is { State: "device" } ? "Selected AVD connected" :
        devices.Count == 0 ? "No emulator connected" : $"{devices.Count} emulator(s) detected";

    public string? SelectedAvd
    {
        get => selectedAvd;
        set
        {
            if (!Set(ref selectedAvd, value))
                return;
            if (value is not null)
            {
                settings.SelectedAvd = value;
                Save();
            }
            RefreshState();
        }
    }

    public CameraSource FrontCamera
    {
        get => cameras.Front;
        set => _ = ChangeCameraSourcesAsync(cameras with { Front = value });
    }

    public CameraSource RearCamera
    {
        get => cameras.Rear;
        set => _ = ChangeCameraSourcesAsync(cameras with { Rear = value });
    }

    public string? FrontWebcam
    {
        get => cameras.FrontWebcam;
        set => ChangeWebcam(cameras with { FrontWebcam = value });
    }

    public string? RearWebcam
    {
        get => cameras.RearWebcam;
        set => ChangeWebcam(cameras with { RearWebcam = value });
    }

    private Task ChangeCameraSourcesAsync(CameraConfiguration updated)
    {
        if (cameras == updated)
            return Task.CompletedTask;
        cameras = updated;
        Save();
        cameraSupported = false;
        Notify(nameof(FrontCamera));
        Notify(nameof(RearCamera));
        Notify(nameof(FrontUsesWebcam));
        Notify(nameof(RearUsesWebcam));
        Notify(nameof(FrontUsesEnvironment));
        Notify(nameof(CameraInstructions));
        Notify(nameof(ShowWallFit));
        Notify(nameof(MinimumImageZoom));
        RefreshFraming();
        RefreshState();
        return emulator is null ? Task.CompletedTask : RunAsync("Checking camera sources…", CheckCameraAsync);
    }

    private void ChangeWebcam(CameraConfiguration updated)
    {
        if (cameras == updated)
            return;
        cameras = updated;
        Save();
        Notify(nameof(FrontWebcam));
        Notify(nameof(RearWebcam));
        RefreshState();
    }

    public RecentImage? SelectedRecent
    {
        get => selectedRecent;
        set
        {
            if (Set(ref selectedRecent, value))
                RefreshState();
        }
    }

    public UiCommand BrowseSdkCommand { get; }
    public UiCommand RefreshAvdsCommand { get; }
    public UiCommand RefreshDevicesCommand { get; }
    public UiCommand RefreshWebcamsCommand { get; }
    public UiCommand ChooseImageCommand { get; }
    public UiCommand OpenRecentCommand { get; }
    public UiCommand RemoveRecentCommand { get; }
    public UiCommand ShowImageOnFrontCommand { get; }
    public UiCommand ShowImageOnRearCommand { get; }
    public UiCommand LaunchCommand { get; }
    public UiCommand StopCommand { get; }
    public UiCommand RestartCommand { get; }
    public UiCommand ClearLogCommand { get; }
    public UiCommand RotateImageCommand { get; }
    public UiCommand ResetFramingCommand { get; }

    public async Task InitializeAsync()
    {
        await RunAsync("Detecting Android SDK…", async () =>
        {
            if (settings.SelectedImage is { } path)
            {
                try { Image = await ImageService.LoadAsync(path); }
                catch (Exception exception)
                {
                    log.Write("Image", $"Could not restore the last image. {exception.Message}", LogLevel.Warning);
                }
            }

            var detected = settings.AndroidSdkPath is { Length: > 0 } configured && Path.IsPathFullyQualified(configured)
                ? new AndroidSdk(configured) : AndroidSdkService.Detect();
            if (detected is null)
            {
                SetStatus("Android SDK not found. Choose its installation folder.");
                log.Write("SDK", actionStatus, LogLevel.Warning);
                return;
            }
            await ConfigureSdkAsync(detected);
            if (settings.SelectedImage is not null && Image is null)
                SetStatus($"{actionStatus} The last image could not be opened. Choose another image.");
        });
        poll.Start();
    }

    private async Task BrowseSdkAsync()
    {
        var dialog = new OpenFolderDialog { Title = "Select the Android SDK folder" };
        if (sdk is not null && Directory.Exists(sdk.Root))
            dialog.InitialDirectory = sdk.Root;
        if (dialog.ShowDialog() == true)
            await RunAsync("Checking Android SDK…", () => ConfigureSdkAsync(new(dialog.FolderName)));
    }

    private async Task ConfigureSdkAsync(AndroidSdk selected)
    {
        sdk = selected;
        emulator = new(sdk, images, log);
        devices = [];
        deviceError = null;
        deviceStateKnown = false;
        cameraSupported = false;
        webcams = [];
        Notify(nameof(Webcams));
        settings.AndroidSdkPath = sdk.Root;
        Save();
        Notify(nameof(SdkPath));
        log.Write("SDK", $"SDK checked. Emulator {(sdk.HasEmulator ? "found" : "missing")}, ADB {(sdk.HasAdb ? "found" : "missing")}.");
        await RefreshAvdsAsync();
        if (sdk.HasAdb)
            await RefreshDevicesAsync();
        else
            SetStatus($"{actionStatus} adb.exe is missing. Install Android SDK Platform-Tools.");
    }

    private async Task RefreshAvdsAsync()
    {
        var preferred = SelectedAvd ?? settings.SelectedAvd;
        Avds.Clear();
        SelectedAvd = null;
        if (sdk?.HasEmulator != true)
        {
            SetStatus("emulator.exe is missing. Choose an SDK with Android Emulator installed.");
            log.Write("SDK", actionStatus, LogLevel.Warning);
            return;
        }

        foreach (var avd in await emulator!.GetAvailableAvdsAsync())
            Avds.Add(avd);
        SelectedAvd = Avds.Contains(preferred ?? "") ? preferred :
            Avds.Contains(PreferredAvd) ? PreferredAvd : Avds.FirstOrDefault();
        log.Write("AVDs", $"Found {Avds.Count} AVD(s).");
        await CheckCameraAsync();
    }

    private async Task CheckCameraAsync()
    {
        cameraSupported = sdk?.HasEmulator == true &&
            await emulator!.SupportsSourceAsync("front", cameras.Front) &&
            await emulator.SupportsSourceAsync("back", cameras.Rear);
        if (cameraSupported && SelectedAvd is not null && (FrontUsesWebcam || RearUsesWebcam))
            await RefreshWebcamsAsync();
        SetStatus(sdk?.HasEmulator != true ? "emulator.exe is missing. Install Android Emulator." :
            Avds.Count == 0 ? "No AVDs found. Create a virtual device in Android Studio and refresh." :
            !cameraSupported ? "The installed emulator does not advertise support for the selected camera sources." :
            !sdk.HasAdb ? "adb.exe is missing. Install Android SDK Platform-Tools." :
            cameras.RequiresImage && Image is null ? "Choose a photo for the fixed-image camera." :
            RunningAvd is not null ? "Use Restart Emulator to apply the camera sources." : "Camera sources are ready.");
    }

    private async Task RefreshWebcamsAsync()
    {
        var current = await emulator!.GetWebcamsAsync(SelectedAvd!);
        var front = current.Any(device => device.Id == FrontWebcam) ? FrontWebcam : current.FirstOrDefault()?.Id;
        var rear = current.Any(device => device.Id == RearWebcam) ? RearWebcam :
            current.FirstOrDefault(device => !FrontUsesWebcam || device.Id != front)?.Id;
        webcams = current;
        Notify(nameof(Webcams));
        ChangeWebcam(cameras with { FrontWebcam = front, RearWebcam = rear });
        Notify(nameof(FrontWebcam));
        Notify(nameof(RearWebcam));
        RefreshState();
    }

    private async Task RefreshDevicesAsync()
    {
        var service = emulator!;
        try
        {
            var current = await service.GetRunningDevicesAsync();
            if (service != emulator)
                return;
            if (!deviceStateKnown || !current.SequenceEqual(devices))
                log.Write("ADB", current.Count == 0 ? "No emulators detected." :
                    string.Join(", ", current.Select(device => $"{device.Serial}: {device.AvdName ?? "unidentified"} ({device.State})")));
            devices = current;
            deviceError = null;
            deviceStateKnown = true;
        }
        catch (Exception exception)
        {
            if (service != emulator)
                return;
            if (deviceError is null)
                log.Write("ADB", exception.Message, LogLevel.Error);
            deviceStateKnown = false;
            deviceError = "ADB unavailable. See Activity log.";
        }
        RefreshState();
    }

    private async void OnPoll(object? sender, EventArgs args)
    {
        if (!IsIdle || polling || sdk?.HasAdb != true)
            return;
        polling = true;
        try { await RefreshDevicesAsync(); }
        finally { polling = false; }
    }

    private async Task ChooseImageAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a camera image",
            Filter = "Supported images|*.jpg;*.jpeg;*.png;*.bmp",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true)
            await SelectImageAsync(dialog.FileName);
    }

    private Task SelectImageAsync(string path) => RunAsync("Loading image preview…", async () =>
    {
        var selected = await ImageService.LoadAsync(path);
        if (!string.Equals(Image?.Path, selected.Path, StringComparison.OrdinalIgnoreCase))
            framing = ImageFraming.Centered;
        Image = selected;
        settings.SelectedImage = Image.Path;
        var previous = RecentImages.FirstOrDefault(item => item.Path.Equals(Image.Path, StringComparison.OrdinalIgnoreCase));
        if (previous is not null)
            RecentImages.Remove(previous);
        RecentImages.Insert(0, new(Image.Path));
        if (RecentImages.Count > 12)
            RecentImages.RemoveAt(RecentImages.Count - 1);
        Save();
        log.Write("Image", $"Selected {Image.FileName} ({Image.Details}).");
        if (CanUpdateLive)
            QueueFramingUpdate();
        SetStatus(!cameras.RequiresImage && !cameras.UsesRearScene
            ? "Image selected. Choose a fixed-image camera or rear virtual scene to use it."
            : RunningAvd is null || CanUpdateLive ? "Image selected." :
                "Image selected. Use Restart Emulator to apply it.");
    });

    public void MoveImage(double x, double y)
    {
        if (CanFrameImage)
            ChangeFraming(framing with { X = Math.Clamp(framing.X + x, -1, 1), Y = Math.Clamp(framing.Y + y, -1, 1) });
    }

    private void ChangeFraming(ImageFraming updated)
    {
        if (!CanFrameImage || framing == updated)
            return;
        framing = updated;
        RefreshFraming();
        QueueFramingUpdate();
    }

    private void RefreshFraming()
    {
        FramedPreview = Image is { } selected ? ImageComposer.Preview(selected.Preview, framing, ShowWallFit && FillWall) : null;
        Notify(nameof(FramedPreview));
        Notify(nameof(ImageZoom));
        Notify(nameof(CanFrameImage));
        CommandManager.InvalidateRequerySuggested();
    }

    private void QueueFramingUpdate()
    {
        framingTimer.Start();
    }

    private async void ApplyLatestFraming(object? sender, EventArgs args)
    {
        framingTimer.Stop();
        if (!IsIdle || updatingFraming)
        {
            framingTimer.Start();
            return;
        }
        Save();
        if (!CanUpdateLive || Image is not { } selected)
            return;
        var service = emulator!;
        var current = framing;
        var fillWall = FillWall;
        updatingFraming = true;
        try
        {
            if (await service.UpdateSceneAsync(SelectedAvd!, RunningAvd!.Serial, selected.Path, current, fillWall) &&
                IsIdle && CanUpdateLive && service == emulator && Image == selected && framing == current && FillWall == fillWall)
                SetStatus("Camera framing updated.");
        }
        catch (Exception exception)
        {
            log.Write("Camera", exception.Message, LogLevel.Error);
            if (IsIdle && service == emulator)
                SetStatus("Live framing could not be applied. Use Restart Emulator to apply the current framing.");
        }
        finally { updatingFraming = false; }
    }

    private Task RemoveRecentAsync()
    {
        var item = SelectedRecent!;
        HideRecentPreview(item);
        RecentImages.Remove(item);
        Save();
        return Task.CompletedTask;
    }

    public async Task ShowRecentPreviewAsync(RecentImage item)
    {
        hoverRequest?.Cancel();
        hoveredRecent = item;
        RecentHoverPreview = null;

        using var request = new CancellationTokenSource();
        hoverRequest = request;
        try
        {
            await Task.Delay(120, request.Token);
            var thumbnail = await ImageService.LoadThumbnailAsync(item.Path, request.Token);
            if (!request.IsCancellationRequested)
                RecentHoverPreview = thumbnail;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or FormatException)
        {
            // Hovering over a missing or unreadable recent file leaves the main preview visible.
        }
        finally
        {
            if (hoverRequest == request)
                hoverRequest = null;
        }
    }

    public void HideRecentPreview(RecentImage? item = null)
    {
        if (item is not null && !ReferenceEquals(hoveredRecent, item))
            return;
        hoveredRecent = null;
        hoverRequest?.Cancel();
        RecentHoverPreview = null;
    }

    private enum Operation { Launch, Stop, Restart }

    private Task LaunchAsync() => chooseBootMode() is { } bootMode
        ? OperateAsync(Operation.Launch, bootMode)
        : Task.CompletedTask;

    private Task OperateAsync(Operation operation, BootMode bootMode = BootMode.Normal) => RunAsync(operation switch
    {
        Operation.Stop => "Stopping emulator…",
        Operation.Restart => "Restarting emulator with the selected camera sources…",
        _ => "Launching emulator and waiting for Android to boot…"
    }, async () =>
    {
        try
        {
            var avd = SelectedAvd!;
            var status = operation switch
            {
                Operation.Stop => await emulator!.StopEmulatorAsync(avd) ? "Emulator stopped." : "Emulator already disconnected.",
                Operation.Restart => await emulator!.RestartEmulatorAsync(avd, Image?.Path, cameras, framing, FillWall) ? "Emulator restarted." : "Restart failed.",
                _ => await emulator!.StartEmulatorAsync(avd, Image?.Path, cameras, bootMode, framing, FillWall) ? "Emulator is running." : "Launch failed."
            };
            SetStatus(status);
        }
        finally { await RefreshDevicesAsync(); }
    });

    private async Task RunAsync(string status, Func<Task> action)
    {
        busy = true;
        busyStatus = status;
        Notify(nameof(IsIdle));
        RefreshState();
        try { await action(); }
        catch (Exception exception)
        {
            var firstLine = AdbService.Lines(exception.Message).FirstOrDefault() ?? "The operation failed.";
            SetStatus(firstLine);
            log.Write("Operation", exception.Message, LogLevel.Error);
        }
        finally
        {
            busy = false;
            busyStatus = null;
            Notify(nameof(IsIdle));
            RefreshState();
        }
    }

    private void SetStatus(string message)
    {
        actionStatus = message;
        Notify(nameof(ActionStatus));
    }

    private void Save()
    {
        settings.RecentImages = RecentImages.Select(item => item.Path).ToList();
        settings.Framing = framing;
        settings.Cameras = cameras;
        try { settingsStore.Save(settings); }
        catch (Exception exception) { log.Write("Settings", $"Could not save settings. {exception.Message}", LogLevel.Warning); }
    }

    private void AppendLog(LogEntry entry)
    {
        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => AppendLog(entry));
            return;
        }
        if (Entries.Count >= 300)
            Entries.RemoveAt(0);
        Entries.Add(entry);
    }

    private void RefreshState()
    {
        Notify(nameof(ActionStatus));
        Notify(nameof(DeviceStatus));
        Notify(nameof(ConnectionStatus));
        Notify(nameof(CanFrameImage));
        Notify(nameof(FramingInstructions));
        Notify(nameof(WebcamStatus));
        CommandManager.InvalidateRequerySuggested();
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Notify(name);
        return true;
    }

    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

internal sealed class UiCommand(Func<Task> execute, Func<bool>? enabled = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => enabled?.Invoke() ?? true;

    public async void Execute(object? parameter)
    {
        if (CanExecute(parameter))
            await execute();
    }
}
