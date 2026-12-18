# Contributing

## Set up the project

Use Windows 11 and the .NET 8 SDK. The WPF application and its test runner build from the repository root.

```powershell
dotnet build -c Release
dotnet run
```

For changes involving the emulator, install Android Emulator and Platform-Tools through Android Studio. Use **Browse SDK** in the app if your SDK is outside the default location.

## Test your changes

Run the unit tests before opening a pull request.

```powershell
dotnet run --project tests/AndroidImageCamera.Tests.csproj -c Release
```

For camera changes, the optional integration tests use a stopped `Medium_Phone_API_37.0` AVD, SDK Platform 37.0, Build Tools 36.0.0, and a JDK. The probe script accepts SDK and JDK path overrides. The tests boot the AVD and temporarily install a camera probe that uses synthetic test images.

```powershell
$probe = & .\tests\CameraProbe\Build.ps1
dotnet run --project tests/AndroidImageCamera.Tests.csproj -c Release -- --integration $probe
```

Use `--scene-integration` for rear-scene movement changes or `--wall-fill-integration` for wall cropping changes. Those checks use the emulator’s bundled walking macro.

## Open a pull request

- Keep the change focused. Describe what changed, why, and how you tested it.
- Include the Windows, emulator, and AVD versions for camera or startup bugs. Use synthetic images in screenshots and reproduction steps.
- Keep local photos, captures, and experimental settings in the ignored `local/` directory. Keep build outputs, signing keys, and logs containing local information out of commits.

The project source is licensed under the [MIT License](LICENSE).
