namespace PrismLight;

public struct Rgb
{
    public float R, G, B;
    public Rgb(float r, float g, float b) { R = r; G = g; B = b; }
    public static Rgb operator *(Rgb c, float k) => new(c.R * k, c.G * k, c.B * k);
    public static Rgb operator +(Rgb a, Rgb b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
    public static Rgb Lerp(Rgb a, Rgb b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    public static Rgb FromArgb(int argb) => new(((argb >> 16) & 255) / 255f, ((argb >> 8) & 255) / 255f, (argb & 255) / 255f);
    public static readonly Rgb Black = new(0, 0, 0);

    public static Rgb Hsv(double h, double s = 1, double v = 1)
    {
        h = (h % 1 + 1) % 1 * 6;
        int i = (int)h; double f = h - i;
        double p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return i switch
        {
            0 => new((float)v, (float)t, (float)p),
            1 => new((float)q, (float)v, (float)p),
            2 => new((float)p, (float)v, (float)t),
            3 => new((float)p, (float)q, (float)v),
            4 => new((float)t, (float)p, (float)v),
            _ => new((float)v, (float)p, (float)q),
        };
    }
}

/// <summary>Where an LED sits. Pos runs 0..1 across the whole rig (in the user's device order);
/// X/Y run 0..1 inside its own device (real key positions for keyboards).</summary>
public readonly record struct LedInfo(int Device, int Order, int DeviceCount, double Pos, double X, double Y, bool IsMatrix);

public sealed class Frame
{
    public double T;          // effect time, already scaled by the speed slider
    public double Dt;         // scaled delta time for this frame
    public Rgb C1, C2;
    public bool Reverse;
    public AudioSnapshot Audio = AudioSnapshot.Silent;
    public double Cpu;        // 0..1
    public Rgb[] Screen = Array.Empty<Rgb>(); // left→right screen colour strips
    public Random Rng = new();
}

public abstract class Effect
{
    public abstract string Name { get; }
    public virtual string Category => "Ambient";
    public virtual bool NeedsAudio => false;
    public virtual bool NeedsCpu => false;
    public virtual bool NeedsScreen => false;
    /// <summary>Called when the LED layout changes; stateful effects size their buffers here.</summary>
    public virtual void Reset(LedInfo[] leds) { }
    public abstract void Render(Frame f, LedInfo[] leds, Rgb[] o);

    protected static double P(Frame f, in LedInfo l) => f.Reverse ? 1 - l.Pos : l.Pos;
    /// <summary>Position inside the LED's own device (0..1), honouring Reverse.</summary>
    protected static double X(Frame f, in LedInfo l) => f.Reverse ? 1 - l.X : l.X;
    protected static bool LeftHalf(in LedInfo l) => l.X < 0.499 || (Math.Abs(l.X - 0.5) < 0.002 && l.Order % 2 == 0);
    /// <summary>Stable pseudo-random 0..1 from integers (per-LED / per-device variation without state).</summary>
    protected static double Hash(int a, int b = 0)
    {
        uint h = (uint)(a * 374761393 + b * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / (double)0xFFFFFF;
    }
    protected static Rgb Palette(double t, params Rgb[] stops)
    {
        t = Frac(t) * stops.Length;
        int i = (int)t;
        return Rgb.Lerp(stops[i % stops.Length], stops[(i + 1) % stops.Length], (float)(t - i));
    }
    protected static double Frac(double x) => x - Math.Floor(x);
    protected static float Clamp01(double x) => (float)(x < 0 ? 0 : x > 1 ? 1 : x);
}

// ───────────────────────────── Basic ─────────────────────────────

sealed class StaticEffect : Effect
{
    public override string Name => "Static";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o) { for (int i = 0; i < o.Length; i++) o[i] = f.C1; }
}

sealed class GradientEffect : Effect
{
    public override string Name => "Gradient";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    { for (int i = 0; i < o.Length; i++) o[i] = Rgb.Lerp(f.C1, f.C2, (float)P(f, l[i])); }
}

sealed class BreathingEffect : Effect
{
    public override string Name => "Breathing";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double ph = f.T * 0.3;
        float v = (float)Math.Pow(0.5 - 0.5 * Math.Cos(Frac(ph) * Math.PI * 2), 1.6);
        var c = ((long)Math.Floor(ph) & 1) == 0 ? f.C1 : f.C2;
        for (int i = 0; i < o.Length; i++) o[i] = c * v;
    }
}

sealed class SpectrumCycleEffect : Effect
{
    public override string Name => "Spectrum Cycle";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    { var c = Rgb.Hsv(f.T * 0.08); for (int i = 0; i < o.Length; i++) o[i] = c; }
}

sealed class StrobeEffect : Effect
{
    public override string Name => "Strobe";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    { var c = Frac(f.T * 2) < 0.12 ? f.C1 : Rgb.Black; for (int i = 0; i < o.Length; i++) o[i] = c; }
}

sealed class OffEffect : Effect
{
    public override string Name => "Off";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o) => Array.Fill(o, Rgb.Black);
}

