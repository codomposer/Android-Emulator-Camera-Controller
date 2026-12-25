# Android Emulator Image Camera Controller

**Project type:** Windows Desktop Application  
**Framework:** .NET 8  
**UI Framework:** WPF  
**Language:** C#  
**Target OS:** Windows 11  
**Android Emulator:** 37.3.10.0  
**Target AVD:** Medium_Phone_API_37.0

## Using the controller

1. Run `dotnet run` with the .NET 8 Desktop Runtime installed, or open the published `AndroidImageCamera.exe`.
2. Select an AVD. If SDK detection cannot find your installation, use **Browse SDK** and select the folder containing `emulator` and `platform-tools`.
3. Choose independent sources for **Front camera** and **Rear camera**. Use **AVD default** to inherit a camera's Android Studio settings. Select **Host webcam** and choose a device from the list, or click **Refresh Webcams** after connecting one. The emulator connects a host webcam to only one camera: when the rear camera uses a webcam, it skips the front camera's webcam, even a different one. If you choose **Host webcam** for one camera while the other camera uses it, the other camera switches to **AVD default**.
4. Choose a JPG, JPEG, PNG, or BMP image. Click **Show on Front** or **Show on Rear** to direct the selected photo to that camera as a fixed image. Drag the photo in the preview to move it, or use **Zoom**, **Rotate 90°**, and **Reset**. **Recent Images** shows each file’s full path. Hover over a row to see a small thumbnail beside the pointer, or use **Open Recent** to select it.
5. Click **Launch Emulator** and choose a boot mode. **Normal Boot** uses the AVD's default startup behavior, including Quick Boot where available. **Cold Boot** skips loading a saved snapshot and starts Android with the selected camera sources. Use **Restart Emulator** to apply camera source changes, fixed-image framing edits, or a new fixed image to a running AVD.

