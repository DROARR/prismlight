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

/// <summary>Samples the screen at low resolution (left→right strips) so PC lights can follow what's on screen —
/// the same idea Philips Hue Sync uses, so the two stay visually matched.</summary>
public sealed class ScreenSampler : IDisposable
{
    public const int Columns = 12;
    readonly Bitmap _small = new(Columns * 4, 9);
    readonly Rgb[] _cols = new Rgb[Columns], _smooth = new Rgb[Columns];
    DateTime _last = DateTime.MinValue;

    public Rgb[] Sample()
    {
        if ((DateTime.UtcNow - _last).TotalMilliseconds < 60) return _smooth; // ~16 Hz is plenty
        _last = DateTime.UtcNow;
        try
        {
            var b = Screen.PrimaryScreen!.Bounds;
            using var full = new Bitmap(b.Width / 8, b.Height / 8);
            using (var g = Graphics.FromImage(full))
            {
                var hdcDst = g.GetHdc();
                var hdcSrc = GetDC(IntPtr.Zero);
                SetStretchBltMode(hdcDst, 4 /*HALFTONE*/);
                StretchBlt(hdcDst, 0, 0, full.Width, full.Height, hdcSrc, b.X, b.Y, b.Width, b.Height, 0x00CC0020);
                ReleaseDC(IntPtr.Zero, hdcSrc);
                g.ReleaseHdc(hdcDst);
            }
            using (var g = Graphics.FromImage(_small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.DrawImage(full, 0, 0, _small.Width, _small.Height);
            }
            for (int c = 0; c < Columns; c++)
            {
                double r = 0, gg = 0, bb = 0; int n = 0;
                for (int x = c * 4; x < c * 4 + 4; x++)
                    for (int y = 0; y < _small.Height; y++) { var p = _small.GetPixel(x, y); r += p.R; gg += p.G; bb += p.B; n++; }
                var col = new Rgb((float)(r / n / 255), (float)(gg / n / 255), (float)(bb / n / 255));
                _cols[c] = Saturate(col);
                _smooth[c] = Rgb.Lerp(_smooth[c], _cols[c], 0.45f);
            }
        }
        catch { /* e.g. secure desktop / lock screen */ }
        return _smooth;
    }

    // screen averages look washed out on LEDs, so boost saturation a bit
    static Rgb Saturate(Rgb c)
    {
        float max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        if (max < 0.02f) return Rgb.Black;
        float avg = (c.R + c.G + c.B) / 3, k = 1.6f;
        var s = new Rgb(Math.Clamp(avg + (c.R - avg) * k, 0, 1), Math.Clamp(avg + (c.G - avg) * k, 0, 1), Math.Clamp(avg + (c.B - avg) * k, 0, 1));
        return s * (1 / Math.Max(0.35f, Math.Max(s.R, Math.Max(s.G, s.B))) * Math.Min(1f, max * 1.2f));
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);

    public void Dispose() => _small.Dispose();
}
