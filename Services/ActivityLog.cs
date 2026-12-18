namespace AndroidImageCamera.Services;

internal enum LogLevel { Information, Warning, Error }

internal sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Operation, string Message)
{
    public string Text => $"{Timestamp:HH:mm:ss}  {Level,-11}  {Operation}  {Message}";
}

internal sealed class ActivityLog
{
    private static readonly string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public event Action<LogEntry>? Written;

    public void Write(string operation, string message, LogLevel level = LogLevel.Information)
    {
        if (UserProfile.Length > 0)
            message = message.Replace(UserProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                .Replace(UserProfile.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        Written?.Invoke(new(DateTimeOffset.Now, level, operation, message));
    }
}
