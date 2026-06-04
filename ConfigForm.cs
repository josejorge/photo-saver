using System.Drawing;
using System.Windows.Forms;

namespace PhotoSaver;

public sealed class ConfigForm : Form
{
    private readonly TextBox        _folderBox;
    private readonly NumericUpDown  _intervalSpin;
    private readonly NumericUpDown  _maxPhotosSpin;

    public ConfigForm()
    {
        Text            = "Photo Screensaver — Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox     = false;
        MinimizeBox     = false;
        StartPosition   = FormStartPosition.CenterScreen;

        const int lx = 20, cx = 205, rh = 38, bw = 80;

        int y = 24;

        var lbl1   = Label("Photos folder:", lx, y + 3);
        _folderBox = new TextBox { Location = Pt(cx, y), Width = 190, ReadOnly = true, BackColor = SystemColors.Window };
        var browse = Btn("Browse…", cx + 195, y, bw);
        browse.Click += OnBrowse;
        y += rh;

        var lbl2      = Label("Seconds per photo:", lx, y + 5);
        _intervalSpin = Spin(cx, y, min: 1, max: 60);
        y += rh;

        var lbl3         = Label("Max photos on screen:", lx, y + 5);
        _maxPhotosSpin   = Spin(cx, y, min: 1, max: 20);
        y += rh + 12;

        var ok     = Btn("OK",     cx + 115, y, 75);
        var cancel = Btn("Cancel", cx + 195, y, 75);
        // DialogResult only auto-closes modal dialogs; we use Application.Run so we need explicit Close()
        ok.Click     += (_, _) => { OnSave(); Close(); };
        cancel.Click += (_, _) => Close();
        AcceptButton = ok;
        CancelButton = cancel;

        ClientSize = new Size(cx + 195 + bw + 20, y + 38);

        Controls.AddRange(new Control[]
            { lbl1, _folderBox, browse, lbl2, _intervalSpin, lbl3, _maxPhotosSpin, ok, cancel });

        Load += (_, _) => LoadSettings();
    }

    private void LoadSettings()
    {
        _folderBox.Text    = AppSettings.PhotoFolder;
        _intervalSpin.Value  = Math.Clamp(AppSettings.LaunchIntervalSeconds, 1, 60);
        _maxPhotosSpin.Value = Math.Clamp(AppSettings.MaxPhotosOnScreen, 1, 20);
    }

    private void OnSave()
    {
        AppSettings.PhotoFolder           = _folderBox.Text;
        AppSettings.LaunchIntervalSeconds = (int)_intervalSpin.Value;
        AppSettings.MaxPhotosOnScreen     = (int)_maxPhotosSpin.Value;
    }

    private void OnBrowse(object? s, EventArgs e)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description       = "Select the folder containing your JPG photos",
            SelectedPath      = _folderBox.Text,
            UseDescriptionForTitle = true,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            _folderBox.Text = dlg.SelectedPath;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static Label Label(string text, int x, int y) =>
        new Label { Text = text, Location = Pt(x, y), AutoSize = true };

    private static Button Btn(string text, int x, int y, int w) =>
        new Button { Text = text, Location = Pt(x, y), Width = w };

    private static NumericUpDown Spin(int x, int y, int min, int max) =>
        new NumericUpDown { Location = Pt(x, y), Width = 80, Minimum = min, Maximum = max, DecimalPlaces = 0 };

    private static Point Pt(int x, int y) => new Point(x, y);
}
