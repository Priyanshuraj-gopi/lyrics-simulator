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
                var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings) ?? new AppSettings();
                loaded.FontSizePx = float.IsFinite(loaded.FontSizePx) ? Math.Clamp(loaded.FontSizePx, 12f, 64f) : 28f;
                loaded.BackdropOpacity = float.IsFinite(loaded.BackdropOpacity) ? Math.Clamp(loaded.BackdropOpacity, 0f, 0.95f) : 0.28f;
                loaded.MaxFps = loaded.MaxFps <= 30 ? 30 : 60;
                loaded.BezelThickness = float.IsFinite(loaded.BezelThickness) ? Math.Clamp(loaded.BezelThickness, 4f, 48f) : 18f;
                loaded.BezelGlow = float.IsFinite(loaded.BezelGlow) ? Math.Clamp(loaded.BezelGlow, 0f, 1f) : 0.7f;
                return loaded;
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
