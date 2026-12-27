using System.Text.Json;
using Microsoft.Win32;

namespace QuickShot;

public enum HotkeyPreset
{
    AltA,
    CtrlAltA,
    F1,
    PrintScreen
}

public sealed class AppSettings
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRegistryName = "QuickShot";

    public string LastSaveDirectory { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    public bool AutoStartInitialized { get; set; } = false;
    public string Hotkey { get; set; } = nameof(HotkeyPreset.AltA);
    public bool YieldToOtherApps { get; set; } = true;
    public bool EnableWindowSnap { get; set; } = true;
    public int AnnotationColorArgb { get; set; } = Color.FromArgb(255, 59, 48).ToArgb();
    public int StrokeSizeIndex { get; set; } = 1; // 0 = Small, 1 = Medium, 2 = Large
    public int MosaicStyleIndex { get; set; } = 0; // 0 = Pixelate, 1 = Gaussian Blur

    private static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickShot");

    private static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    public HotkeyPreset GetHotkeyPreset()
    {
        return Enum.TryParse<HotkeyPreset>(Hotkey, ignoreCase: true, out var preset)
            ? preset
            : HotkeyPreset.AltA;
    }

    public void SetHotkeyPreset(HotkeyPreset preset)
    {
        Hotkey = preset.ToString();
    }

    public Color GetAnnotationColor() => Color.FromArgb(AnnotationColorArgb);

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded is not null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.LastSaveDirectory) || !Directory.Exists(loaded.LastSaveDirectory))
                    {
                        loaded.LastSaveDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    }
                    loaded.StrokeSizeIndex = Math.Clamp(loaded.StrokeSizeIndex, 0, 2);
                    loaded.MosaicStyleIndex = Math.Clamp(loaded.MosaicStyleIndex, 0, 1);
                    if (!Enum.TryParse<HotkeyPreset>(loaded.Hotkey, true, out _))
                    {
                        loaded.Hotkey = nameof(HotkeyPreset.AltA);
                    }
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if settings.json is corrupted or inaccessible.
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // Ignore write errors so runtime UX is uninterrupted.
        }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
            return key?.GetValue(AppRegistryName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    public static void SyncAutoStartPathIfEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
            if (key?.GetValue(AppRegistryName) is not string current || string.IsNullOrWhiteSpace(current))
            {
                return;
            }

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            string expected = $"\"{exePath}\"";
            if (!string.Equals(current.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(AppRegistryName, expected);
            }
        }
        catch
        {
            // Ignore registry sync errors at startup.
        }
    }

    public static bool SetAutoStart(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
            if (key is null) return false;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                key.SetValue(AppRegistryName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(AppRegistryName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
