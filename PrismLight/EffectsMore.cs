namespace PrismLight;

// Effects inspired by popular lighting apps and LED firmware (iCUE, Armoury Crate, Chroma, WLED, SignalRGB) —
// all written from scratch for PrismLight. Each is checked by --selftest to reach Hue lights at the end of the chain.

// ───────────────────────────── Flowing ─────────────────────────────

sealed class ScannerEffect : Effect
{
    public override string Name => "Scanner";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double ph = Frac(f.T * 0.3), eye = ph < 0.5 ? ph * 2 : 2 - ph * 2; // sweeps back and forth
        for (int i = 0; i < o.Length; i++)
        {
            double d = (P(f, l[i]) - eye) / 0.07;
            o[i] = f.C1 * (float)Math.Exp(-d * d) + f.C1 * 0.03f;
        }
    }
}

sealed class DualCometEffect : Effect
{
    public override string Name => "Dual Comet";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double a = Frac(f.T * 0.22), b = Frac(-f.T * 0.22 + 0.5);
        for (int i = 0; i < o.Length; i++)
        {
            double p = P(f, l[i]);
            double da = Frac(a - p), db = Frac(p - b);
            float ka = da < 0.25 ? (float)Math.Pow(1 - da / 0.25, 2) : 0;
            float kb = db < 0.25 ? (float)Math.Pow(1 - db / 0.25, 2) : 0;
            o[i] = f.C1 * ka + f.C2 * kb;
        }
    }
}

sealed class MarqueeEffect : Effect
{
    public override string Name => "Marquee";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            // theatre-chase: every third "bulb" lit, marching along; sparse lights (Hue) still alternate
            long cell = (long)Math.Floor(P(f, l[i]) * 36 + f.T * 3);
            o[i] = ((cell % 3) + 3) % 3 == 0 ? f.C1 : f.C2 * 0.08f;
        }
    }
}

sealed class ColorWipeEffect : Effect
{
    public override string Name => "Color Wipe";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double ph = Frac(f.T * 0.2);
        bool first = ph < 0.5;
        double edge = first ? ph * 2 : ph * 2 - 1;
        for (int i = 0; i < o.Length; i++)
        {
            bool filled = P(f, l[i]) <= edge;
            o[i] = first ? (filled ? f.C1 : f.C2) : (filled ? f.C2 : f.C1);
        }
    }
}

sealed class MeteorRainEffect : Effect
{
    public override string Name => "Meteor Rain";
    public override string Category => "Flowing";
    float[] _lvl = Array.Empty<float>();
    public override void Reset(LedInfo[] leds) => _lvl = new float[leds.Length];
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double head = Frac(f.T * 0.28) * 1.3 - 0.15;
        for (int i = 0; i < o.Length; i++)
        {
            // trail breaks up randomly, like burning debris
            if (f.Rng.NextDouble() < 0.6) _lvl[i] *= (float)Math.Exp(-f.Dt * 3.5);
            double d = head - P(f, l[i]);
            if (d >= 0 && d < 0.03) _lvl[i] = 1;
            float k = _lvl[i];
            o[i] = d >= 0 && d < 0.03 ? Rgb.Lerp(f.C1, new Rgb(1, 1, 1), 0.6f) : f.C1 * (k * k);
        }
    }
}

sealed class RainbowSpinEffect : Effect
{
    public override string Name => "Rainbow Spin";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            var li = l[i];
            double h = li.IsMatrix
                ? Math.Atan2(li.Y - 0.5, (li.X - 0.5) * 2.5) / (2 * Math.PI) + Math.Sqrt(Math.Pow((li.X - 0.5) * 2.5, 2) + Math.Pow(li.Y - 0.5, 2)) * 0.4
                : X(f, li); // fans/rings: a rainbow spinning around each device; Hue rooms: one rainbow across the room
            o[i] = Rgb.Hsv(h - f.T * 0.25 + li.Order * 0.13);
        }
    }
}

sealed class BouncingBallsEffect : Effect
{
    public override string Name => "Bouncing Balls";
    public override string Category => "Flowing";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        Span<double> pos = stackalloc double[3];
        for (int b = 0; b < 3; b++) pos[b] = Math.Abs(Math.Sin(f.T * (0.9 + b * 0.37) + b * 1.7)); // |sin| ≈ a bounce
        for (int i = 0; i < o.Length; i++)
        {
            Rgb c = Rgb.Black;
            double p = P(f, l[i]);
            for (int b = 0; b < 3; b++)
            {
                double d = (p - pos[b]) / 0.05;
                c = c + Rgb.Hsv(b / 3.0 + f.T * 0.02) * (float)Math.Exp(-d * d);
            }
            o[i] = c;
        }
    }
}

// ───────────────────────────── Ambient ─────────────────────────────

