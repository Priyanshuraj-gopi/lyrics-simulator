#if WINDOWS
using Microsoft.Win32;
#endif

namespace LyricsSimulator.App.Platform;

internal static class StartupRegistry
{
#if WINDOWS
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "LyricsSimulator";

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return;
            if (enabled)
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe) &&
                    !Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue(AppValueName, $"\"{exe}\"");
                }
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission errors
        }
    }
#else
    public static void SetEnabled(bool enabled)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            string agentsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "Library", "LaunchAgents");
            string plistPath = Path.Combine(agentsDir, "com.lyricssimulator.app.plist");
            if (!enabled)
            {
                if (File.Exists(plistPath)) File.Delete(plistPath);
                return;
            }
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;
            Directory.CreateDirectory(agentsDir);
            File.WriteAllText(plistPath, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0">
                <dict>
                    <key>Label</key><string>com.lyricssimulator.app</string>
                    <key>ProgramArguments</key><array><string>{System.Security.SecurityElement.Escape(exe)}</string></array>
                    <key>RunAtLoad</key><true/>
                </dict>
                </plist>
                """);
        }
        catch { }
    }
#endif
}
