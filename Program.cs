using System.Windows.Forms;

namespace PhotoSaver;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string arg = args.Length > 0 ? args[0].ToLower().Trim() : "/c";

        if (arg == "/s" || arg == "-s")
        {
            RunScreensaver();
        }
        else if ((arg == "/p" || arg == "-p") && args.Length > 1 && long.TryParse(args[1], out long hwnd))
        {
            Application.Run(new ScreenSaverForm(new IntPtr(hwnd)));
        }
        else
        {
            Application.Run(new ConfigForm());
        }
    }

    static void RunScreensaver()
    {
        // Determine which screens to cover
        Screen[] targets = AppSettings.MonitorDisplay == MonitorMode.Primary
            ? new[] { Screen.PrimaryScreen! }
            : Screen.AllScreens;

        if (targets.Length == 1)
        {
            Application.Run(new ScreenSaverForm(targets[0]));
            return;
        }

        // Multi-monitor: one form per screen, any input closes them all
        var forms = targets.Select(s => new ScreenSaverForm(s)).ToList();

        Action closeAll = () => forms.ForEach(f => { if (!f.IsDisposed) f.Close(); });

        foreach (var form in forms)
            form.ExitRequested += closeAll;

        // Safety: primary form closing (for any reason) also closes secondary forms
        forms[0].FormClosed += (_, _) => closeAll();

        // Show secondary forms first, then run the message loop on the primary
        forms.Skip(1).ToList().ForEach(f => f.Show());
        Application.Run(forms[0]);
    }
}
