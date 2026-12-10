using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;

namespace GesherDesk;

static class AppInfo
{
    /// <summary>Version set at build time (0.1.&lt;build number&gt;).</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "dev");

    /// <summary>Brand shown in window titles and the header.</summary>
    public const string Brand = "עזרה ושליטה של ביג מחשבים";

    public static Image? Logo
    {
        get
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("GesherDesk.logo.png");
            if (s == null) return null;
            using var img = Image.FromStream(s);
            return new Bitmap(img);
        }
    }

    static Icon? _icon;

    public static Icon? Icon
    {
        get
        {
            if (_icon != null) return _icon;
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("GesherDesk.app.ico");
            return _icon = s == null ? null : new Icon(s);
        }
    }

    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static int SessionId => Process.GetCurrentProcess().SessionId;

    static string TsconPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tscon.exe");

    /// <summary>
    /// Moves this Windows session from Remote Desktop back to the computer's own screen, so it
    /// keeps running (unlocked) and can be captured. Needs administrator rights: when we already
    /// have them it runs silently, otherwise Windows asks.
    /// </summary>
    public static void MoveSessionToConsole()
    {
        var psi = new ProcessStartInfo(TsconPath, $"{SessionId} /dest:console");
        if (IsElevated)
        {
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
        }
        else
        {
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            psi.WindowStyle = ProcessWindowStyle.Hidden;
        }
        try { Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { /* declined the prompt */ }
    }
}