// ───────────────────────────── Flowing (moves across the whole rig) ─────────────────────────────

sealed class RainbowWaveEffect : Effect
{
    public override string Name => "Rainbow Wave";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    { for (int i = 0; i < o.Length; i++) o[i] = Rgb.Hsv(P(f, l[i]) - f.T * 0.15); }
}

sealed class ColorWaveEffect : Effect
{
    public override string Name => "Color Wave";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            double t = 0.5 + 0.5 * Math.Sin(2 * Math.PI * (P(f, l[i]) * 1.5 - f.T * 0.3));
            o[i] = Rgb.Lerp(f.C1, f.C2, (float)(t * t * (3 - 2 * t)));
        }
    }
}

sealed class CometEffect : Effect
{
    public override string Name => "Comet";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double head = Frac(f.T * 0.25);
        const double tail = 0.3;
        for (int i = 0; i < o.Length; i++)
        {
            double d = Frac(head - P(f, l[i]));
            if (d < tail)
            {
                float k = (float)(1 - d / tail);
                o[i] = Rgb.Lerp(f.C2, f.C1, k) * (k * k);
            }
            else o[i] = f.C2 * 0.02f;
        }
    }
}

sealed class RippleEffect : Effect
{
    public override string Name => "Ripple";
    public override string Category => "Flowing";
    readonly List<(double center, double born, Rgb color)> _rings = new();
    double _next;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        if (f.T >= _next)
        {
            _rings.Add((f.Rng.NextDouble(), f.T, f.Rng.Next(2) == 0 ? f.C1 : f.C2));
            _next = f.T + 0.6 + f.Rng.NextDouble() * 1.2;
        }
        _rings.RemoveAll(r => f.T - r.born > 3);
        for (int i = 0; i < o.Length; i++)
        {
            Rgb c = Rgb.Black;
            foreach (var r in _rings)
            {
                double age = f.T - r.born, radius = age * 0.35;
                double d = Math.Abs(Math.Abs(l[i].Pos - r.center) - radius);
                float k = (float)(Math.Exp(-d * d / 0.0012) * (1 - age / 3));
                c = c + r.color * k;
            }
            o[i] = c;
        }
    }
}

sealed class PoliceEffect : Effect
{
    public override string Name => "Police";
    public override string Category => "Party";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double ph = Frac(f.T * 1.2);
        bool redSide = ph < 0.5;
        double sub = Frac(ph * 2);
        bool on = sub < 0.15 || (sub > 0.25 && sub < 0.4);
        for (int i = 0; i < o.Length; i++)
        {
            // every device (and every Hue room) gets its own red half and blue half;
            // single-light devices alternate red/blue by their place in the chain
            bool left = LeftHalf(l[i]);
            o[i] = on && left == redSide ? (left ? new Rgb(1, 0, 0) : new Rgb(0, 0.15f, 1)) : Rgb.Black;
        }
    }
}

// ───────────────────────────── Nature / ambient ─────────────────────────────

sealed class AuroraEffect : Effect
{
    public override string Name => "Aurora";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var green = new Rgb(0.05f, 1f, 0.45f); var violet = new Rgb(0.55f, 0.1f, 1f); var teal = new Rgb(0f, 0.6f, 0.9f);
        for (int i = 0; i < o.Length; i++)
        {
            double p = l[i].Pos * 3 + l[i].Y * 0.6;
            float a = (float)Noise.Get(p + f.T * 0.12, f.T * 0.05);
            float b = (float)Noise.Get(p * 1.7 - f.T * 0.2, 7.3);
            var c = a < 0.5f ? Rgb.Lerp(green, teal, a * 2) : Rgb.Lerp(teal, violet, (a - 0.5f) * 2);
            o[i] = c * (0.15f + 0.85f * b * b);
        }
    }
}

