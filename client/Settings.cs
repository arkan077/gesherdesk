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

    /// <summary>
    /// Unattended access: set on this computer by its owner. Lets someone who knows the
    /// permanent password connect without the accept prompt. The session bar is still shown.
    /// </summary>
    public bool UnattendedEnabled { get; set; }
    public string? UnattendedSalt { get; set; }
    public string? UnattendedHash { get; set; }

    public void SetUnattendedPassword(string password)
    {
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        UnattendedSalt = Convert.ToBase64String(salt);
        UnattendedHash = Convert.ToBase64String(HashPassword(password, salt));
    }

    public bool CheckUnattendedPassword(string password)
    {
        if (!UnattendedEnabled || UnattendedSalt == null || UnattendedHash == null || password.Length == 0) return false;
        try
        {
            var expected = Convert.FromBase64String(UnattendedHash);
            var actual = HashPassword(password, Convert.FromBase64String(UnattendedSalt));
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException) { return false; }
    }

    static byte[] HashPassword(string password, byte[] salt) =>
        System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            password, salt, 200_000, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);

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
