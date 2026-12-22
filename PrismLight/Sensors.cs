using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

#pragma warning disable CS0618 // WasapiLoopbackCapture still works fine for system-wide loopback
namespace PrismLight;

public sealed class AudioSnapshot
{
    public double[] Bands = new double[16];
    public double Bass, Level;
    public static readonly AudioSnapshot Silent = new();
}

/// <summary>Listens to whatever the PC is playing (WASAPI loopback) and turns it into 16 bands + bass.
/// Only runs while an audio-reactive effect is selected.</summary>
public sealed class AudioAnalyzer : IDisposable
{
    const int FftSize = 2048, BandCount = 16;
    WasapiLoopbackCapture? _cap;
    readonly Complex[] _fft = new Complex[FftSize];
    readonly float[] _ring = new float[FftSize];
    int _ringPos, _channels = 2, _rate = 48000;
    readonly double[] _bands = new double[BandCount], _peak = Enumerable.Repeat(0.05, BandCount).ToArray();
    double _bass, _bassPeak = 0.05, _level;
    readonly object _lock = new();

    public bool Running => _cap != null;

    public void Start()
    {
        if (_cap != null) return;
        try
        {
            _cap = new WasapiLoopbackCapture();
            _channels = _cap.WaveFormat.Channels; _rate = _cap.WaveFormat.SampleRate;
            _cap.DataAvailable += OnData;
            _cap.StartRecording();
        }
        catch { _cap?.Dispose(); _cap = null; }
    }

    public void Stop()
    {
        var c = _cap; _cap = null;
        if (c == null) return;
        try { c.StopRecording(); } catch { }
        c.Dispose();
        lock (_lock) { Array.Clear(_bands); _bass = _level = 0; }
    }

    void OnData(object? s, WaveInEventArgs e)
    {
        // loopback format is 32-bit float
        int frames = e.BytesRecorded / 4 / _channels;
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            for (int ch = 0; ch < _channels; ch++) sum += BitConverter.ToSingle(e.Buffer, (f * _channels + ch) * 4);
            _ring[_ringPos] = sum / _channels;
            _ringPos = (_ringPos + 1) % FftSize;
        }
        Analyse();
    }

    void Analyse()
    {
        for (int i = 0; i < FftSize; i++)
        {
            float w = (float)FastFourierTransform.HannWindow(i, FftSize);
            _fft[i].X = _ring[(_ringPos + i) % FftSize] * w; _fft[i].Y = 0;
        }
        FastFourierTransform.FFT(true, 11, _fft);
        double binHz = (double)_rate / FftSize;
        lock (_lock)
        {
            double total = 0;
            for (int b = 0; b < BandCount; b++)
            {
                // log-spaced bands from 40 Hz to 16 kHz
                double lo = 40 * Math.Pow(400, (double)b / BandCount), hi = 40 * Math.Pow(400, (double)(b + 1) / BandCount);
                int i0 = Math.Max(1, (int)(lo / binHz)), i1 = Math.Max(i0 + 1, (int)(hi / binHz));
                double mag = 0;
                for (int i = i0; i < i1 && i < FftSize / 2; i++) mag = Math.Max(mag, Math.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y));
                _peak[b] = Math.Max(mag, _peak[b] * 0.9995);          // slow auto-gain
                double v = Math.Clamp(mag / _peak[b], 0, 1);
                _bands[b] = v > _bands[b] ? v : _bands[b] * 0.85;     // fast attack, smooth fall
                total += v;
            }
            double bass = 0;
            for (int i = (int)(30 / binHz); i < (int)(150 / binHz); i++) bass = Math.Max(bass, Math.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y));
            _bassPeak = Math.Max(bass, _bassPeak * 0.9995);
            double bv = Math.Clamp(bass / _bassPeak, 0, 1);
            bv = Math.Pow(bv, 2.2);
            _bass = bv > _bass ? bv : _bass * 0.8;
            _level = total / BandCount;
        }
    }

    public AudioSnapshot Snapshot()
    {
        lock (_lock) return new AudioSnapshot { Bands = (double[])_bands.Clone(), Bass = _bass, Level = _level };
    }

    public void Dispose() => Stop();
}

