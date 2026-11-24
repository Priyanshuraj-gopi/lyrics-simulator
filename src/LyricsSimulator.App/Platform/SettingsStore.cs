using System.Text.Json;
using LyricsSimulator.Core.Models;

namespace LyricsSimulator.App.Platform;

internal static class SettingsStore
{
    private static readonly string BaseDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LyricsSimulator");

    public static string SettingsPath => Path.Combine(BaseDir, "settings.json");
    public static string CacheDir => Path.Combine(BaseDir, "cache");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings) ?? new AppSettings();
            }
        }
        catch { }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(BaseDir);
            Directory.CreateDirectory(CacheDir);
            string tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings));
            File.Move(tmp, SettingsPath, overwrite: true);
        }
        catch { }
    }
}
