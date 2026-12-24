using System.Text.RegularExpressions;
using AndroidImageCamera.Models;

namespace AndroidImageCamera.Services;

internal sealed class AdbService(AndroidSdk sdk, ActivityLog log,
    Func<string, string[], Task<CommandResult>>? runCommand = null)
{
    public async Task<IReadOnlyList<EmulatorDevice>> GetDevicesAsync()
    {
        var output = (await RunAsync("devices").ConfigureAwait(false)).RequireSuccess("ADB device discovery");
        return await Task.WhenAll(ParseDevices(output).Select(IdentifyAsync)).ConfigureAwait(false);
    }

    private async Task<EmulatorDevice> IdentifyAsync(EmulatorDevice device)
    {
        var result = await RunAsync("-s", device.Serial, "emu", "avd", "name").ConfigureAwait(false);
        var lines = Lines(result.Output);
        return result.ExitCode == 0 && lines is [var name, "OK"]
            ? device with { AvdName = name }
            : device;
    }

    public async Task<bool> HasBootedAsync(string serial)
    {
        var result = await RunAsync("-s", serial, "shell", "getprop", "sys.boot_completed").ConfigureAwait(false);
        return result.ExitCode == 0 && result.Output.Trim() == "1";
    }

    // Replaces a virtual scene poster ("wall" or "table"). A null path removes the poster.
    public async Task UpdateSceneImageAsync(string serial, string poster, string? imagePath)
    {
        var result = await RunAsync("-s", serial, "emu", "virtualscene-image", poster, imagePath ?? "").ConfigureAwait(false);
        var output = result.RequireSuccess("Updating the virtual scene image");
        if (!Lines(output).Contains("OK", StringComparer.Ordinal))
            throw new InvalidOperationException($"The emulator rejected the {poster} image. {result.Diagnostics}");
    }

    public async Task StopAsync(EmulatorDevice device)
    {
        var serial = device.Serial;
        if (device.State == "device")
        {
            try
            {
                var sync = await RunAsync("-s", serial, "shell", "sync").ConfigureAwait(false);
                sync.RequireSuccess($"Flushing guest writes on {serial}");
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException)
            {
                log.Write("ADB", exception.Message, LogLevel.Warning);
            }
        }
        log.Write("ADB", $"Requesting shutdown of {serial}.");
        var result = await RunAsync("-s", serial, "emu", "kill").ConfigureAwait(false);
        var output = result.RequireSuccess($"ADB shutdown of {serial}");
        if (Lines(output).Any(line => line.StartsWith("KO", StringComparison.Ordinal)))
            throw new InvalidOperationException($"ADB rejected shutdown of {serial}. {result.Diagnostics}");
    }

    public Task<CommandResult> RunAsync(params string[] arguments)
    {
        if (!sdk.HasAdb)
            throw new InvalidOperationException("adb.exe is missing. Install Android SDK Platform-Tools.");
        return (runCommand ?? ProcessService.RunAsync)(sdk.Adb, arguments);
    }

    internal static List<EmulatorDevice> ParseDevices(string output) => Lines(output)
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Where(fields => fields.Length >= 2 && Regex.IsMatch(fields[0], @"\Aemulator-[0-9]+\z"))
        .Select(fields => new EmulatorDevice(fields[0], fields[1], null))
        .ToList();

    internal static string[] Lines(string output) =>
        output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
