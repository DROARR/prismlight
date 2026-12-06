namespace PrismLight;

// Holiday effects. Designed to also look right on Hue rooms/zones that only get ~1 update per light every second or
// two (e.g. outdoor lights): changes are slow crossfades and per-light variation, never rely on fast chases.

static class Holidays
{
    static Rgb C(int hex) => new(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f);
    public static readonly Rgb Orange = C(0xFF5A00), Purple = C(0x7A00FF), Slime = C(0x39FF14), Red = C(0xFF0000),
        Green = C(0x00D02A), Gold = C(0xFFB000), WarmWhite = C(0xFFD7A0), Ice = C(0x8FC2FF), Blue = C(0x0033FF), Pink = C(0xFF1493);

    public static readonly (string Name, SceneStyle Style)[] Scenes =
    {
        ("Halloween", new SceneStyle(
            new[] { C(0xFF5A00), C(0x6A00D8), C(0xFF7A00), C(0x8B00FF), C(0xE04A00) },
            Drift: 0.05, Scale: 2.4, Shimmer: 0.18,
            Accents: new[] { C(0x39FF14), C(0xB3FF00) }, AccentRate: 0.035, AccentLife: 2.2)), // toxic-green glows
        ("Winter Wonderland", new SceneStyle(
            new[] { C(0x1E50FF), C(0x4F86F7), C(0x2A6BFF), C(0x7FB2F5) },
            Drift: 0.03, Sky: new[] { C(0xA6CBFF), C(0x8FB8F5) }, SkyAmount: 0.45,
            Accents: new[] { C(0xFFFFFF), C(0xDDEBFF) }, AccentRate: 0.05, AccentLife: 2.5)), // drifting snowflakes
        ("St. Patrick's", new SceneStyle(
            new[] { C(0x009A44), C(0x00C853), C(0x007A33), C(0x2EDB4E) },
            Drift: 0.04, Accents: new[] { C(0xFFC400), C(0xFFE066) }, AccentRate: 0.045, AccentLife: 1.8)), // gold
        ("New Year's", new SceneStyle(
            new[] { C(0xFFB000), C(0xFFC94D), C(0xE69500), C(0xFFD700) },
            Drift: 0.05, Floor: 0.15,
            Accents: new[] { C(0xFFFFFF), C(0xFFF2C2), C(0xC0C0FF) }, AccentRate: 0.09, AccentLife: 0.7, AccentSoft: false)), // champagne sparkle
    };
}

/// <summary>Spooky: a dim ghostly purple/green glow, bulbs that flicker and fail, and the odd lightning flash.</summary>
sealed class HauntedHouseEffect : Effect
{
    public override string Name => "Haunted House";
    public override string Category => "Holidays";
    double _flashAt = 3;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        if (f.T > _flashAt + 0.5) _flashAt = f.T + 4 + f.Rng.NextDouble() * 6;
        double fa = f.T - _flashAt;
        float flash = fa >= 0 && fa < 0.4 ? (float)(Math.Exp(-fa * 12) + (fa > 0.15 ? Math.Exp(-(fa - 0.15) * 14) : 0)) : 0;
        for (int i = 0; i < o.Length; i++)
        {
            double ghost = Noise.Get(l[i].Pos * 2 + f.T * 0.08, l[i].Order * 0.9 + 4);
            // patches of eerie purple or ghostly green, never blended (a blend turns muddy grey);
            // the boundary between them fades into shadow
            double edge = Math.Min(1, Math.Abs(ghost - 0.5) * 8);
            var c = (ghost < 0.5 ? new Rgb(0.42f, 0f, 0.85f) : new Rgb(0.08f, 0.75f, 0.22f)) * (float)(0.15 + 0.6 * edge);
            // a few "dying bulbs" stutter on and off
            if (Hash(i, l[i].Order) > 0.82 && Noise.Get(f.T * 4 + i * 13.7, 1.3) < 0.35) c = c * 0.08f;
            o[i] = c + new Rgb(0.85f, 0.85f, 1f) * Math.Min(1f, flash);
        }
    }
}

/// <summary>Every light is its own jack-o'-lantern: warm orange, each flickering on its own.</summary>
sealed class PumpkinPatchEffect : Effect
{
    public override string Name => "Pumpkin Patch";
    public override string Category => "Holidays";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var deep = new Rgb(0.9f, 0.22f, 0f); var bright = new Rgb(1f, 0.5f, 0.05f);
        for (int i = 0; i < o.Length; i++)
        {
            double n = Noise.Get(f.T * 3 + i * 7.31, l[i].Order * 3.3);
            o[i] = Rgb.Lerp(deep, bright, (float)n) * (float)(0.45 + 0.55 * n);
        }
    }
}