sealed class OceanEffect : Effect
{
    public override string Name => "Ocean";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var deep = new Rgb(0f, 0.05f, 0.35f); var foam = new Rgb(0.3f, 0.95f, 1f);
        for (int i = 0; i < o.Length; i++)
        {
            double p = l[i].Pos * 4 + l[i].Y;
            double w = 0.5 + 0.5 * Math.Sin(p * 2.1 - f.T * 0.9) * Noise.Get(p * 0.7 + f.T * 0.15, 3.1);
            o[i] = Rgb.Lerp(deep, foam, Clamp01(Math.Pow(w, 2.2)));
        }
    }
}

sealed class FireEffect : Effect
{
    public override string Name => "Fire";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            var li = l[i];
            // keyboards burn bottom-up; strips flicker along their length
            double x = li.IsMatrix ? li.X * 4 : li.Pos * 12, y = li.IsMatrix ? li.Y : 0.5;
            double n = Noise.Get(x + li.Order * 3.7, y * 3 + f.T * 1.6);
            double heat = Math.Clamp(n * 1.35 - (li.IsMatrix ? (1 - y) * 0.6 : 0.15), 0, 1);
            o[i] = FirePalette(heat);
        }
    }
    static Rgb FirePalette(double h) =>
        h < 0.35 ? new Rgb((float)(h / 0.35), 0, 0)
        : h < 0.7 ? new Rgb(1, (float)((h - 0.35) / 0.35 * 0.55), 0)
        : new Rgb(1, (float)(0.55 + (h - 0.7) / 0.3 * 0.4), (float)((h - 0.7) / 0.3 * 0.25));
}

sealed class CandleEffect : Effect
{
    public override string Name => "Candle";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var warm = new Rgb(1f, 0.42f, 0.08f);
        for (int i = 0; i < o.Length; i++)
        {
            double n = Noise.Get(f.T * 6 + l[i].Order * 17.3, l[i].X * 0.5);
            o[i] = warm * (float)(0.45 + 0.55 * n);
        }
    }
}

sealed class LavaLampEffect : Effect
{
    public override string Name => "Lava Lamp";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            double n = Noise.Get(l[i].Pos * 2.5 + l[i].Y + f.T * 0.08, f.T * 0.11);
            double t = Math.Clamp((n - 0.35) * 3.3, 0, 1);
            o[i] = Rgb.Lerp(f.C2 * 0.25f, f.C1, (float)(t * t * (3 - 2 * t)));
        }
    }
}

sealed class PlasmaEffect : Effect
{
    public override string Name => "Plasma";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            double x = l[i].Pos * 6, y = l[i].Y * 3, t = f.T * 0.8;
            double v = Math.Sin(x + t) + Math.Sin((y + t) * 0.7) + Math.Sin((x + y + t) * 0.5) + Math.Sin(Math.Sqrt(x * x + y * y) - t);
            o[i] = Rgb.Hsv(v / 8 + f.T * 0.03);
        }
    }
}

sealed class TwinkleEffect : Effect
{
    public override string Name => "Starfield";
    float[] _lvl = Array.Empty<float>(); bool[] _which = Array.Empty<bool>();
    public override void Reset(LedInfo[] leds) { _lvl = new float[leds.Length]; _which = new bool[leds.Length]; }
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        float decay = (float)Math.Exp(-f.Dt * 2.5);
        double spawn = f.Dt * 0.6;
        for (int i = 0; i < o.Length; i++)
        {
            _lvl[i] *= decay;
            if (f.Rng.NextDouble() < spawn) { _lvl[i] = 1; _which[i] = f.Rng.Next(3) == 0; }
            o[i] = (_which[i] ? f.C2 : f.C1) * (_lvl[i] * _lvl[i]) + f.C1 * 0.02f;
        }
    }
}

