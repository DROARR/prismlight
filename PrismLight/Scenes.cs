namespace PrismLight;

/// <summary>Look of a nature-inspired scene: a slowly drifting palette, optional sky/ground layering, and accents.</summary>
public sealed record SceneStyle(
    Rgb[] Palette,             // main colours, blended by slow noise
    double Drift = 0.05,       // how fast the colour field moves
    double Scale = 2.2,        // how large the colour patches are (higher = smaller patches)
    Rgb[]? Sky = null,         // optional colours for the top of keyboards / high Hue lamps
    double SkyAmount = 0.0,    // 0..1: how strongly height decides sky vs palette
    Rgb[]? Accents = null,     // fireflies, glints, flowers, stars…
    double AccentRate = 0.0,   // new accents per LED per second
    double AccentLife = 1.5,   // seconds an accent glows
    bool AccentSoft = true,    // soft fade in/out (fireflies) vs sharp glint (snow sparkle)
    double Shimmer = 0.0,      // fast subtle brightness ripple (water, heat)
    double Floor = 0.12);      // minimum brightness so nothing looks switched off

/// <summary>A scene: tuned to look calm and pretty on PC hardware and Hue lights alike.</summary>
sealed class SceneEffect : Effect
{
    readonly string _name, _category;
    readonly SceneStyle _s;
    float[] _acc = Array.Empty<float>(), _accAge = Array.Empty<float>();
    int[] _accColor = Array.Empty<int>();

    public SceneEffect(string name, SceneStyle style, string category = "Scenes") { _name = name; _s = style; _category = category; }
    public override string Name => _name;
    public override string Category => _category;

    public override void Reset(LedInfo[] leds)
    {
        _acc = new float[leds.Length]; _accAge = new float[leds.Length]; _accColor = new int[leds.Length];
    }

    public override void Render(Frame f, LedInfo[] l, Rgb[] o)
    {
        var s = _s;
        double t = f.T;
        for (int i = 0; i < o.Length; i++)
        {
            var li = l[i];
            // 1) drifting colour field — two noise octaves so it never looks like a plain gradient
            double nx = li.Pos * s.Scale + li.X * 0.35, ny = li.Y * 1.3 + li.Order * 0.71;
            double n = 0.65 * Noise.Get(nx + t * s.Drift, ny + t * s.Drift * 0.6)
                     + 0.35 * Noise.Get(nx * 2.3 - t * s.Drift * 1.7, ny * 2.1 + 5.3);
            var c = Palette(Math.Clamp(n * 1.25 - 0.12, 0, 0.999) * (1 - 1.0 / s.Palette.Length), s.Palette);

            // 2) sky above / ground below (keyboards: real rows; Hue entertainment lamps: real height)
            if (s.Sky != null && s.SkyAmount > 0)
            {
                // 1 = top row / high lamp. Devices without height (fans, strips, RAM) get drifting patches instead.
                bool hasHeight = li.IsMatrix || Math.Abs(li.Y - 0.5) > 0.001;
                double height = hasHeight ? 1 - li.Y
                    : s.SkyAmount * 0.45 + 0.6 * Noise.Get(li.Pos * 1.6 + t * s.Drift * 0.5, 9.1 + li.Order * 0.37); // sky-heavy scenes show more sky
                // SkyAmount 0.8 ≈ upper ~half is sky; 0.35 ≈ only the very top catches it
                double k = Math.Clamp((height - (1 - s.SkyAmount * 0.75)) * 3, 0, 1);
                var sky = Palette(Frac(n * 0.5 + t * s.Drift * 0.3) * (1 - 1.0 / s.Sky.Length), s.Sky);
                c = Rgb.Lerp(c, sky, (float)k);
            }

            // 3) shimmer (water / heat haze)
            if (s.Shimmer > 0)
                c = c * (float)(1 - s.Shimmer + s.Shimmer * 2 * Noise.Get(li.Pos * 14 + t * 1.4, li.Y * 6 + t * 0.9));

            // keep everything gently lit
            float mx = Math.Max(c.R, Math.Max(c.G, c.B));
            if (mx < s.Floor && mx > 0) c = c * (float)(s.Floor / mx);

            // 4) accents
            if (s.Accents is { Length: > 0 } acc)
            {
                if (_acc[i] <= 0 && f.Rng.NextDouble() < s.AccentRate * f.Dt)
                { _acc[i] = 1; _accAge[i] = 0; _accColor[i] = f.Rng.Next(acc.Length); }
                if (_acc[i] > 0)
                {
                    _accAge[i] += (float)f.Dt;
                    double a = _accAge[i] / s.AccentLife;
                    if (a >= 1) _acc[i] = 0;
                    else
                    {
                        float k = (float)(s.AccentSoft ? Math.Sin(a * Math.PI) : Math.Exp(-a * 5));
                        c = Rgb.Lerp(c, acc[_accColor[i]], k);
                    }
                }
            }
            o[i] = c;
        }
    }
}

