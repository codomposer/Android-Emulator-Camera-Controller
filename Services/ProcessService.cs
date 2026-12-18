using System.Diagnostics;
using System.IO;

namespace AndroidImageCamera.Services;

internal sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public string RequireSuccess(string operation)
    {
        if (ExitCode != 0)
            throw new InvalidOperationException($"{operation} failed (exit {ExitCode}). {Diagnostics}");
        return Output;
    }

    public string Diagnostics => string.Join(Environment.NewLine,
        new[] { Error.Trim(), Output.Trim() }.Where(value => value.Length > 0));
}

internal static class ProcessService
{
    public static Process Start(string executable, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        if (Path.GetFileName(executable).Equals("emulator.exe", StringComparison.OrdinalIgnoreCase) &&
            !new[] { "ANDROID_AVD_HOME", "ANDROID_EMULATOR_HOME", "ANDROID_USER_HOME", "ANDROID_SDK_HOME" }
                .Any(variable => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable))))
        {
            var defaultAvds = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android", "avd");
            if (Directory.Exists(defaultAvds))
                info.Environment["ANDROID_AVD_HOME"] = defaultAvds;
        }

        try
        {
            return Process.Start(info) ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(executable)}.");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException($"Could not start {Path.GetFileName(executable)}. {exception.Message}", exception);
        }
    }

    public static async Task<CommandResult> RunAsync(string executable, params string[] arguments)
    {
        using var process = Start(executable, arguments);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return new(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            Terminate(process, entireTree: false);
            throw new TimeoutException($"{Path.GetFileName(executable)} {string.Join(' ', arguments)} did not respond.");
        }
    }

    public static void Terminate(Process process, bool entireTree)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireTree);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            // The process exited between checking and sending the signal.
        }
    }
}
