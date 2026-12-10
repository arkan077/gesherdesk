using System.Text.Json;

namespace GesherDesk;

/// <summary>Settings stored in %AppData%\GesherDesk\settings.json.</summary>
public sealed class Settings
{
    public const string PublicServer = "wss://gesherdesk-relay.onrender.com";

    public string ServerUrl { get; set; } = PublicServer;
    public string? HostId { get; set; }
    public string? HostToken { get; set; }
    /// <summary>This computer's password, kept until the user asks for a new one.</summary>
    public string? HostPassword { get; set; }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GesherDesk", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                // Earlier versions could point at a local server: always use the public one now.
                if (s.ServerUrl.Contains("localhost") || s.ServerUrl.Contains("127.0.0.1")) s.ServerUrl = PublicServer;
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
