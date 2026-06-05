using SkiaSharp;
using SkiaSharp.Views.Desktop;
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

    // Polaroid card layout constants (used when border style = Polaroid)
    private const float PolaroidBorderSide   = 14f;
    private const float PolaroidBorderTop    = 14f;
    private const float PolaroidBorderBottom = 52f;
    private const float MaxPhotoFrac = 0.38f;
    private const float ShadowOff    = 9f;
    private const byte  ShadowAlpha  = 90;
    private const int   TickMs       = 16;   // ~60 fps timer

    private static readonly SKColor BgColor = new(18, 18, 18);

    private readonly Random _rng = new();
    private readonly List<PhotoCard> _cards  = new();
    private readonly List<SKBitmap>  _photos = new();
    private readonly System.Windows.Forms.Timer _renderTimer;
    private readonly System.Windows.Forms.Timer _launchTimer;

    // SkiaSharp GPU surface — replaces the GDI+ OnPaint path
    private readonly SKGLControl _gl;

    private readonly bool   _preview;
    private readonly IntPtr _previewHwnd;
    private Screen _targetScreen = Screen.PrimaryScreen!;  // which monitor to cover

    // Fired when the user triggers exit; Program.cs uses this to close all screens
    public event Action? ExitRequested;

    private Point    _lastMouse;
    private bool     _mouseTracked;
    private int      _nextIdx;
    private DateTime _startTime;
    private bool     _loadingComplete;
    private string?  _errorMessage;

    // Cached at load time — settings don't change while the screensaver is running
    private bool            _rollingMode;
    private CardBorderStyle _borderStyle;

    private enum Stage { Loading, Running, Clearing }
    private Stage    _stage = Stage.Loading;
    private DateTime _clearStart;
    private const double ClearSecs = 1.5;

    // Ignore input for the first second so the launch double-click doesn't close us
    private bool ReadyToExit => !_preview && (DateTime.Now - _startTime).TotalSeconds > 1.0;

    // ── Constructors ──────────────────────────────────────────────────────────

    // Fullscreen on a specific screen (called by Program.RunScreensaver)
    public ScreenSaverForm(Screen screen) : this(IntPtr.Zero)
    {
        _targetScreen = screen;
    }

    // Preview mode (called by Program when /p is passed) or default primary-screen fullscreen
    public ScreenSaverForm(IntPtr previewHwnd = default)
    {
        _preview     = previewHwnd != IntPtr.Zero;
        _previewHwnd = previewHwnd;

        BackColor  = Color.FromArgb(18, 18, 18);
        KeyPreview = true;   // form receives keys even when _gl has focus

        if (!_preview)
        {
            FormBorderStyle = FormBorderStyle.None;
            TopMost         = true;
            // Bounds are set explicitly in OnLoad using _targetScreen
        }

        // GPU-accelerated SkiaSharp surface (OpenGL back-end)
        _gl = new SKGLControl { Dock = DockStyle.Fill, BackColor = Color.Black };
        _gl.PaintSurface += OnPaintSurface;
        _gl.MouseMove    += (_, e) => HandleMouseMove(e.Location);
        _gl.MouseClick   += (_, _) => { if (ReadyToExit) RequestExit(); };
        _gl.KeyDown      += (_, _) => { if (ReadyToExit) RequestExit(); };
        Controls.Add(_gl);

        _renderTimer = new System.Windows.Forms.Timer { Interval = TickMs };
        _renderTimer.Tick += OnTick;

        _launchTimer = new System.Windows.Forms.Timer();
        _launchTimer.Tick += (_, _) => LaunchNext();
    }

    // Post the exit to the next message-loop iteration so we are never closing
    // forms from inside a mouse/key event handler — that causes WinForms
    // re-entrancy bugs where the first form in the close chain never finishes.
    private void RequestExit()
    {
        BeginInvoke(new MethodInvoker(() =>
        {
            if (ExitRequested != null)
                ExitRequested.Invoke();
            else
                Close();
        }));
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
        else if (!_preview)
        {
            // Cover the exact bounds of the assigned screen (supports multi-monitor)
            Bounds = _targetScreen.Bounds;
        }

        if (!_preview) Cursor.Hide();
        _startTime    = DateTime.Now;
        _rollingMode  = AppSettings.RollingMode;
        _borderStyle  = AppSettings.CardBorder;
        _launchTimer.Interval = Math.Max(500, AppSettings.LaunchIntervalSeconds * 1000);
        _renderTimer.Start();
        _ = LoadPhotosAsync();
    }

    // Fallback input handlers on the form itself
    protected override void OnMouseMove(MouseEventArgs e)  { base.OnMouseMove(e);  HandleMouseMove(e.Location); }
    protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (ReadyToExit) RequestExit(); }
    protected override void OnKeyDown(KeyEventArgs e)      { base.OnKeyDown(e);    if (ReadyToExit) RequestExit(); }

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

            int maxPx = (int)(Math.Min(ClientSize.Width, ClientSize.Height) * MaxPhotoFrac);
            maxPx = Math.Max(maxPx, 80);

            // Load photos one at a time so animation starts on first decode
            foreach (var path in files)
            {
                if (IsDisposed) return;

                var bmp = await Task.Run(() => DecodeBitmap(path, maxPx));
                if (bmp == null) continue;

                _photos.Add(bmp);

                if (_stage == Stage.Loading)
                {
                    _stage = Stage.Running;
                    LaunchNext();
                    _launchTimer.Start();
                }
            }

            _loadingComplete = true;
            if (_stage == Stage.Loading) _stage = Stage.Running;
        }
        catch (Exception ex)
        {
            _loadingComplete = true;
            _stage           = Stage.Running;
            _errorMessage    = ex.Message;
        }
    }

    private static SKBitmap? DecodeBitmap(string path, int maxPx)
    {
        try
        {
            // Load into memory once so codec (EXIF) and pixel decode share the same buffer
            using var data = SKData.Create(path);
            if (data == null) return null;

            // Read EXIF orientation — SKBitmap.Decode does NOT apply this automatically
            using var codec = SKCodec.Create(data);
            var origin = codec?.EncodedOrigin ?? SKEncodedOrigin.TopLeft;

            using var decoded = SKBitmap.Decode(data);
            if (decoded == null) return null;

            // Correct orientation before resizing
            SKBitmap? corrected = origin != SKEncodedOrigin.TopLeft
                ? ApplyExifOrientation(decoded, origin)
                : null;
            var src = corrected ?? decoded;

            try
            {
                float s = Math.Min((float)maxPx / src.Width, (float)maxPx / src.Height);
                int w = Math.Max(1, (int)(src.Width  * s));
                int h = Math.Max(1, (int)(src.Height * s));
                return src.Resize(new SKImageInfo(w, h), SKFilterQuality.High);
            }
            finally
            {
                corrected?.Dispose();   // decoded is covered by its own using
            }
        }
        catch { return null; }
    }

    // Rotate/flip a bitmap to match its embedded EXIF orientation tag.
    // Each case maps source pixel (bx, by) → output pixel via a 2-D affine matrix.
    private static SKBitmap ApplyExifOrientation(SKBitmap src, SKEncodedOrigin origin)
    {
        // 90° and 270° cases swap width ↔ height
        bool swapDims = origin is SKEncodedOrigin.RightTop  or SKEncodedOrigin.LeftBottom
                                or SKEncodedOrigin.LeftTop  or SKEncodedOrigin.RightBottom;
        int outW = swapDims ? src.Height : src.Width;
        int outH = swapDims ? src.Width  : src.Height;

        var dst = new SKBitmap(outW, outH, src.ColorType, src.AlphaType);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Empty);

        // (bx,by) → output position expressed as a 3×3 affine matrix.
        // Verified algebraically for each EXIF orientation value.
        var mx = origin switch
        {
            SKEncodedOrigin.TopRight =>     // flip horizontal
                new SKMatrix { ScaleX=-1, SkewX=0,  TransX=src.Width-1,   SkewY=0,  ScaleY=1,  TransY=0,            Persp2=1 },
            SKEncodedOrigin.BottomRight =>  // rotate 180°
                new SKMatrix { ScaleX=-1, SkewX=0,  TransX=src.Width-1,   SkewY=0,  ScaleY=-1, TransY=src.Height-1, Persp2=1 },
            SKEncodedOrigin.BottomLeft =>   // flip vertical
                new SKMatrix { ScaleX=1,  SkewX=0,  TransX=0,             SkewY=0,  ScaleY=-1, TransY=src.Height-1, Persp2=1 },
            SKEncodedOrigin.LeftTop =>      // transpose (diagonal flip)
                new SKMatrix { ScaleX=0,  SkewX=1,  TransX=0,             SkewY=1,  ScaleY=0,  TransY=0,            Persp2=1 },
            SKEncodedOrigin.RightTop =>     // rotate 90° CW
                new SKMatrix { ScaleX=0,  SkewX=-1, TransX=src.Height-1,  SkewY=1,  ScaleY=0,  TransY=0,            Persp2=1 },
            SKEncodedOrigin.RightBottom =>  // anti-transpose
                new SKMatrix { ScaleX=0,  SkewX=-1, TransX=src.Height-1,  SkewY=-1, ScaleY=0,  TransY=src.Width-1,  Persp2=1 },
            SKEncodedOrigin.LeftBottom =>   // rotate 90° CCW
                new SKMatrix { ScaleX=0,  SkewX=1,  TransX=0,             SkewY=-1, ScaleY=0,  TransY=src.Width-1,  Persp2=1 },
            _ => SKMatrix.Identity,
        };

        canvas.SetMatrix(mx);
        canvas.DrawBitmap(src, 0, 0);
        return dst;
    }

    // ── Animation logic ───────────────────────────────────────────────────────

    private void LaunchNext()
    {
        if (_stage != Stage.Running || _photos.Count == 0) return;

        // Rolling mode: cycle back when photo list is exhausted
        if (_rollingMode && _nextIdx >= _photos.Count)
        {
            _nextIdx = 0;
            var shuffled = _photos.OrderBy(_ => _rng.Next()).ToList();
            _photos.Clear();
            _photos.AddRange(shuffled);
        }

        if (_nextIdx >= _photos.Count)
        {
            if (_loadingComplete) BeginClear();
            return;
        }

        int active = _cards.Count(c => c.State != CardState.FadingOut);
        if (active >= AppSettings.MaxPhotosOnScreen)
        {
            if (_rollingMode)
            {
                // Evict the oldest resting card; if all are still flying, wait for next tick
                var oldest = _cards
                    .Where(c => c.State == CardState.Resting)
                    .OrderBy(c => c.ZOrder)
                    .FirstOrDefault();
                if (oldest == null) return;
                oldest.State         = CardState.FadingOut;
                oldest.FadeStartTime = DateTime.Now;
            }
            else
            {
                BeginClear();
                return;
            }
        }

        int nextZ = _cards.Count > 0 ? _cards.Max(c => c.ZOrder) + 1 : 0;
        _cards.Add(MakeCard(_photos[_nextIdx], nextZ));
        _nextIdx++;
    }

    private (float side, float top, float bottom) GetBorderDims() => _borderStyle switch
    {
        CardBorderStyle.Thin => (4f, 4f, 4f),
        CardBorderStyle.None => (0f, 0f, 0f),
        _                    => (PolaroidBorderSide, PolaroidBorderTop, PolaroidBorderBottom),
    };

    private PhotoCard MakeCard(SKBitmap photo, int z)
    {
        var (bSide, bTop, bBottom) = GetBorderDims();
        float cardW    = photo.Width  + bSide * 2;
        float cardH    = photo.Height + bTop + bBottom;
        float halfDiag = MathF.Sqrt(cardW * cardW + cardH * cardH) / 2f;
        float margin   = halfDiag + 30f;

        float cx = ClientSize.Width;
        float cy = ClientSize.Height;

        float targetX   = margin + _rng.NextSingle() * Math.Max(1f, cx - margin * 2f);
        float targetY   = margin + _rng.NextSingle() * Math.Max(1f, cy - margin * 2f);
        float targetRot = (_rng.NextSingle() - 0.5f) * 20f;   // –10 ° … +10 °

        float startX, startY;
        float extra = halfDiag + 60f;
        switch (_rng.Next(4))
        {
            case 0:  startX = _rng.NextSingle() * cx; startY = -extra; break;
            case 1:  startX = cx + extra; startY = _rng.NextSingle() * cy; break;
            case 2:  startX = _rng.NextSingle() * cx; startY = cy + extra; break;
            default: startX = -extra; startY = _rng.NextSingle() * cy; break;
        }
        float startRot = (_rng.NextSingle() - 0.5f) * 120f;   // –60 ° … +60 ° — visible tumble during entry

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

    // ── Tick (~60 fps, UI thread) ──────────────────────────────────────────────

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;

        if (_stage == Stage.Clearing)
        {
            float p = (float)((now - _clearStart).TotalSeconds / ClearSecs);
            float a = Math.Max(0f, 1f - p);
            foreach (var c in _cards) c.Alpha = a;
            if (p >= 1f) Reset();
            _gl.Invalidate();
            return;
        }

        // Fade-out individual cards (rolling mode evictions)
        const double FadeOutSecs = 0.8;
        for (int i = _cards.Count - 1; i >= 0; i--)
        {
            if (_cards[i].State == CardState.FadingOut)
            {
                float ft = (float)((now - _cards[i].FadeStartTime).TotalSeconds / FadeOutSecs);
                _cards[i].Alpha = Math.Max(0f, 1f - ft);
                if (ft >= 1f) _cards.RemoveAt(i);
            }
        }

        foreach (var card in _cards.Where(c => c.State == CardState.Flying))
        {
            float t    = Math.Clamp((float)((now - card.LaunchTime).TotalSeconds / card.FlightDuration), 0f, 1f);
            float posT = EaseOutCubic(t);
            float rotT = EaseOutSine(t);

            card.X        = Lerp(card.StartX,       card.TargetX,        posT);
            card.Y        = Lerp(card.StartY,        card.TargetY,        posT);
            card.Rotation = Lerp(card.StartRotation, card.TargetRotation, rotT);
            card.Scale    = Lerp(0.65f, 1f,                               posT);

            if (t >= 1f) card.State = CardState.Resting;
        }

        _gl.Invalidate();
    }

    // ── Rendering — GPU via SkiaSharp / OpenGL ────────────────────────────────

    private void OnPaintSurface(object? sender, SKPaintGLSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(BgColor);

        if (_stage == Stage.Loading)
        {
            DrawMessage(canvas, e.BackendRenderTarget.Width, e.BackendRenderTarget.Height, "Loading photos…");
            return;
        }

        if (_errorMessage != null)
        {
            DrawMessage(canvas, e.BackendRenderTarget.Width, e.BackendRenderTarget.Height,
                $"Could not load photos:\n{_errorMessage}");
            return;
        }

        if (_photos.Count == 0)
        {
            DrawMessage(canvas, e.BackendRenderTarget.Width, e.BackendRenderTarget.Height,
                "No JPG photos found in the configured folder.\n\nRun   PhotoSaver.scr /c   to choose a folder.");
            return;
        }

        foreach (var card in _cards.OrderBy(c => c.ZOrder))
            DrawCard(canvas, card);
    }

    private void DrawCard(SKCanvas canvas, PhotoCard card)
    {
        if (card.Alpha <= 0.01f) return;

        int pw = card.Photo.Width;
        int ph = card.Photo.Height;
        var (bSide, bTop, bBottom) = GetBorderDims();
        float cardW = pw + bSide * 2;
        float cardH = ph + bTop + bBottom;
        byte  alpha = (byte)(255 * card.Alpha);

        canvas.Save();
        canvas.Translate(card.X, card.Y);
        canvas.RotateDegrees(card.Rotation);
        canvas.Scale(card.Scale);

        // Drop shadow (always drawn — helps photo pop against dark background)
        using (var p = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(ShadowAlpha * card.Alpha)) })
            canvas.DrawRect(-cardW / 2f + ShadowOff, -cardH / 2f + ShadowOff, cardW, cardH, p);

        // White border (skipped entirely in None mode)
        if (_borderStyle != CardBorderStyle.None)
        {
            var borderColor = _borderStyle == CardBorderStyle.Thin
                ? new SKColor(255, 255, 255, alpha)   // pure white, uniform thin border
                : new SKColor(252, 250, 244, alpha);  // warm off-white polaroid body
            using var p = new SKPaint { Color = borderColor };
            canvas.DrawRect(-cardW / 2f, -cardH / 2f, cardW, cardH, p);
        }

        // Photo — offset centres the image within the (possibly asymmetric) border
        float photoX = -pw / 2f;
        float photoY = -ph / 2f - (bBottom - bTop) / 2f;

        using var photoPaint = new SKPaint
        {
            Color         = SKColors.White.WithAlpha(alpha),
            FilterQuality = SKFilterQuality.Medium,
        };
        canvas.DrawBitmap(card.Photo,
            new SKRect(photoX, photoY, photoX + pw, photoY + ph),
            photoPaint);

        canvas.Restore();
    }

    private static void DrawMessage(SKCanvas canvas, int w, int h, string text)
    {
        using var paint = new SKPaint
        {
            Color       = new SKColor(255, 255, 255, 150),
            TextSize    = 26f,
            IsAntialias = true,
            TextAlign   = SKTextAlign.Center,
        };

        string[] lines = text.Split('\n');
        float lineH  = paint.TextSize * 1.65f;
        float totalH = lines.Length * lineH;
        float cx = w / 2f;
        float y  = (h - totalH) / 2f + paint.TextSize;

        foreach (var line in lines)
        {
            canvas.DrawText(line.Trim(), cx, y, paint);
            y += lineH;
        }
    }

    // ── Input ─────────────────────────────────────────────────────────────────

    private void HandleMouseMove(Point p)
    {
        if (!ReadyToExit) return;
        if (!_mouseTracked) { _lastMouse = p; _mouseTracked = true; return; }
        if (Math.Abs(p.X - _lastMouse.X) > 3 || Math.Abs(p.Y - _lastMouse.Y) > 3) Close();
    }

    // ── Easing helpers ────────────────────────────────────────────────────────

    private static float EaseOutCubic(float t) => 1f - MathF.Pow(1f - t, 3f);
    private static float EaseOutSine(float t)  => MathF.Sin(t * MathF.PI / 2f);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
