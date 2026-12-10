using System.Diagnostics;

namespace GesherDesk;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Started inside a Remote Desktop session: restart once with administrator rights, so that
        // when the RDP window is closed GesherDesk can hand the session to the computer's own
        // screen by itself (see MainForm). If the person declines, we carry on without it.
        if (SystemInformation.TerminalServerSession && !AppInfo.IsElevated && !args.Contains("--no-elevate"))
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--no-elevate") { UseShellExecute = true, Verb = "runas" });
                return;
            }
            catch (System.ComponentModel.Win32Exception) { /* declined: run normally */ }
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
