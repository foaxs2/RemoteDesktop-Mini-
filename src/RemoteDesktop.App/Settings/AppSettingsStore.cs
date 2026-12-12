using System.IO;
using System.Text.Json;

namespace RemoteDesktop.App.Settings;

public sealed record AppSettings(string? LastScreenshotDirectory = null);

public static class AppSettingsStore
{
    private static readonly object SyncRoot = new();
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RemoteDesktopMini",
        "settings.json");

    public static string? LoadLastScreenshotDirectory()
    {
        lock (SyncRoot)
        {
            if (!File.Exists(SettingsPath))
            {
                return null;
            }

            AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
            return settings?.LastScreenshotDirectory;
        }
    }

    public static void SaveLastScreenshotDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string fullPath = Path.GetFullPath(directory);
        lock (SyncRoot)
        {
            string? parent = Path.GetDirectoryName(SettingsPath);
            if (string.IsNullOrEmpty(parent))
            {
                throw new IOException("Không xác định được thư mục lưu cài đặt.");
            }

            Directory.CreateDirectory(parent);
            string temporaryPath = $"{SettingsPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                string json = JsonSerializer.Serialize(new AppSettings(fullPath));
                File.WriteAllText(temporaryPath, json);
                File.Move(temporaryPath, SettingsPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
    }
}