sealed class DigitalRainEffect : Effect
{
    public override string Name => "Digital Rain";
    // one "lane" per keyboard column / per strip-device; each has a falling head
    readonly Dictionary<int, (double head, double speed)> _lanes = new();
    int[] _lane = Array.Empty<int>();
    double[] _row = Array.Empty<double>();
    public override void Reset(LedInfo[] leds)
    {
        _lane = new int[leds.Length]; _row = new double[leds.Length]; _lanes.Clear();
        for (int i = 0; i < leds.Length; i++)
        {
            var l = leds[i];
            _lane[i] = l.IsMatrix ? l.Device * 1000 + (int)Math.Round(l.X * 22) : l.Device * 1000 + 999;
            _row[i] = l.IsMatrix ? l.Y : l.X;
        }
    }
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var rng = f.Rng;
        foreach (var k in _lane.Distinct())
        {
            if (!_lanes.TryGetValue(k, out var s)) s = (-rng.NextDouble() * 2, 0.6 + rng.NextDouble() * 0.9);
            s.head += f.Dt * s.speed;
            if (s.head > 1.6) s = (-rng.NextDouble() * 1.5, 0.6 + rng.NextDouble() * 0.9);
            _lanes[k] = s;
        }
        var green = new Rgb(0.1f, 1f, 0.25f); var white = new Rgb(0.75f, 1f, 0.8f);
        for (int i = 0; i < o.Length; i++)
        {
            double d = _lanes[_lane[i]].head - _row[i];
            if (d < 0 || d > 0.45) { o[i] = green * 0.015f; continue; }
            float k = (float)(1 - d / 0.45);
            o[i] = d < 0.06 ? white : green * (k * k);
        }
    }
}

sealed class HeartbeatEffect : Effect
{
    public override string Name => "Heartbeat";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double ph = Frac(f.T * 0.8);
        static double Pulse(double p, double c) => Math.Exp(-Math.Pow((p - c) / 0.045, 2));
        float v = (float)Math.Min(1, Pulse(ph, 0.05) + 0.65 * Pulse(ph, 0.24));
        var c = f.C1 * (0.06f + 0.94f * v);
        for (int i = 0; i < o.Length; i++) o[i] = c;
    }
}

// ───────────────────────────── Reactive ─────────────────────────────

sealed class AudioSpectrumEffect : Effect
{
    public override string Name => "Music Spectrum";
    public override string Category => "Reactive";
    public override bool NeedsAudio => true;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var bands = f.Audio.Bands;
        for (int i = 0; i < o.Length; i++)
        {
            double p = P(f, l[i]);
            double bi = p * (bands.Length - 1);
            int b0 = (int)bi; int b1 = Math.Min(b0 + 1, bands.Length - 1);
            double v = bands[b0] + (bands[b1] - bands[b0]) * (bi - b0);
            // keyboards render as a bar graph: keys light up from the bottom
            if (l[i].IsMatrix) v = (1 - l[i].Y) < v ? Math.Max(v, 0.6) : 0.03;
            o[i] = Rgb.Hsv(0.66 - p * 0.66 + f.T * 0.02) * Clamp01(v);
        }
    }
}

sealed class AudioPulseEffect : Effect
{
    public override string Name => "Bass Pulse";
    public override string Category => "Reactive";
    public override bool NeedsAudio => true;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        float bass = (float)f.Audio.Bass, lvl = (float)f.Audio.Level;
        for (int i = 0; i < o.Length; i++)
        {
            double centre = Math.Abs(l[i].Pos - 0.5) * 2; // pulse expands from the middle of the rig
            float k = Clamp01(bass * 1.3 - centre * (1 - bass));
            o[i] = Rgb.Lerp(f.C2 * (0.05f + 0.25f * lvl), f.C1, k);
        }
    }
}

sealed class CpuMeterEffect : Effect
{
    public override string Name => "CPU Load Meter";
    public override string Category => "Reactive";
    public override bool NeedsCpu => true;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double cpu = f.Cpu;
        var c = cpu < 0.5 ? Rgb.Lerp(new(0, 1, 0.2f), new(1, 0.85f, 0), (float)(cpu * 2))
                          : Rgb.Lerp(new(1, 0.85f, 0), new(1, 0, 0), (float)((cpu - 0.5) * 2));
        for (int i = 0; i < o.Length; i++)
            o[i] = P(f, l[i]) <= Math.Max(cpu, 0.03) ? c : c * 0.06f;
    }
}

