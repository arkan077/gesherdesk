using System.Text.Json;

namespace GesherDesk;

/// <summary>Settings stored in %AppData%\GesherDesk\settings.json.</summary>
public sealed class Settings
{
    public string ServerUrl { get; set; } = "ws://localhost:8080";
    public string? HostId { get; set; }
    public string? HostToken { get; set; }
    public bool RunLocalRelay { get; set; }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GesherDesk", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* corrupt file: start fresh */ }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
