using System.Text.Json;
using LyricsSimulator.Core.Models;

namespace LyricsSimulator.App.Platform;

internal static class SettingsStore
{
    private static readonly Lock SaveLock = new();
    private static readonly string BaseDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LyricsSimulator");

    public static string SettingsPath => Path.Combine(BaseDir, "settings.json");
    public static string CacheDir => Path.Combine(BaseDir, "cache");
    public static string? LastSaveError { get; private set; }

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
        catch (Exception ex)
        {
            LastSaveError = ex.Message;
        }
        return new AppSettings();
    }

    public static bool Save(AppSettings settings)
    {
        lock (SaveLock)
        {
            string tmp = $"{SettingsPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(BaseDir);
                Directory.CreateDirectory(CacheDir);
                File.WriteAllText(tmp, JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings));
                File.Move(tmp, SettingsPath, overwrite: true);
                LastSaveError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastSaveError = ex.Message;
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }
    }
}
