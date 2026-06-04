using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PhotoSaver;

public sealed class ScreenSaverForm : Form
{
    #region Win32 P/Invoke (preview mode)
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
    [DllImport("user32.dll")] static extern int    SetWindowLong(IntPtr hwnd, int index, IntPtr newLong);
    [DllImport("user32.dll")] static extern int    GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool   GetClientRect(IntPtr hwnd, out W32Rect rect);
    [StructLayout(LayoutKind.Sequential)]
    private struct W32Rect { public int Left, Top, Right, Bottom; }
    private const int GWL_STYLE = -16;
    private const int WS_CHILD  = 0x40000000;
    #endregion

    // Polaroid card layout (logical pixels before card scale is applied)
    private const float BorderSide   = 14f;
    private const float BorderTop    = 14f;
    private const float BorderBottom = 52f;
    private const float MaxPhotoFrac = 0.38f;  // photo long-side as fraction of shorter screen dim
    private const float ShadowOff    = 9f;
    private const int   ShadowAlpha  = 90;
    private const int   TickMs       = 16;      // ~60 fps render tick

    private readonly Random _rng = new();
    private readonly List<PhotoCard> _cards  = new();
    private readonly List<Bitmap>   _photos = new();
    private readonly System.Windows.Forms.Timer _renderTimer;
    private readonly System.Windows.Forms.Timer _launchTimer;

    private readonly bool   _preview;
    private readonly IntPtr _previewHwnd;

    private Point    _lastMouse;
    private bool     _mouseTracked;
    private int      _nextIdx;
    private DateTime _startTime;
    private bool     _loadingComplete;   // set when LoadPhotosAsync finishes adding files
    private string?  _errorMessage;

    // Ignore input for the first second so the launch double-click doesn't close us immediately
    private bool ReadyToExit => !_preview && (DateTime.Now - _startTime).TotalSeconds > 1.0;

    private enum Stage { Loading, Running, Clearing }
    private Stage    _stage = Stage.Loading;
    private DateTime _clearStart;
    private const double ClearSecs = 1.5;

    // ── Constructors ──────────────────────────────────────────────────────────

    public ScreenSaverForm() : this(IntPtr.Zero) { }

    public ScreenSaverForm(IntPtr previewHwnd)
    {
        _preview     = previewHwnd != IntPtr.Zero;
        _previewHwnd = previewHwnd;

        DoubleBuffered = true;
        BackColor      = Color.FromArgb(18, 18, 18);

        if (!_preview)
        {
            FormBorderStyle = FormBorderStyle.None;
            WindowState     = FormWindowState.Maximized;
            TopMost         = true;
        }

        _renderTimer = new System.Windows.Forms.Timer { Interval = TickMs };
        _renderTimer.Tick += OnTick;

        _launchTimer = new System.Windows.Forms.Timer();
        _launchTimer.Tick += (_, _) => LaunchNext();
    }

    // ── Form overrides ────────────────────────────────────────────────────────

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        if (_preview && _previewHwnd != IntPtr.Zero)
        {
            GetClientRect(_previewHwnd, out var r);
            SetParent(Handle, _previewHwnd);
            SetWindowLong(Handle, GWL_STYLE, (IntPtr)(GetWindowLong(Handle, GWL_STYLE) | WS_CHILD));
            Bounds = new Rectangle(0, 0, r.Right - r.Left, r.Bottom - r.Top);
        }

        if (!_preview) Cursor.Hide();
        _startTime = DateTime.Now;
        _launchTimer.Interval = Math.Max(500, AppSettings.LaunchIntervalSeconds * 1000);
        _renderTimer.Start();   // start immediately so the UI always refreshes
        _ = LoadPhotosAsync();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode     = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;

        if (_stage == Stage.Loading)
        {
            DrawMessage(g, "Loading photos…");
            return;
        }

        if (_errorMessage != null)
        {
            DrawMessage(g, $"Error: {_errorMessage}");
            return;
        }

        if (_photos.Count == 0)
        {
            DrawMessage(g, "No JPG photos found in the configured folder.\n\nRun   PhotoSaver.scr /c   to choose a folder.");
            return;
        }

