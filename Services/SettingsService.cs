using System.IO;
using System.Text.Json;
using AndroidImageCamera.Models;

namespace AndroidImageCamera.Services;

internal sealed class SettingsService(string directory)
{
    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AndroidEmulatorImageCameraController");

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private string FilePath => Path.Combine(directory, "settings.json");

    public AppSettings Load()
    {
        if (!File.Exists(FilePath))
            return new();

        return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new();
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