/// <summary>Whole-system CPU usage from GetSystemTimes (no extra packages, near-zero cost).</summary>
public sealed class CpuMonitor
{
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    long _idle, _total; double _value, _smooth;
    DateTime _last = DateTime.MinValue;

    public double Read()
    {
        if ((DateTime.UtcNow - _last).TotalMilliseconds >= 500 && GetSystemTimes(out var i, out var k, out var u))
        {
            long total = k + u; // kernel time includes idle
            long dt = total - _total, di = i - _idle;
            if (_total != 0 && dt > 0) _value = 1 - (double)di / dt;
            _idle = i; _total = total; _last = DateTime.UtcNow;
        }
        _smooth += (_value - _smooth) * 0.1;
        return Math.Clamp(_smooth, 0, 1);
    }
}

/// <summary>Screen Ambient tuning, modelled on Hue Sync's intensity levels.</summary>
public sealed class ScreenSync
{
    /// <summary>Subtle, Moderate, High, Intense — or Custom once a slider is moved.</summary>
    public string Intensity { get; set; } = "Moderate";
    public int Responsiveness { get; set; } = 45; // 0 = slow, smooth fades … 100 = follows every frame
    public int ColourBoost { get; set; } = 50;    // 0 = true screen colours … 100 = vivid
    public int Dynamics { get; set; } = 40;       // 0 = steady brightness … 100 = dark scenes go dark, bright scenes blaze
    public int Flash { get; set; } = 0;           // 0 = none … 100 = big flashes on sudden bright moments (explosions, lightning)
    public int Display { get; set; } = -1;        // -1 = primary display, otherwise index into the display list

    public static readonly string[] Levels = { "Subtle", "Moderate", "High", "Intense" };
    public void ApplyPreset(string level)
    {
        (Responsiveness, ColourBoost, Dynamics, Flash) = level switch
        {
            "Subtle" => (0, 20, 5, 0),
            "High" => (72, 75, 70, 30),
            "Intense" => (95, 100, 95, 70),
            _ => (45, 50, 40, 0),
        };
        Intensity = level;
    }
}

/// <summary>Samples the screen at low resolution (left→right strips) so lights can follow what's on screen —
/// the same idea Philips Hue Sync uses, with the same kind of intensity controls.</summary>
public sealed class ScreenSampler : IDisposable
{
    public const int Columns = 12;
    readonly Bitmap _small = new(Columns * 4, 9);
    readonly Rgb[] _raw = new Rgb[Columns], _smooth = new Rgb[Columns], _out = new Rgb[Columns];
    DateTime _last = DateTime.MinValue;
    double _slowLum, _flash;

    public static string[] DisplayNames() => Screen.AllScreens
        .Select((s, i) => $"{i + 1}: {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? " (primary)" : "")}").ToArray();

    // Screen capture runs on its own thread. Windows' screen copy (StretchBlt from the desktop) can hang for hours —
    // e.g. around display sleep or mode changes — and it used to take the whole effect engine (every zone) with it.
    // Now the engine only reads the latest colours; a capture that hangs is abandoned and a fresh thread takes over.
    readonly object _outLock = new();
    readonly Rgb[] _published = new Rgb[Columns];
    volatile ScreenSync? _cfg;
    DateTime _lastAsked;            // when the engine last wanted screen colours (the worker idles when nobody asks)
    long _generation;               // bumps when a stuck worker is replaced; old workers exit if they ever return
    DateTime _captureStarted;       // non-default while a capture is in progress
    DateTime _lastRestart = DateTime.MinValue;
    int _restarts;
    Thread? _worker;
    static bool _testHung;

