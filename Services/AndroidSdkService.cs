using System.IO;

namespace AndroidImageCamera.Services;

internal sealed record AndroidSdk(string Root)
{
    public string Emulator => Path.Combine(Root, "emulator", "emulator.exe");
    public string Adb => Path.Combine(Root, "platform-tools", "adb.exe");
    public bool HasEmulator => File.Exists(Emulator);
    public bool HasAdb => File.Exists(Adb);
}

internal static class AndroidSdkService
{
    public static AndroidSdk? Detect() => Detect(
    [
        Environment.GetEnvironmentVariable("ANDROID_HOME"),
        Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk")
    ]);

    internal static AndroidSdk? Detect(IEnumerable<string?> paths)
    {
        var installed = paths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => new AndroidSdk(path!)).Where(sdk => sdk.HasEmulator || sdk.HasAdb).ToList();
        return installed.FirstOrDefault(sdk => sdk.HasEmulator && sdk.HasAdb) ?? installed.FirstOrDefault();
    }
}