With **Virtual scene (room)** on the rear camera, launch the AVD from the controller and open its rear camera. The **Wall** and **Table** panels show each surface's photo. Click a panel to edit its photo below: choose an image, open a recent one, drag, zoom, or rotate it. Clear a panel's check box to hide that photo. The wall photo is also the photo for fixed-image cameras. Edits update the dining room while the camera is open. The front **Virtual scene (AVD)** uses the AVD’s configured `environment.ini` and requires emulator and AVD support for that feature. On a test AVD, use Android Studio’s **Show on Disk** action to find the AVD directory. A minimal `environment.ini` there with `version=1` and `scene.mode=imagefile:default.jpg` on separate lines uses the emulator’s bundled test image. [Android Emulator camera and boot options](https://developer.android.com/studio/run/emulator-commandline)

Enable **Fill wall (crop)** to cover the square rear wall frame. The table always shows its whole framed photo. Drag to choose which edges to crop. The controller keeps the original file and stages the retained pixels as a lossless PNG. Clear the option and click **Reset** to show the full photo with the wall frame visible around it.

The controller checks the installed emulator's help for the selected camera options. It stages a lossless PNG copy under `%LOCALAPPDATA%\AndroidEmulatorImageCameraController\CameraImages` and leaves the source image untouched. Identical staged PNGs share a cache entry. Cached copies can be removed after closing emulators that use them. **Restart Emulator** bypasses Quick Boot snapshots so it can apply the updated camera configuration.

### Move the camera around an image

1. Choose an image and select **Virtual scene (room)** under **Rear camera**.
2. Click **Launch Emulator** and choose **Cold Boot**, or click **Restart Emulator** if the selected AVD is already running.
3. Open a camera app in the emulator and switch it to the rear camera.
4. Focus the emulator window and hold **Shift**. Move the mouse to look around, use **W/A/S/D** to move, and use **Q/E** to change height.

The wall photo hangs on the dining room wall and the table photo lies on the dining table in the emulator's 3D scene. The doorway to the dining area is behind the starting viewpoint. You can also use the emulator's **Walk to image room** macro under **Extended controls → Record and Playback → Macro Playback** if your emulator ships with it. [Google's virtual scene controls](https://developers.google.com/ar/develop/java/emulator#control-the-virtual-scene)

### Full-HD and 4K host webcam

The stock emulator offers a host webcam to Android at 1280×960 at most. When the device is in portrait, it also crops the webcam image from its left edge instead of its center, so you must turn the webcam to center your face. To fix both, create a side-by-side SDK folder with a patched copy of the emulator, then select that folder with **Browse SDK**:

```powershell
.\tools\Emulator1080p\New-Emulator1080p.ps1 -Destination D:\Dev\Sdk1080p
```

The script copies the installed emulator, changes its optional 1280×960 webcam size to 1920×1080, centers the webcam crop, and links the other SDK folders to the original installation, which stays unchanged. It supports the Windows x64 emulator 37.3.10 and stops without changes if the emulator differs. Run it again after updating the emulator. For a build from source, apply [camera-capture-windows-1080p.patch](tools/Emulator1080p/camera-capture-windows-1080p.patch) to `platform/external/qemu`.

For a 4K webcam, create a second SDK folder with `-MaxWebcamSize 4K`:

```powershell
.\tools\Emulator1080p\New-Emulator1080p.ps1 -Destination D:\Dev\Sdk4K -MaxWebcamSize 4K
```

It offers 3840×2160 and 1920×1080 to Android. The emulator offers the same sizes for every webcam, so use the 4K folder only with a 4K webcam, and the 1080p folder with a 1080p webcam. Otherwise the emulator scales the smaller image up to 4K. The camera app chooses the photo and video size, so select the largest size in its settings.

In portrait, Android receives a vertical slice of the landscape webcam image, about 607×1080 pixels of a 1920×1080 frame or 1215×2160 pixels of a 3840×2160 frame, and scales it up. Rotate the emulator to landscape to use the full webcam image.

### Running the tests

Run the unit tests and publish the single-file Windows x64 executable from the project root:

```powershell
dotnet run --project tests/AndroidImageCamera.Tests.csproj -c Release
dotnet publish -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:DebugType=None
```

The executable is under `bin\Release\net8.0-windows\win-x64\publish`.

To verify camera frames, start with `Medium_Phone_API_37.0` stopped and use the Android SDK Platform 37.0, Build Tools 36.0.0, and a JDK. The probe build script accepts overrides for the SDK, JDK, platform, and build tools paths.

```powershell
$probe = & .\tests\CameraProbe\Build.ps1
dotnet run --project tests/AndroidImageCamera.Tests.csproj -c Release -- --integration $probe
```

The integration tests boot the AVD, install the local camera probe with camera permission, assert that the front camera changes from red to blue after a restart, and verify the back camera with a red image. On success, the tests remove the probe and confirm that ADB reports the emulator disconnected.

To test movement separately, run `dotnet run --project tests/AndroidImageCamera.Tests.csproj -c Release -- --scene-integration $probe`. The test measures the wall image entering the rear camera’s view as the emulator plays its bundled walking macro, then checks that moving the photo changes its horizontal position while the camera stays open.

Run `dotnet run --project tests/AndroidImageCamera.Tests.csproj -c Release -- --wall-fill-integration $probe` to verify that a square crop covers more of the wall while the rear camera stays open.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for development setup, tests, and pull request guidance.

## License

This project is available under the [MIT License](LICENSE).

---

# 1. Project Overview

Build a Windows desktop application that allows developers to select image files from their computer and use them as camera input when launching an Android Studio Emulator.

The application should provide a graphical interface for managing emulator instances, selecting camera images, choosing camera direction, and restarting the emulator with a different image.

The primary goal is to simplify camera-input testing without requiring developers to manually execute emulator commands in PowerShell.

This application is intended for development and testing environments controlled by the developer.

# 2. Main Features

## 2.1 Emulator Management

The application must:

- Automatically detect the Android SDK installation.
- Locate `emulator.exe`.
- Locate `adb.exe`.
- Retrieve available Android Virtual Devices.
- Display available AVDs in a dropdown.
- Allow users to refresh the AVD list.
- Display the currently selected AVD.
- Launch the selected AVD.
- Stop the selected emulator.
- Detect whether an emulator is already running.
- Display emulator startup and shutdown status.

Default Android SDK location:

```text
%LOCALAPPDATA%\Android\Sdk
```

Important executables:

```text
%LOCALAPPDATA%\Android\Sdk\emulator\emulator.exe

%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe
```

The SDK location must be configurable because developers may install Android Studio in different locations.

## 2.2 Image Management

The application must support:

- JPG
- JPEG
- PNG
- BMP

Users must be able to:

- Browse and select an image.
- Preview the selected image.
- Display the image filename.
- Display image dimensions.
- Display image file size.
- Change the selected image.
- Maintain a list of recently used images.
- Remove images from the recent list.

The application must not modify the original image.

## 2.3 Camera Configuration

Provide the following camera settings:

**Camera direction:**

- Front camera
- Back camera

**Camera source:**

- Image file

The application should construct the appropriate Android Emulator startup arguments.

Example:

```powershell
emulator.exe @Medium_Phone_API_37.0 `
    -camera-front `
    "imagefile:C:/CameraTest/image.jpg"
```

For the rear camera:

```powershell
emulator.exe @Medium_Phone_API_37.0 `
    -camera-back `
    "imagefile:C:/CameraTest/image.jpg"
```

Important: Verify that the installed emulator version accepts the image-file syntax and supported image formats before enabling the launch action.

# 3. Image Switching

Image switching is a central feature.

The application must provide a simple workflow:

1. Select an image.
2. Preview the image.
3. Launch the emulator.
4. Select another image.
5. Stop the running emulator.
6. Relaunch the emulator with the new image.

The application must clearly communicate that changing the image requires restarting the emulator when using startup-based image-file input.

Do not claim that the image can be changed inside an already-running camera session unless that functionality has actually been implemented and verified.

# 4. User Interface

Use a modern Windows desktop interface.

Recommended visual style:

- Clean and minimal.
- Light theme.
- Rounded cards.
- Consistent spacing.
- Clear status indicators.
- Responsive window layout.

## Main Window Layout

### Header

Display:

- Application name.
- Application version.
- Emulator connection status.

### Emulator Section

Controls:

- Android SDK path.
- Browse SDK button.
- AVD dropdown.
- Refresh AVD button.
- Emulator status.

### Image Section

Controls:

- Image preview.
- Choose image button.
- Selected filename.
- Image dimensions.
- Recent images list.

### Camera Settings

Controls:

- Front / Back camera selection.
- Image-file source indicator.

### Actions

Buttons:

- Launch Emulator
- Stop Emulator
- Restart Emulator
- Refresh Devices

### Activity Log

Display:

- Emulator detection.
- Image selection.
- Launch commands.
- Startup results.
- Errors.
- Shutdown results.

Provide a clear button to clear the activity log.

# 5. Technical Architecture

Use a maintainable, modular architecture.

Recommended solution structure:

```text
AndroidEmulatorImageCameraController/
│
├── AndroidEmulatorImageCameraController.sln
│
├── src/
│   └── CameraController/
│       │
│       ├── CameraController.csproj
│       ├── App.xaml
│       ├── App.xaml.cs
│       ├── MainWindow.xaml
│       ├── MainWindow.xaml.cs
│       │
│       ├── Models/
│       │   ├── EmulatorDevice.cs
│       │   ├── CameraConfiguration.cs
│       │   ├── ImageItem.cs
│       │   └── AppSettings.cs
│       │
│       ├── Services/
│       │   ├── AndroidSdkService.cs
│       │   ├── EmulatorService.cs
│       │   ├── AdbService.cs
│       │   ├── ImageService.cs
│       │   ├── ProcessService.cs
│       │   └── SettingsService.cs
│       │
│       ├── ViewModels/
│       │   ├── MainViewModel.cs
│       │   └── ImageViewModel.cs
│       │
│       ├── Views/
│       │   └── MainWindow.xaml
│       │
│       ├── Helpers/
│       │   ├── CommandHelper.cs
│       │   └── FileHelper.cs
│       │
│       └── Resources/
│           └── Styles.xaml
│
├── tests/
│   └── CameraController.Tests/
│
├── README.md
└── LICENSE
```

Use the MVVM pattern.

Keep emulator operations separate from UI logic.

# 6. Emulator Integration

Implement an `EmulatorService` responsible for emulator operations.

Required methods:

```csharp
Task<List<string>> GetAvailableAvdsAsync();

Task<bool> IsEmulatorRunningAsync(string avdName);

Task<bool> StartEmulatorAsync(
    string avdName,
    string imagePath,
    string cameraDirection);

Task<bool> StopEmulatorAsync(string avdName);

Task<bool> RestartEmulatorWithImageAsync(
    string avdName,
    string imagePath,
    string cameraDirection);
```

Use `ProcessStartInfo.ArgumentList` rather than concatenating command strings.

Requirements:

- Support paths containing spaces.
- Capture standard output and standard error.
- Handle process startup failures.
- Avoid blocking the WPF UI thread.
- Provide meaningful error messages.
- Never execute arbitrary shell commands from image filenames or user input.

# 7. Android Debug Bridge Integration

Implement an `AdbService`.

Required operations:

- List connected emulator devices.
- Retrieve emulator serial numbers.
- Identify the AVD associated with each emulator.
- Stop a selected emulator.
- Detect disconnected devices.
- Handle ADB unavailable errors.

Useful commands:

```powershell
adb devices
```

```powershell
adb -s emulator-5554 emu avd name
```

```powershell
adb -s emulator-5554 emu kill
```

Do not assume that the emulator always uses port 5554.

# 8. Android Emulator Camera Integration

The application should use the official Android Emulator camera configuration interface.

For the initial implementation, investigate:

```text
-camera-front
-camera-back
```

And the image-file source format:

```text
imagefile:<image-path>
```

Before launching, validate:

- Image file exists.
- Image format is supported.
- Selected AVD exists.
- Emulator executable exists.
- Camera direction is valid.
- No conflicting emulator instance is running.

The application must not silently fall back to screen capture or claim that an image source is a physical camera.

# 9. Settings Persistence

Persist application settings locally.

Recommended configuration:

```json
{
  "androidSdkPath": "C:\\Android\\Sdk",
  "selectedAvd": "Medium_Phone_API_37.0",
  "cameraDirection": "front",
  "recentImages": []
}
```

Store settings in:

```text
%APPDATA%\AndroidEmulatorImageCameraController\
```

Remember the last selected image and AVD.

# 10. Error Handling

Handle at least the following scenarios:

| Scenario | Expected behavior |
|---|---|
| SDK not found | Show SDK configuration message |
| Emulator executable missing | Display executable error |
| ADB missing | Disable ADB-dependent controls |
| No AVD available | Show empty-state message |
| Image not selected | Disable launch button |
| Image missing | Ask user to select another image |
| Unsupported image | Display format error |
| Emulator already running | Explain restart requirement |
| Emulator startup failure | Display diagnostic output |
| Emulator shutdown failure | Display ADB error |
| Invalid image path | Display path validation error |

# 11. Logging

Implement structured logging.

Recommended library:

- Microsoft.Extensions.Logging

Log:

- Application startup.
- SDK detection.
- AVD discovery.
- Image selection.
- Emulator launch arguments.
- Emulator process errors.
- ADB operations.
- Shutdown operations.

Never log unnecessary personal information or image contents.

# 12. Development Environment

Required software:

- Windows 11.
- Visual Studio 2022 or compatible .NET IDE.
- .NET 8 SDK.
- Android Studio.
- Android SDK Emulator.
- Android SDK Platform Tools.

Target environment:

```text
Android Emulator Version: 37.3.10.0

AVD:
Medium_Phone_API_37.0
```

# 13. Build Instructions

Build:

```powershell
dotnet build -c Release
```

```powershell
dotnet publish AndroidImageCamera.csproj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:DebugType=None
```

Run:

```powershell
dotnet run
```

Publish as a self-contained Windows executable:

```powershell
dotnet publish -c Release `
    -r win-x64 `
    --self-contained true `
    /p:PublishSingleFile=true
```

# 14. Testing Requirements

Create unit tests for:

- SDK path detection.
- AVD list parsing.
- Image file validation.
- Camera argument construction.
- Image switching workflow.
- ADB device parsing.
- Settings persistence.

Create integration tests for:

- Emulator startup.
- Emulator shutdown.
- Front camera configuration.
- Back camera configuration.
- Image-file camera input.
- Restarting with a different image.

Test the complete workflow on:

```text
Medium_Phone_API_37.0
```

Verify camera access in a developer-controlled Android application or test page.

# 15. Implementation Phases

## Phase 1: Basic Application

- Create WPF application.
- Build main window.
- Detect Android SDK.
- List available AVDs.

## Phase 2: Image Management

- Image selection.
- Image preview.
- Image validation.
- Recent image history.

## Phase 3: Emulator Integration

- Build emulator command arguments.
- Launch emulator.
- Stop emulator.
- Detect running emulator.

## Phase 4: Image Switching

- Select another image.
- Stop existing emulator.
- Restart with the new image.
- Display operation status.

## Phase 5: Settings and Logging

- Save settings.
- Restore previous configuration.
- Implement application logging.
- Improve error handling.

## Phase 6: Testing and Release

- Unit tests.
- Integration tests.
- Windows 11 compatibility testing.
- Publish standalone executable.

# 16. Definition of Done

The project is complete when:

1. The application launches successfully on Windows 11.
2. It detects the Android SDK automatically.
3. It discovers `Medium_Phone_API_37.0`.
4. It allows the user to select and preview an image.
5. It launches the selected emulator with the configured image-file camera source.
6. It supports front and rear camera selection where supported.
7. It allows switching images by restarting the emulator.
8. It can stop the selected emulator.
9. It remembers user settings.
10. It provides useful diagnostics when something fails.
11. The complete source code builds successfully.

**Important implementation principle:** Do not assume an emulator command-line option works merely because it appears in a proposed example. Verify the installed emulator's actual supported syntax and test image-file support before treating that functionality as complete.
