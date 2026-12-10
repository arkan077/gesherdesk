using System.Text.Json;

namespace GesherDesk;

/// <summary>Settings stored in %AppData%\GesherDesk\settings.json.</summary>
public sealed class Settings
{
    public const string PublicServer = "wss://gesherdesk-relay.onrender.com";

    public string ServerUrl { get; set; } = PublicServer;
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
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                // Versions before 0.1.5 defaulted to a local server: move them to the public one.
                if (s.ServerUrl == "ws://localhost:8080" && !s.RunLocalRelay) s.ServerUrl = PublicServer;
                return s;
            }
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