sealed class SynthwaveEffect : Effect
{
    public override string Name => "Synthwave";
    static readonly Rgb Pink = new(1f, 0.08f, 0.55f), Purple = new(0.45f, 0.05f, 1f), Cyan = new(0f, 0.85f, 1f), Orange = new(1f, 0.35f, 0.05f);
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
            o[i] = Palette(P(f, l[i]) * 0.8 + l[i].Y * 0.15 - f.T * 0.06, Pink, Purple, Cyan, Purple, Orange);
    }
}

sealed class SunsetEffect : Effect
{
    public override string Name => "Sunset";
    static readonly Rgb Indigo = new(0.15f, 0.02f, 0.4f), Magenta = new(0.8f, 0.05f, 0.45f), Ember = new(1f, 0.25f, 0.02f), Gold = new(1f, 0.6f, 0.1f);
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            double n = Noise.Get(l[i].Pos * 2 + f.T * 0.05, l[i].Order * 1.3 + f.T * 0.03);
            o[i] = Palette(Math.Clamp(n * 0.75 + (1 - l[i].Y) * 0.2, 0, 0.999) * 0.75, Indigo, Magenta, Ember, Gold);
        }
    }
}

sealed class ColorShiftEffect : Effect
{
    public override string Name => "Color Shift";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        float t = (float)(0.5 - 0.5 * Math.Cos(f.T * 0.6));
        var c = Rgb.Lerp(f.C1, f.C2, t);
        for (int i = 0; i < o.Length; i++) o[i] = c;
    }
}

sealed class PulseEffect : Effect
{
    public override string Name => "Pulse";
    public override string Category => "Basic";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double ph = Frac(f.T * 0.6);
        var c = (((long)Math.Floor(f.T * 0.6)) & 1) == 0 ? f.C1 : f.C2;
        float v = (float)Math.Exp(-ph * 4); // sharp attack, slow fade
        for (int i = 0; i < o.Length; i++) o[i] = c * Math.Max(v, 0.04f);
    }
}

sealed class SparkleEffect : Effect
{
    public override string Name => "Sparkle";
    float[] _s = Array.Empty<float>();
    public override void Reset(LedInfo[] leds) => _s = new float[leds.Length];
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        float decay = (float)Math.Exp(-f.Dt * 9);
        for (int i = 0; i < o.Length; i++)
        {
            _s[i] *= decay;
            if (f.Rng.NextDouble() < f.Dt * 0.9) _s[i] = 1;
            o[i] = Rgb.Lerp(f.C1 * 0.35f, new Rgb(1, 1, 1), _s[i]);
        }
    }
}

sealed class HolidayEffect : Effect
{
    public override string Name => "Holiday Lights";
    public override string Category => "Holidays";
    static readonly Rgb[] Bulbs = { new(1f, 0.02f, 0.02f), new(0.05f, 1f, 0.1f), new(1f, 0.6f, 0.05f), new(0.1f, 0.25f, 1f), new(1f, 0.85f, 0.6f) };
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            // each bulb changes to another colour every few seconds (its own timing), dimming as it switches
            double period = 4 + Hash(i, 99) * 3, ph = f.T / period + Hash(i, 7);
            int step = (int)Math.Floor(ph);
            var bulb = Bulbs[(int)(Hash(i + step * 131, l[i].Order) * Bulbs.Length) % Bulbs.Length];
            double into = Frac(ph) * period;
            float swapDim = (float)(into < 0.5 ? 0.2 + 1.6 * into : 1);
            double tw = Noise.Get(f.T * 0.8 + i * 3.1, l[i].Order * 7.7);
            o[i] = bulb * (float)((0.35 + 0.65 * tw * tw) * swapDim);
        }
    }
}

sealed class DissolveEffect : Effect
{
    public override string Name => "Dissolve";
    bool[] _on = Array.Empty<bool>(); float[] _mix = Array.Empty<float>();
    public override void Reset(LedInfo[] leds) { _on = new bool[leds.Length]; _mix = new float[leds.Length]; }
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        for (int i = 0; i < o.Length; i++)
        {
            if (f.Rng.NextDouble() < f.Dt * 0.35) _on[i] = !_on[i];
            _mix[i] += ((_on[i] ? 1 : 0) - _mix[i]) * (float)Math.Min(1, f.Dt * 3);
            o[i] = Rgb.Lerp(f.C1, f.C2, _mix[i]);
        }
    }
}