        foreach (var card in _cards.OrderBy(c => c.ZOrder))
            DrawCard(g, card);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!ReadyToExit) return;
        if (!_mouseTracked) { _lastMouse = e.Location; _mouseTracked = true; return; }
        if (Math.Abs(e.X - _lastMouse.X) > 3 || Math.Abs(e.Y - _lastMouse.Y) > 3) Close();
    }

    protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (ReadyToExit) Close(); }
    protected override void OnKeyDown(KeyEventArgs e)      { base.OnKeyDown(e);      if (ReadyToExit) Close(); }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _renderTimer.Stop();
        _launchTimer.Stop();
        if (!_preview) Cursor.Show();
        foreach (var b in _photos) b.Dispose();
        _photos.Clear();
        base.OnFormClosed(e);
    }

    // ── Photo loading (background thread) ─────────────────────────────────────

    private async Task LoadPhotosAsync()
    {
        try
        {
            var folder = AppSettings.PhotoFolder;
            string[] files = Array.Empty<string>();

            if (Directory.Exists(folder))
            {
                files = Directory.GetFiles(folder, "*.jpg",  SearchOption.TopDirectoryOnly)
                    .Concat(Directory.GetFiles(folder, "*.jpeg", SearchOption.TopDirectoryOnly))
                    .OrderBy(_ => _rng.Next())
                    .ToArray();
            }

            // Compute display cap — photos resize to at most this many pixels on their long side
            int maxPx = (int)(Math.Min(ClientSize.Width, ClientSize.Height) * MaxPhotoFrac);
            maxPx = Math.Max(maxPx, 80);

            // Load each photo on a background thread and feed it to the animation immediately.
            // This means the animation starts after the very first photo loads rather than waiting
            // for the entire folder to finish.
            foreach (var path in files)
            {
                if (IsDisposed) return;

                var bmp = await Task.Run(() => DecodeBitmap(path, maxPx));
                if (bmp == null) continue;

                _photos.Add(bmp);   // UI thread — no lock needed

                if (_stage == Stage.Loading)
                {
                    _stage = Stage.Running;
                    LaunchNext();
                    _launchTimer.Start();
                }
            }

            _loadingComplete = true;

            // Folder was empty or every file failed to decode
            if (_stage == Stage.Loading)
                _stage = Stage.Running;
        }
        catch (Exception ex)
        {
            _loadingComplete = true;
            _stage           = Stage.Running;
            _errorMessage    = ex.Message;
        }
    }

    private static Bitmap? DecodeBitmap(string path, int maxPx)
    {
        try
        {
            using var src = new Bitmap(path);
            float s = Math.Min((float)maxPx / src.Width, (float)maxPx / src.Height);
            int w = Math.Max(1, (int)(src.Width  * s));
            int h = Math.Max(1, (int)(src.Height * s));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, w, h);
            return bmp;
        }
        catch { return null; }
    }

    // ── Animation logic ───────────────────────────────────────────────────────

    private void LaunchNext()
    {
        if (_stage != Stage.Running || _photos.Count == 0) return;

        if (_cards.Count >= AppSettings.MaxPhotosOnScreen)
        {
            BeginClear();
            return;
        }

        if (_nextIdx >= _photos.Count)
        {
            // Don't clear while the loader is still adding photos — just wait
            if (_loadingComplete) BeginClear();
            return;
        }

        _cards.Add(MakeCard(_photos[_nextIdx], _nextIdx));
        _nextIdx++;
    }

    private PhotoCard MakeCard(Bitmap photo, int z)
    {
        float cardW    = photo.Width  + BorderSide * 2;
        float cardH    = photo.Height + BorderTop + BorderBottom;
        float halfDiag = MathF.Sqrt(cardW * cardW + cardH * cardH) / 2f;
        float margin   = halfDiag + 30f;

        float cx = ClientSize.Width;
        float cy = ClientSize.Height;

        float targetX   = margin + _rng.NextSingle() * Math.Max(1f, cx - margin * 2f);
        float targetY   = margin + _rng.NextSingle() * Math.Max(1f, cy - margin * 2f);
        // Landing angle: gentle tilt only — never sideways or upside-down
        float targetRot = (_rng.NextSingle() - 0.5f) * 20f;   // –10 ° … +10 °

        float startX, startY;
        float extra = halfDiag + 60f;
        switch (_rng.Next(4))
        {
            case 0:  startX = _rng.NextSingle() * cx; startY = -extra; break;          // top
            case 1:  startX = cx + extra; startY = _rng.NextSingle() * cy; break;      // right
            case 2:  startX = _rng.NextSingle() * cx; startY = cy + extra; break;      // bottom
            default: startX = -extra; startY = _rng.NextSingle() * cy; break;          // left
        }
        // Gentle initial tilt — photo drifts in rather than wildly tumbling
        float startRot = (_rng.NextSingle() - 0.5f) * 30f;    // –15 ° … +15 °

        return new PhotoCard
        {
            Photo          = photo,
            X              = startX,    Y              = startY,
            Rotation       = startRot,  Scale          = 0.65f,
            StartX         = startX,    StartY         = startY,
            StartRotation  = startRot,
            TargetX        = targetX,   TargetY        = targetY,
            TargetRotation = targetRot,
            LaunchTime     = DateTime.Now,
            FlightDuration = 2.2 + _rng.NextDouble() * 1.6,   // 2.2 – 3.8 s
            ZOrder         = z,
        };
    }

    private void BeginClear()
    {
        if (_stage == Stage.Clearing) return;
        _stage      = Stage.Clearing;
        _clearStart = DateTime.Now;
        _launchTimer.Stop();
    }

    private void Reset()
    {
        _cards.Clear();
        _nextIdx = 0;
        var shuffled = _photos.OrderBy(_ => _rng.Next()).ToList();
        _photos.Clear();
        _photos.AddRange(shuffled);
        _stage = Stage.Running;
        _launchTimer.Interval = Math.Max(500, AppSettings.LaunchIntervalSeconds * 1000);
        _launchTimer.Start();
        LaunchNext();
    }

    // ── Tick (UI thread, ~60 fps) ─────────────────────────────────────────────

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;

        if (_stage == Stage.Clearing)
        {
            float p = (float)((now - _clearStart).TotalSeconds / ClearSecs);
            float a = Math.Max(0f, 1f - p);
            foreach (var c in _cards) c.Alpha = a;
            if (p >= 1f) Reset();
            Invalidate();
            return;
        }

        foreach (var card in _cards.Where(c => c.State == CardState.Flying))
        {
            float t    = Math.Clamp((float)((now - card.LaunchTime).TotalSeconds / card.FlightDuration), 0f, 1f);
            float posT = EaseOutCubic(t);   // smooth deceleration into landing
            float rotT = EaseOutSine(t);    // silky rotation settle, no overshoot

            card.X        = Lerp(card.StartX,       card.TargetX,        posT);
            card.Y        = Lerp(card.StartY,        card.TargetY,        posT);
            card.Rotation = Lerp(card.StartRotation, card.TargetRotation, rotT);
            card.Scale    = Lerp(0.65f, 1f,                               posT);

            if (t >= 1f) card.State = CardState.Resting;
        }

        Invalidate();
    }

    // ── Rendering ─────────────────────────────────────────────────────────────

    private void DrawCard(Graphics g, PhotoCard card)
    {
        if (card.Alpha <= 0.01f) return;

        int pw = card.Photo.Width;
        int ph = card.Photo.Height;

        float cardW = pw + BorderSide * 2;
        float cardH = ph + BorderTop + BorderBottom;

        var saved = g.Save();
        g.TranslateTransform(card.X, card.Y);
        g.RotateTransform(card.Rotation);
        g.ScaleTransform(card.Scale, card.Scale);

        // Drop shadow
        using (var sb = new SolidBrush(Color.FromArgb((int)(ShadowAlpha * card.Alpha), 0, 0, 0)))
            g.FillRectangle(sb, -cardW / 2f + ShadowOff, -cardH / 2f + ShadowOff, cardW, cardH);

        // Polaroid body — slightly warm white
        using (var pb = new SolidBrush(Color.FromArgb((int)(255 * card.Alpha), 252, 250, 244)))
            g.FillRectangle(pb, -cardW / 2f, -cardH / 2f, cardW, cardH);

        // Photo centered within polaroid; the bottom border is larger (classic polaroid)
        float photoX = -pw / 2f;
        float photoY = -ph / 2f - (BorderBottom - BorderTop) / 2f;

        if (card.Alpha < 0.99f)
        {
            var cm = new ColorMatrix { Matrix33 = card.Alpha };
            using var ia = new ImageAttributes();
            ia.SetColorMatrix(cm);
            g.DrawImage(card.Photo,
                new Rectangle((int)photoX, (int)photoY, pw, ph),
                0, 0, pw, ph, GraphicsUnit.Pixel, ia);
        }
        else
        {
            g.DrawImage(card.Photo, photoX, photoY, pw, ph);
        }

        g.Restore(saved);
    }

    private void DrawMessage(Graphics g, string text)
    {
        using var font  = new Font("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Point);
        using var brush = new SolidBrush(Color.FromArgb(160, 255, 255, 255));
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, (RectangleF)ClientRectangle, sf);
    }

    // ── Easing helpers ────────────────────────────────────────────────────────

    // Gradual deceleration — photo slows naturally as it lands
    private static float EaseOutCubic(float t) => 1f - MathF.Pow(1f - t, 3f);

    // Smooth sine curve — rotation settles with zero overshoot
    private static float EaseOutSine(float t) => MathF.Sin(t * MathF.PI / 2f);

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