/// <summary>Multicolour Christmas string, like classic C9 bulbs on an 8-function controller: seven bulb colours
/// (neighbours never match) cycling through Steady, Chase, Glow, Sparkle and Twinkle programs. Every colour change
/// dims first, so there's never a muddy in-between colour and it stays smooth on slow-updating outdoor Hue lights.</summary>
sealed class ChristmasEffect : Effect
{
    public override string Name => "Christmas";
    public override string Category => "Holidays";
    static Rgb C(int hex) => new(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f);
    static readonly Rgb[] Bulbs =
    {
        C(0xFF0000), C(0x00C020), C(0x0030FF), C(0xFF6A00), C(0xFF0090), C(0xFFC000), // red green blue amber magenta gold
    };
    const double ProgramLength = 25; // seconds per program at normal speed
    float[] _sp = Array.Empty<float>();
    public override void Reset(LedInfo[] leds) => _sp = new float[leds.Length];

    // bulb slot: like a real string, each light / LED takes the next colour in turn; keyboards use blocks of keys
    static int Slot(in LedInfo l, int i) => l.IsMatrix ? (int)(l.X * 12) + (int)(l.Y * 3) * 5 : i;

    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double pt = f.T / ProgramLength;
        int program = (int)Math.Floor(pt) % 5;
        double inProg = Frac(pt) * ProgramLength;
        // dip briefly between programs so the switch is clean
        float edge = (float)Math.Clamp(Math.Min(inProg, ProgramLength - inProg) / 1.2, 0.15, 1);
        float decay = (float)Math.Exp(-f.Dt * 4);
        // every bulb keeps changing colour: one step along the six colours every ~4 s, dimming briefly as it switches
        const double ColourStep = 4.0;
        double cs = f.T / ColourStep;
        int shift = (int)Math.Floor(cs);
        double cf = Frac(cs) * ColourStep;                       // seconds into this colour
        float swapDim = (float)(cf < 0.5 ? 0.25 + 1.5 * cf : 1); // quick dim-up after each change
        for (int i = 0; i < o.Length; i++)
        {
            int colour = (Slot(l[i], i) + shift) % Bulbs.Length; // consecutive bulbs always differ, and every colour appears
            float level = program == 1 ? 1 : swapDim;
            switch (program)
            {
                case 0: // Steady with a gentle twinkle
                    level *= (float)(0.75 + 0.25 * Noise.Get(f.T * 0.9 + i * 3.7, 2.1));
                    break;
                case 1: // Chase: colours step along the string, dimming between steps
                    double step = inProg * 0.45;
                    colour = (colour + (int)Math.Floor(step)) % Bulbs.Length;
                    double fr = Frac(step);
                    level = (float)(fr < 0.2 ? 0.2 + 4 * fr * 0.8 : 1);
                    break;
                case 2: // Glow: whole string breathes
                    level *= (float)(0.25 + 0.75 * (0.5 - 0.5 * Math.Cos(inProg * 0.9)));
                    break;
                case 3: // Sparkle: bulbs flash bright in their own colour now and then
                    if (f.Rng.NextDouble() < f.Dt * 0.35) _sp[i] = 1;
                    break;
                case 4: // Twinkle: bulbs fade out and back in, each on its own rhythm
                    double tw = Noise.Get(inProg * 0.7 + i * 5.3, 7.7);
                    level *= (float)Math.Clamp((tw - 0.25) * 2.2, 0.05, 1);
                    break;
            }
            _sp[i] *= decay;
            var c = Bulbs[colour] * (level * edge);
            // sparkle = the bulb flaring to full brightness with just a hint of white, so colour stays dominant
            var flare = Rgb.Lerp(Bulbs[colour], new Rgb(1, 1, 1), 0.2f);
            o[i] = _sp[i] > 0.02f ? Rgb.Lerp(c, flare, Math.Min(1, _sp[i] * 1.2f)) : c;
        }
    }
}

