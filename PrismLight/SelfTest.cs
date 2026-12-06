namespace PrismLight;

/// <summary>`PrismLight.exe --selftest` renders every effect on the demo rig and reports problems to selftest.txt.</summary>
static class SelfTest
{
    /// <summary>`PrismLight.exe --identify [ledsPerHeader]` sizes empty ARGB headers and lights every zone of
    /// every device in its own solid colour for 60 s, writing the colour→zone key to identify.txt.</summary>
    public static int Identify(int headerLeds)
    {
        var s = Settings.Load();
        var key = new List<string>();
        var palette = new (string name, OpenRGB.NET.Color c)[]
        {
            ("RED", new(255, 0, 0)), ("GREEN", new(0, 255, 0)), ("BLUE", new(0, 0, 255)), ("YELLOW", new(255, 200, 0)),
            ("PURPLE", new(170, 0, 255)), ("CYAN", new(0, 255, 255)), ("WHITE", new(255, 255, 255)), ("ORANGE", new(255, 80, 0)),
            ("PINK", new(255, 0, 120)),
        };
        try
        {
            using var c = new OpenRGB.NET.OpenRgbClient(s.OpenRgbHost, s.OpenRgbPort, "PrismLight (identify)", true, 3000);
            var devs = c.GetAllControllerData();
            foreach (var d in devs.Where(d => d.Type is OpenRGB.NET.DeviceType.Motherboard or OpenRGB.NET.DeviceType.Ledstrip))
                foreach (var z in d.Zones.Where(z => z.LedCount == 0 && z.LedsMax > 0))
                {
                    c.ResizeZone(d.Index, (int)z.Index, (int)Math.Min(headerLeds, z.LedsMax));
                    key.Add($"(sized '{d.Name}' / '{z.Name}' to {Math.Min(headerLeds, z.LedsMax)} LEDs for the test)");
                }
            Thread.Sleep(500);
            devs = c.GetAllControllerData();
            int p = 0;
            foreach (var d in devs.Where(d => d.Type is OpenRGB.NET.DeviceType.Motherboard or OpenRGB.NET.DeviceType.Ledstrip))
            {
                c.SetCustomMode(d.Index);
                foreach (var z in d.Zones.Where(z => z.LedCount > 0))
                {
                    var (name, col) = palette[p++ % palette.Length];
                    c.UpdateZoneLeds(d.Index, (int)z.Index, Enumerable.Repeat(col, (int)z.LedCount).ToArray());
                    key.Add($"{name,-7} = {d.Name} / {z.Name} ({z.LedCount} LEDs)");
                }
            }
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "identify.txt"), key);
            Thread.Sleep(60000);
        }
        catch (Exception ex) { key.Add("Failed: " + ex.Message); File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "identify.txt"), key); return 1; }
        return 0;
    }

    /// <summary>`PrismLight.exe --devices` lists what the OpenRGB server sees (read-only) into devices.txt.</summary>
    public static int ListDevices()
    {
        var s = Settings.Load();
        var lines = new List<string>();
        try
        {
            using var c = new OpenRGB.NET.OpenRgbClient(s.OpenRgbHost, s.OpenRgbPort, "PrismLight (device list)", true, 3000);
            foreach (var d in c.GetAllControllerData())
            {
                lines.Add($"{d.Index}: {d.Name}  [{d.Type}]  vendor={d.Vendor}  leds={d.Leds.Length}  zones={d.Zones.Length}  mode={d.ActiveMode?.Name}  location={d.Location}");
                foreach (var z in d.Zones) lines.Add($"      zone '{z.Name}' {z.LedCount} LEDs{(z.MatrixMap != null ? $" matrix {z.MatrixMap.Width}x{z.MatrixMap.Height}" : "")}");
                var modes = d.Modes.Select(m => m.Name).ToList();
                lines.Add($"      direct/custom mode available: {modes.Any(m => m is "Direct" or "Custom" or "Static")}  ({string.Join(", ", modes.Take(8))})");
            }
            if (lines.Count == 0) lines.Add("Connected, but OpenRGB reports no devices.");
        }
        catch (Exception ex) { lines.Add("Could not connect: " + ex.Message); }
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "devices.txt"), lines);
        return 0;
    }

    public static int Run()
    {
        var leds = Engine.DemoRig().ToArray();
        var report = new List<string>();
        int failures = 0;
        foreach (var (name, _) in EffectRegistry.All)
        {
            var fx = EffectRegistry.Create(name);
            fx.Reset(leds);
            var o = new Rgb[leds.Length];
            var f = new Frame { C1 = Rgb.FromArgb(unchecked((int)0xFF00B4FF)), C2 = Rgb.FromArgb(unchecked((int)0xFFFF2BD6)), Cpu = 0.6 };
            var bands = Enumerable.Range(0, 16).Select(i => 0.5 + 0.5 * Math.Sin(i)).ToArray();
            f.Audio = new AudioSnapshot { Bands = bands, Bass = 0.8, Level = 0.5 };
            f.Screen = Enumerable.Range(0, ScreenSampler.Columns).Select(i => Rgb.Hsv(i / 12.0)).ToArray();
            double sum = 0, change = 0; bool bad = false; Rgb[] prev = new Rgb[o.Length];
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int frame = 0; frame < 300; frame++)
                {
                    f.Dt = 1 / 30.0; f.T += f.Dt;
                    fx.Render(f, leds, o);
                    for (int i = 0; i < o.Length; i++)
                    {
                        var c = o[i];
                        if (float.IsNaN(c.R) || float.IsNaN(c.G) || float.IsNaN(c.B)) bad = true;
                        sum += c.R + c.G + c.B;
                        change += Math.Abs(c.R - prev[i].R) + Math.Abs(c.G - prev[i].G) + Math.Abs(c.B - prev[i].B);
                    }
                    Array.Copy(o, prev, o.Length);
                }
            }
            catch (Exception ex) { report.Add($"FAIL  {name}: {ex.GetType().Name} {ex.Message}"); failures++; continue; }
            double ms = sw.Elapsed.TotalMilliseconds / 300;
            bool dark = sum == 0 && name != "Off";
            if (bad || dark) failures++;
            report.Add($"{(bad || dark ? "FAIL" : "ok  ")}  {name,-34} avg brightness {sum / 300 / o.Length / 3:0.00}  motion {change / 300 / o.Length:0.000}  {ms:0.000} ms/frame{(bad ? "  NaN!" : "")}{(dark ? "  all black!" : "")}");
        }
        report.Add(failures == 0 ? "ALL PASSED" : failures + " FAILED");
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "selftest.txt"), report);
        return failures;
    }
}