    /// <summary>Latest screen colours (never blocks). Starts the capture thread on first use.</summary>
    public Rgb[] Sample(ScreenSync cfg)
    {
        _cfg = cfg; _lastAsked = DateTime.UtcNow;
        var started = _captureStarted;
        if (_worker == null || !_worker.IsAlive) StartWorker();
        else if (started != default && (DateTime.UtcNow - started).TotalSeconds > 5)
        {
            // a capture is hung inside Windows: leave that thread behind and start another, backing off if it keeps happening
            double wait = Math.Min(600, 10 * Math.Pow(2, Math.Min(_restarts, 6)));
            if ((DateTime.UtcNow - _lastRestart).TotalSeconds > wait)
            {
                Diag.Log($"Screen capture hung inside Windows for {(DateTime.UtcNow - started).TotalSeconds:0}s — starting a fresh capture thread (Screen Ambient pauses meanwhile; other effects are unaffected)");
                _restarts++; _lastRestart = DateTime.UtcNow;
                StartWorker();
            }
        }
        else if (started == default && (DateTime.UtcNow - _lastRestart).TotalMinutes > 30) _restarts = 0;
        var res = new Rgb[Columns];
        lock (_outLock) Array.Copy(_published, res, Columns);
        return res;
    }

    void StartWorker()
    {
        long gen = Interlocked.Increment(ref _generation);
        _captureStarted = default;
        _worker = new Thread(() => Work(gen)) { IsBackground = true, Name = "PrismLight screen capture" };
        _worker.Start();
    }

