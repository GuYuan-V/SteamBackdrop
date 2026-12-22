using System.IO;
using System.Text.Json;

namespace SteamMhConfigTool;

// Editor-wide UI preferences that should survive restarts (not part of any draft).
public sealed class AppPreferences
{
    public bool autoSync { get; set; }
    public bool effectsAutoSave { get; set; }
    public bool useLiveCapture { get; set; }
    public bool followWindowSwitch { get; set; } = true;
    public string lastPage { get; set; } = "appearance";
    public bool colorExpanded { get; set; } = true;
    public bool blurExpanded { get; set; } = true;
    public bool optionsExpanded { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string PathFor(string workspace) => Path.Combine(workspace, "preferences.json");

    public static AppPreferences Load(string workspace)
    {
        string path = PathFor(workspace);
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(path)) ?? new AppPreferences();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Prefs", $"Failed to read {path}, using defaults", ex);
        }
        return new AppPreferences();
    }

    public void Save(string workspace)
    {
        try
        {
            Directory.CreateDirectory(workspace);
            EffectFiles.AtomicWrite(PathFor(workspace), JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Prefs", "Failed to save preferences", ex);
        }
    }
}