public static class Scenes
{
    static Rgb C(int hex) => new(((hex >> 16) & 255) / 255f, ((hex >> 8) & 255) / 255f, (hex & 255) / 255f);

    public static readonly (string Name, SceneStyle Style)[] All =
    {
        ("Forest", new SceneStyle(
            new[] { C(0x00A03C), C(0x12C23A), C(0x00803A), C(0x2EDB4E), C(0x0B7A2A) },  // rich, saturated greens
            Drift: 0.04, Sky: new[] { C(0x7CFF4F), C(0xB8FF6A) }, SkyAmount: 0.25,      // fresh lime sunlight through the canopy
            Accents: new[] { C(0xFFE066), C(0xE8FF8A) }, AccentRate: 0.03, AccentLife: 2.5)), // fireflies

        ("Jungle", new SceneStyle(
            new[] { C(0x00A86B), C(0x2ECC71), C(0x0E7C61), C(0x7FFF00), C(0x01796F) },
            Drift: 0.06, Scale: 3.0,
            Accents: new[] { C(0xFF2E88), C(0xFF7F11), C(0xFFD000), C(0xB517FF) }, AccentRate: 0.035, AccentLife: 3.5)), // tropical blooms

        ("Snowcap Mountains", new SceneStyle(
            new[] { C(0x2E4A8A), C(0x3D63A8), C(0x5B7DB1), C(0x35558C) },              // blue slate rock and shadow
            // ice-blue snow on the peaks — kept clearly blue, because Hue bulbs render pale blue as plain white
            Drift: 0.03, Sky: new[] { C(0x9EC9FF), C(0x7FB2F5), C(0xB3D4FF) }, SkyAmount: 0.45,
            Accents: new[] { C(0xFFFFFF), C(0xCFF4FF) }, AccentRate: 0.05, AccentLife: 0.6, AccentSoft: false, Floor: 0.15)), // glints

        ("Sunset Beach", new SceneStyle(
            new[] { C(0x00A8B5), C(0x0077B6), C(0x00B4D8), C(0x48CAE4) },              // sea
            // dramatic sky: hot pinks and deep oranges, taking up most of the scene
            // (pinks carry extra blue: PC LEDs are red-heavy and otherwise turn pink into orange)
            Drift: 0.05, Sky: new[] { C(0xFF4500), C(0xFF1493), C(0xFF2FA0), C(0xFF6A00), C(0xFF0A8C) }, SkyAmount: 1.0,
            Shimmer: 0.15)),

        ("Golden Hour", new SceneStyle(
            new[] { C(0xFF9E00), C(0xFFB700), C(0xFF7B00), C(0xFFD27F), C(0xE85D04) },
            Drift: 0.035, Scale: 1.8)),

        ("Coral Reef", new SceneStyle(
            new[] { C(0x00C2C7), C(0x00E5D4), C(0x0096C7), C(0x48E5C2) },
            Drift: 0.07, Scale: 2.8, Shimmer: 0.2,
            Accents: new[] { C(0xFF6F61), C(0xFF8FAB), C(0xFFC145) }, AccentRate: 0.04, AccentLife: 3.0)), // coral & fish

        ("Arctic Night", new SceneStyle(
            new[] { C(0x0B1D51), C(0x00F5A0), C(0x1B3B6F), C(0x7B2FF7), C(0x00C9A7) },  // aurora over deep blue
            Drift: 0.05, Scale: 1.6,
            Accents: new[] { C(0xFFFFFF) }, AccentRate: 0.03, AccentLife: 1.2, AccentSoft: false)), // stars

        ("Cherry Blossom", new SceneStyle(
            new[] { C(0xFFB7C5), C(0xFF8FAB), C(0xFFD1DC), C(0xF06292) },
            Drift: 0.035, Sky: new[] { C(0xFFFFFF), C(0xFFE4EC) }, SkyAmount: 0.3,
            Accents: new[] { C(0xFFFFFF), C(0xA8E6A1) }, AccentRate: 0.04, AccentLife: 2.2)), // drifting petals, new leaves

        ("Autumn Woods", new SceneStyle(
            new[] { C(0xD2691E), C(0xB22222), C(0xFF8C00), C(0xDAA520), C(0x8B2500) },
            Drift: 0.04, Scale: 2.6,
            Accents: new[] { C(0xFFD700), C(0xFF4500) }, AccentRate: 0.03, AccentLife: 2.0)), // falling leaves

        ("Desert Dunes", new SceneStyle(
            new[] { C(0xE2A76F), C(0xC1440E), C(0xF4C095), C(0xD2691E) },
            Drift: 0.025, Scale: 1.5, Sky: new[] { C(0x7B4B94), C(0xF28482) }, SkyAmount: 0.45, Shimmer: 0.1)), // dusk sky, heat haze

        ("Lavender Fields", new SceneStyle(
            new[] { C(0x9F7AEA), C(0xB794F4), C(0x805AD5), C(0xD6BCFA) },
            Drift: 0.04, Sky: new[] { C(0x87CEEB), C(0xFFE5B4) }, SkyAmount: 0.4,
            Accents: new[] { C(0x9AE6B4) }, AccentRate: 0.02, AccentLife: 2.5)),

        ("Spring Meadow", new SceneStyle(
            new[] { C(0x7CB518), C(0x5C8001), C(0xA7C957), C(0x6A994E) },
            Drift: 0.045, Sky: new[] { C(0x8ECAE6), C(0xBDE0FE) }, SkyAmount: 0.5,
            Accents: new[] { C(0xFFD60A), C(0xFFFFFF), C(0xFF70A6) }, AccentRate: 0.05, AccentLife: 2.5)), // wildflowers

        ("Volcano", new SceneStyle(
            new[] { C(0x3A0000), C(0x8B0000), C(0xFF4500), C(0x5C0A0A), C(0xFF8C00) },
            Drift: 0.06, Scale: 2.4, Shimmer: 0.25, Floor: 0.1,
            Accents: new[] { C(0xFFD000), C(0xFF6A00) }, AccentRate: 0.04, AccentLife: 0.9, AccentSoft: false)), // embers

        ("Galaxy", new SceneStyle(
            new[] { C(0x14072E), C(0x5A189A), C(0x240046), C(0x9D4EDD), C(0x3C096C), C(0xE0AAFF) },
            Drift: 0.03, Scale: 1.7, Floor: 0.08,
            Accents: new[] { C(0xFFFFFF), C(0xBDE0FE) }, AccentRate: 0.05, AccentLife: 1.4, AccentSoft: false)), // stars

        ("Ice Cave", new SceneStyle(
            new[] { C(0x00B4D8), C(0x90E0EF), C(0x0077B6), C(0xCAF0F8) },
            Drift: 0.03, Scale: 2.0, Shimmer: 0.18,
            Accents: new[] { C(0xFFFFFF) }, AccentRate: 0.04, AccentLife: 0.8, AccentSoft: false)),

        ("Neon City", new SceneStyle(
            new[] { C(0x3C096C), C(0x5A189A), C(0x240046), C(0x7B2CBF) },
            Drift: 0.04, Floor: 0.2,
            Accents: new[] { C(0xFF00A0), C(0x00F0FF), C(0xFFE600), C(0x7CFF00) }, AccentRate: 0.08, AccentLife: 1.6)), // signs flickering on
    };
}