sealed class LightningEffect : Effect
{
    public override string Name => "Thunderstorm";
    double _strikeAt = 0.5, _center, _width;
    int _flashes;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        if (f.T >= _strikeAt + 0.6)
        {
            _strikeAt = f.T + 1.5 + f.Rng.NextDouble() * 4;
            _center = f.Rng.NextDouble(); _width = f.Rng.NextDouble() < 0.35 ? 2 : 0.15 + f.Rng.NextDouble() * 0.3;
            _flashes = 1 + f.Rng.Next(3);
        }
        double age = f.T - _strikeAt;
        float flash = 0;
        if (age >= 0)
            for (int k = 0; k < _flashes; k++)
            {
                double a = age - k * 0.13;
                if (a >= 0 && a < 0.25) flash = Math.Max(flash, (float)Math.Exp(-a * 18));
            }
        var sky = new Rgb(0.01f, 0.02f, 0.07f); var bolt = new Rgb(0.8f, 0.85f, 1f);
        for (int i = 0; i < o.Length; i++)
        {
            float k = Math.Abs(l[i].Pos - _center) < _width ? flash : flash * 0.15f;
            o[i] = sky + bolt * k;
        }
    }
}

// ───────────────────────────── Party ─────────────────────────────

sealed class PartyEffect : Effect
{
    public override string Name => "Party";
    public override string Category => "Party";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        long beat = (long)Math.Floor(f.T * 1.6);
        float env = (float)Math.Max(0.35, Math.Exp(-Frac(f.T * 1.6) * 2.5));
        for (int i = 0; i < o.Length; i++)
            o[i] = Rgb.Hsv(Hash((int)beat, l[i].Order * 31 + (l[i].X < 0.5 ? 0 : 7))) * env; // each device / half gets its own colour per beat
    }
}

sealed class FireworksEffect : Effect
{
    public override string Name => "Fireworks";
    public override string Category => "Party";
    readonly List<(double center, double born, Rgb color)> _bursts = new();
    double _next;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        if (f.T >= _next)
        {
            _bursts.Add((f.Rng.NextDouble(), f.T, Rgb.Hsv(f.Rng.NextDouble(), 0.85)));
            _next = f.T + 0.35 + f.Rng.NextDouble() * 0.9;
        }
        _bursts.RemoveAll(b => f.T - b.born > 2.2);
        for (int i = 0; i < o.Length; i++)
        {
            Rgb c = Rgb.Black;
            foreach (var b in _bursts)
            {
                double age = f.T - b.born, r = 0.03 + age * 0.22;
                double d = Math.Abs(l[i].Pos - b.center);
                if (d > r) continue;
                float fade = (float)Math.Pow(1 - age / 2.2, 2);
                float flick = 0.6f + 0.4f * (float)Hash(i, (int)(f.T * 20));
                c = c + (age < 0.08 ? new Rgb(1, 1, 1) : b.color) * (fade * flick);
            }
            o[i] = c;
        }
    }
}

sealed class GlitchEffect : Effect
{
    public override string Name => "Cyber Glitch";
    public override string Category => "Party";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        int tick = (int)Math.Floor(f.T * 7);
        var cyan = new Rgb(0, 1, 0.9f); var magenta = new Rgb(1, 0, 0.8f);
        for (int i = 0; i < o.Length; i++)
        {
            int seg = (int)(l[i].Pos * 24);
            double r = Hash(seg, tick);
            o[i] = r > 0.88 ? new Rgb(1, 1, 1) : r > 0.6 ? cyan : r > 0.35 ? magenta * 0.8f : new Rgb(0.02f, 0, 0.05f);
        }
    }
}

// ───────────────────────────── Music ─────────────────────────────

sealed class VuMeterEffect : Effect
{
    public override string Name => "VU Meter";
    public override string Category => "Reactive";
    public override bool NeedsAudio => true;
    double _lvl, _peak;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        _lvl += (f.Audio.Level * 1.6 - _lvl) * 0.35;
        _peak = Math.Max(_lvl, _peak - f.Dt * 0.25);
        for (int i = 0; i < o.Length; i++)
        {
            // each device is its own meter (keyboards fill bottom-up), green → yellow → red
            double p = l[i].IsMatrix ? 1 - l[i].Y : X(f, l[i]);
            var c = p < 0.6 ? new Rgb(0, 1, 0.15f) : p < 0.85 ? new Rgb(1, 0.8f, 0) : new Rgb(1, 0, 0);
            o[i] = p <= _lvl ? c : Math.Abs(p - _peak) < 0.04 ? new Rgb(1, 1, 1) * 0.7f : c * 0.04f;
        }
    }
}

sealed class BeatFlashEffect : Effect
{
    public override string Name => "Beat Flash";
    public override string Category => "Reactive";
    public override bool NeedsAudio => true;
    double _prev, _env, _hue;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double bass = f.Audio.Bass;
        if (bass > 0.55 && bass - _prev > 0.18) { _env = 1; _hue = Frac(_hue + 0.23 + f.Rng.NextDouble() * 0.2); } // new beat
        _prev = bass;
        _env = Math.Max(0, _env - f.Dt * 2.2);
        var c = Rgb.Hsv(_hue) * (float)(0.04 + 0.96 * _env * _env);
        for (int i = 0; i < o.Length; i++) o[i] = c;
    }
}