sealed class ScreenAmbientEffect : Effect
{
    public override string Name => "Screen Ambient (Hue Sync match)";
    public override string Category => "Reactive";
    public override bool NeedsScreen => true;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var s = f.Screen;
        if (s.Length == 0) { Array.Fill(o, Rgb.Black); return; }
        for (int i = 0; i < o.Length; i++)
        {
            // keyboards mirror the screen left-to-right; everything else maps along the rig order
            double p = l[i].IsMatrix ? l[i].X : P(f, l[i]);
            double ci = Math.Clamp(p, 0, 1) * (s.Length - 1);
            int c0 = (int)ci, c1 = Math.Min(c0 + 1, s.Length - 1);
            o[i] = Rgb.Lerp(s[c0], s[c1], (float)(ci - c0));
        }
    }
}

public static class EffectRegistry
{
    public static readonly Func<Effect>[] Factories = Scenes.All
        .Select(sc => (Func<Effect>)(() => new SceneEffect(sc.Name, sc.Style)))
        // Holidays: Halloween first, then the rest roughly through the year
        .Concat(Holidays.Scenes.Take(1).Select(sc => (Func<Effect>)(() => new SceneEffect(sc.Name, sc.Style, "Holidays"))))
        .Concat(new Func<Effect>[] { () => new HauntedHouseEffect(), () => new PumpkinPatchEffect(),
            () => new ChristmasEffect(), () => new ChristmasRedGreenEffect(), () => new CandyCaneEffect(), () => new HolidayEffect() })
        .Concat(Holidays.Scenes.Skip(1).Select(sc => (Func<Effect>)(() => new SceneEffect(sc.Name, sc.Style, "Holidays"))))
        .Concat(new Func<Effect>[] { () => new ValentinesEffect(), () => new FourthOfJulyEffect() })
        .Concat(new Func<Effect>[]
    {
        () => new RainbowWaveEffect(), () => new SpectrumCycleEffect(), () => new ColorWaveEffect(),
        () => new CometEffect(), () => new DualCometEffect(), () => new ScannerEffect(), () => new MeteorRainEffect(),
        () => new MarqueeEffect(), () => new ColorWipeEffect(), () => new RippleEffect(), () => new RainbowSpinEffect(), () => new BouncingBallsEffect(),
        () => new AuroraEffect(), () => new OceanEffect(), () => new FireEffect(), () => new CandleEffect(),
        () => new LavaLampEffect(), () => new PlasmaEffect(), () => new TwinkleEffect(),
        () => new DigitalRainEffect(), () => new HeartbeatEffect(), () => new SynthwaveEffect(), () => new SunsetEffect(),
        () => new SparkleEffect(), () => new DissolveEffect(), () => new LightningEffect(),
        () => new PartyEffect(), () => new PoliceEffect(), () => new FireworksEffect(), () => new GlitchEffect(),
        () => new ScreenAmbientEffect(), () => new AudioSpectrumEffect(), () => new AudioPulseEffect(), () => new VuMeterEffect(), () => new BeatFlashEffect(), () => new CpuMeterEffect(),
        () => new StaticEffect(), () => new GradientEffect(), () => new BreathingEffect(), () => new ColorShiftEffect(), () => new PulseEffect(),
        () => new StrobeEffect(), () => new OffEffect(),
    }).ToArray();

    public static readonly string[] CategoryOrder = { "Scenes", "Holidays", "Flowing", "Ambient", "Party", "Reactive", "Basic" };

    public static readonly (string Name, string Category)[] All =
        Factories.Select(fn => { var e = fn(); return (e.Name, e.Category); }).ToArray();

    public static Effect Create(string name) =>
        Factories.Select(fn => fn()).FirstOrDefault(e => e.Name == name) ?? new RainbowWaveEffect();
}

/// <summary>Small, fast 2D value noise (0..1) — enough for organic-looking effects.</summary>
static class Noise
{
    static readonly byte[] Perm = BuildPerm();
    static byte[] BuildPerm()
    {
        var p = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        new Random(1337).Shuffle(p);
        return p.Concat(p).ToArray();
    }
    static double Hash(int x, int y) => Perm[Perm[x & 255] + (y & 255)] / 255.0;
    public static double Get(double x, double y)
    {
        int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y);
        double xf = x - xi, yf = y - yi;
        double u = xf * xf * (3 - 2 * xf), v = yf * yf * (3 - 2 * yf);
        double a = Hash(xi, yi), b = Hash(xi + 1, yi), c = Hash(xi, yi + 1), d = Hash(xi + 1, yi + 1);
        double n1 = a + (b - a) * u, n2 = c + (d - c) * u;
        return n1 + (n2 - n1) * v;
    }
}