    void Work(long gen)
    {
        while (Interlocked.Read(ref _generation) == gen)
        {
            var cfg = _cfg;
            if (cfg == null || (DateTime.UtcNow - _lastAsked).TotalSeconds > 2) { Thread.Sleep(200); _last = DateTime.MinValue; continue; }
            double intervalMs = 120 - 87 * cfg.Responsiveness / 100.0; // ~8 Hz when subtle … ~30 Hz when intense
            double since = (DateTime.UtcNow - _last).TotalMilliseconds;
            if (since < intervalMs) { Thread.Sleep((int)Math.Max(1, intervalMs - since)); continue; }
            _captureStarted = DateTime.UtcNow;
            // test hook: PRISMLIGHT_TEST_SCREEN_HANG_SECONDS=N makes one capture hang forever after N seconds
            if (!_testHung && int.TryParse(Environment.GetEnvironmentVariable("PRISMLIGHT_TEST_SCREEN_HANG_SECONDS"), out var hangAfter)
                && (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds > hangAfter)
            { _testHung = true; Thread.Sleep(Timeout.Infinite); }
            Capture(cfg, gen);
            if (Interlocked.Read(ref _generation) != gen) return; // replaced while this capture was hung: don't publish
            _captureStarted = default;
            lock (_outLock) Array.Copy(_out, _published, Columns);
        }
    }

    void Capture(ScreenSync cfg, long gen)
    {
        double resp = cfg.Responsiveness / 100.0;
        var now = DateTime.UtcNow;
        double dt = _last == DateTime.MinValue ? 0.1 : (now - _last).TotalSeconds;
        _last = now;
        dt = Math.Min(dt, 0.5);
        try
        {
            var screens = Screen.AllScreens;
            var scr = cfg.Display >= 0 && cfg.Display < screens.Length ? screens[cfg.Display] : Screen.PrimaryScreen!;
            var b = scr.Bounds;
            using var full = new Bitmap(Math.Max(16, b.Width / 8), Math.Max(9, b.Height / 8));
            using (var g = Graphics.FromImage(full))
            {
                var hdcDst = g.GetHdc();
                var hdcSrc = GetDC(IntPtr.Zero);
                SetStretchBltMode(hdcDst, 4 /*HALFTONE*/);
                StretchBlt(hdcDst, 0, 0, full.Width, full.Height, hdcSrc, b.X, b.Y, b.Width, b.Height, 0x00CC0020);
                ReleaseDC(IntPtr.Zero, hdcSrc);
                g.ReleaseHdc(hdcDst);
            }
            if (Interlocked.Read(ref _generation) != gen) return; // this thread was replaced while the copy hung
            using (var g = Graphics.FromImage(_small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(full, 0, 0, _small.Width, _small.Height);
            }
            double lumSum = 0;
            for (int c = 0; c < Columns; c++)
            {
                double r = 0, gg = 0, bb = 0; int n = 0;
                for (int x = c * 4; x < c * 4 + 4; x++)
                    for (int y = 0; y < _small.Height; y++) { var p = _small.GetPixel(x, y); r += p.R; gg += p.G; bb += p.B; n++; }
                _raw[c] = new Rgb((float)(r / n / 255), (float)(gg / n / 255), (float)(bb / n / 255));
                lumSum += Math.Max(_raw[c].R, Math.Max(_raw[c].G, _raw[c].B));
            }

            // responsiveness: time-based smoothing, from ~2.5 s fades (0) to near-instant (100)
            double tau = 2.5 * Math.Pow(0.012, resp);
            float alpha = (float)(1 - Math.Exp(-dt / tau));
            for (int c = 0; c < Columns; c++) _smooth[c] = Rgb.Lerp(_smooth[c], _raw[c], alpha);
            // calm end: lights drift together toward the overall screen colour instead of each doing its own thing
            float together = (float)(0.6 * Math.Pow(1 - resp, 2));
            Rgb avgCol = Rgb.Black;
            for (int c = 0; c < Columns; c++) avgCol = avgCol + _smooth[c] * (1f / Columns);

            // flash: a sudden jump in overall brightness (explosion, lightning, scene cut to bright) kicks the lights
            double lum = lumSum / Columns;
            if (cfg.Flash > 0 && lum - _slowLum > 0.12) _flash = Math.Max(_flash, Math.Min(1, (lum - _slowLum) * 4));
            _slowLum += (lum - _slowLum) * (1 - Math.Exp(-dt / 0.6));
            _flash *= Math.Exp(-dt / 0.25);

            for (int c = 0; c < Columns; c++)
            {
                var col = Shape(Rgb.Lerp(_smooth[c], avgCol, together), cfg);
                if (_flash > 0.01) col = Rgb.Lerp(col, Rgb.Lerp(col * 1.6f, new Rgb(1, 1, 1), 0.35f), (float)(_flash * cfg.Flash / 100.0));
                _out[c] = new Rgb(Math.Clamp(col.R, 0, 1), Math.Clamp(col.G, 0, 1), Math.Clamp(col.B, 0, 1));
            }
        }
        catch { /* e.g. secure desktop / lock screen */ }
    }

    /// <summary>Colour boost and brightness dynamics.</summary>
    static Rgb Shape(Rgb c, ScreenSync cfg)
    {
        float max = Math.Max(c.R, Math.Max(c.G, c.B));
        if (max < 0.01f) return Rgb.Black;
        // colour boost: screen averages look washed out on LEDs
        // …but only boost colours that are really there: near-grey screens (desktop, documents) stay white
        // instead of a tiny tint being pumped up into pink or blue
        float min = Math.Min(c.R, Math.Min(c.G, c.B));
        float sat = (max - min) / max;
        float need = Math.Clamp((sat - 0.05f) / 0.17f, 0, 1); need = need * need * (3 - 2 * need);
        float avg = (c.R + c.G + c.B) / 3, k = 1f + 1.4f * cfg.ColourBoost / 100f * need;
        if (need == 0) c = new Rgb(avg, avg, avg); // pure neutral
        var s = new Rgb(Math.Clamp(avg + (c.R - avg) * k, 0, 1), Math.Clamp(avg + (c.G - avg) * k, 0, 1), Math.Clamp(avg + (c.B - avg) * k, 0, 1));
        float smax = Math.Max(s.R, Math.Max(s.G, s.B));
        if (smax < 0.001f) return Rgb.Black;
        // dynamics: how strongly brightness follows the scene (low = steady glow, high = dark stays dark, bright blazes)
        double d = cfg.Dynamics / 100.0;
        double floor = 0.55 * (1 - d), gamma = 0.5 + 0.9 * d;
        double level = Math.Min(1, max * 1.4);
        double target = floor + (1 - floor) * Math.Pow(level, gamma);
        return s * (float)(target / smax);
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);

    public void Dispose() { Interlocked.Increment(ref _generation); }
}
