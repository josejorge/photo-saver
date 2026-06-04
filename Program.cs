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
            Application.Run(new ScreenSaverForm());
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
}