/// <summary>Red and green: lights alternate and slowly swap, with gold and warm-white twinkles.</summary>
sealed class ChristmasRedGreenEffect : Effect
{
    public override string Name => "Christmas Red & Green";
    public override string Category => "Holidays";
    float[] _tw = Array.Empty<float>(); bool[] _gold = Array.Empty<bool>();
    public override void Reset(LedInfo[] leds) { _tw = new float[leds.Length]; _gold = new bool[leds.Length]; }
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        // slow swap that also looks smooth on outdoor Hue lights: dim down, change colour while dim, brighten up
        // (a straight red→green crossfade passes through a muddy brown)
        double s = 0.5 - 0.5 * Math.Cos(f.T * 0.35);
        double swap = s < 0.5 ? 0 : 1;
        float level = (float)(0.2 + 0.8 * Math.Sqrt(Math.Abs(s - 0.5) * 2));
        float decay = (float)Math.Exp(-f.Dt * 1.2);
        for (int i = 0; i < o.Length; i++)
        {
            // alternate by light; on dense LED strips alternate in short runs so the pattern stays readable
            int slot = l[i].IsMatrix ? (int)(l[i].X * 18) + (int)(l[i].Y * 6) : (int)Math.Floor(l[i].Pos * 40) + l[i].Order;
            bool red = slot % 2 == 0;
            var c = (red == (swap == 0) ? Holidays.Red : Holidays.Green) * level;
            _tw[i] *= decay;
            if (f.Rng.NextDouble() < f.Dt * 0.08) { _tw[i] = 1; _gold[i] = f.Rng.Next(2) == 0; }
            o[i] = Rgb.Lerp(c, _gold[i] ? Holidays.Gold : Holidays.WarmWhite, (float)Math.Sin(Math.Min(1, _tw[i]) * Math.PI / 2) * _tw[i]);
        }
    }
}

/// <summary>Red and white candy-cane stripes that slowly turn.</summary>
sealed class CandyCaneEffect : Effect
{
    public override string Name => "Candy Cane";
    public override string Category => "Holidays";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var white = new Rgb(1f, 0.85f, 0.85f);
        for (int i = 0; i < o.Length; i++)
        {
            double p = P(f, l[i]) * 8 + l[i].Y * 1.5 - f.T * 0.25;
            double s = 0.5 + 0.5 * Math.Sin(p * Math.PI * 2);
            s = Math.Clamp((s - 0.5) * 3 + 0.5, 0, 1); // crisp-ish stripes with a soft edge
            o[i] = Rgb.Lerp(Holidays.Red, white, (float)s);
        }
    }
}

/// <summary>Red, white and blue waving like a flag, with bursts of fireworks.</summary>
sealed class FourthOfJulyEffect : Effect
{
    public override string Name => "Fourth of July";
    public override string Category => "Holidays";
    readonly List<(double c, double born, Rgb col)> _bursts = new();
    double _next = 1;
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        if (f.T > _next)
        {
            var cols = new[] { Holidays.Red, new Rgb(1, 1, 1), Holidays.Blue };
            _bursts.Add((f.Rng.NextDouble(), f.T, cols[f.Rng.Next(3)]));
            _next = f.T + 1 + f.Rng.NextDouble() * 2;
        }
        _bursts.RemoveAll(b => f.T - b.born > 1.8);
        var white = new Rgb(0.9f, 0.9f, 1f);
        for (int i = 0; i < o.Length; i++)
        {
            double w = Frac(P(f, l[i]) * 1.5 + Math.Sin(f.T * 0.6 + l[i].Pos * 6) * 0.08 - f.T * 0.05) * 3;
            var c = w < 1 ? Holidays.Red : w < 2 ? white * 0.8f : Holidays.Blue;
            foreach (var b in _bursts)
            {
                double age = f.T - b.born;
                if (Math.Abs(l[i].Pos - b.c) < 0.04 + age * 0.15) c = Rgb.Lerp(c, b.col, (float)Math.Pow(1 - age / 1.8, 2));
            }
            o[i] = c;
        }
    }
}

/// <summary>Valentine's: drifting pinks and reds with a soft heartbeat.</summary>
sealed class ValentinesEffect : Effect
{
    public override string Name => "Valentine's";
    public override string Category => "Holidays";
    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        double ph = Frac(f.T * 0.7);
        static double Pulse(double p, double c) => Math.Exp(-Math.Pow((p - c) / 0.06, 2));
        float beat = (float)(0.75 + 0.25 * Math.Min(1, Pulse(ph, 0.1) + 0.7 * Pulse(ph, 0.3)));
        for (int i = 0; i < o.Length; i++)
        {
            double n = Noise.Get(l[i].Pos * 2.5 + f.T * 0.06, l[i].Order * 0.8);
            o[i] = Rgb.Lerp(Holidays.Pink, new Rgb(1f, 0f, 0.15f), (float)n) * beat;
        }
    }
}
