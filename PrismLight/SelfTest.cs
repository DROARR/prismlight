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

    /// <summary>`PrismLight.exe --hue-zone-test` (run while PrismLight is closed): drives a real engine against the real
    /// bridge through a series of Hue-room moves between zones, the way the Philips Hue tab makes them, and after each
    /// step checks the engine is still sending. Nothing is saved. Results go to hue-zone-test.txt.</summary>
    public static int HueZoneTest()
    {
        var outFile = Path.Combine(AppContext.BaseDirectory, "hue-zone-test.txt");
        Diag.PathOverride = Path.Combine(AppContext.BaseDirectory, "hue-zone-test.log");
        File.Delete(Diag.PathOverride);
        var lines = new List<string>();
        void Say(string m) { lines.Add($"{DateTime.Now:HH:mm:ss} {m}"); File.WriteAllLines(outFile, lines); }
        var s = Settings.Load();
        if (s.HueAppKey == "" || s.Sections.Count < 2) { Say("needs a paired bridge and two zones"); return 1; }
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        System.Text.Json.Nodes.JsonObject? Lights() =>
            System.Text.Json.Nodes.JsonNode.Parse(http.GetStringAsync($"http://{s.HueBridgeIp}/api/{s.HueAppKey}/lights").Result) as System.Text.Json.Nodes.JsonObject;
        string Look(System.Text.Json.Nodes.JsonObject o, string id) => o[id]?["state"]?.ToJsonString() ?? "";

        var pc = s.Sections[0]; var outside = s.Sections[1];
        string[] args = Environment.GetCommandLineArgs();
        // `--pc-room ID`: start with that Hue room as the PC zone's only Hue room (e.g. an entertainment area that streams)
        if (args.SkipWhile(x => x != "--pc-room").Skip(1).FirstOrDefault() is { } pcRoom)
        {
            foreach (var k in pc.Devices.Where(d => d.StartsWith("hue:", StringComparison.Ordinal)).ToList()) { pc.Devices.Remove(k); s.HueGroups.Remove(k[4..]); }
            pc.Devices.Add("hue:" + pcRoom); if (!s.HueGroups.Contains(pcRoom)) s.HueGroups.Add(pcRoom);
            s.DeviceOrder.Remove("hue:" + pcRoom); s.DeviceOrder.Insert(0, "hue:" + pcRoom);
        }
        using var engine = new Engine(s);
        string a = args.SkipWhile(x => x != "--hue-zone-test").Skip(1).FirstOrDefault() ?? "200";   // the room to move around
        string home = pc.Devices.FirstOrDefault(d => d.StartsWith("hue:", StringComparison.Ordinal)) ?? "";
        void Move(string key, int zone) // the Philips Hue tab's tick: zone 0 = untick
        {
            string id = key[4..];
            foreach (var z in s.Sections) z.Devices.Remove(key);
            if (zone == 0) s.HueGroups.Remove(id);
            else { if (!s.HueGroups.Contains(id)) s.HueGroups.Add(id); s.Sections[zone - 1].Devices.Add(key); }
            engine.Apply(s);
        }
        int Check(string step)
        {
            Thread.Sleep(8000);
            var before = Lights(); Thread.Sleep(8000); var after = Lights();
            var outsideIds = engine.HueCatalog.Where(g => outside.Devices.Contains(g.Key)).SelectMany(g => g.Lights).Distinct().ToList();
            int moved = outsideIds.Count(id => Look(before!, id) != Look(after!, id) && after![id]?["state"]?["reachable"]?.GetValue<bool>() != false);
            int reachable = outsideIds.Count(id => after![id]?["state"]?["reachable"]?.GetValue<bool>() != false);
            Say($"{step,-40} outside lights changing: {moved}/{reachable}   {engine.Describe()}");
            return moved;
        }
        Say($"start: PC={string.Join(",", pc.Devices.Where(d => d.StartsWith("hue:")))} Outside={string.Join(",", outside.Devices)} groups={string.Join(",", s.HueGroups)}; moving hue:{a}");
        Check("baseline");
        string key = "hue:" + a;
        Move(key, 2); Check($"tick {key} into Outside");
        Move(key, 0); Check($"untick {key}");
        if (home != "" && home != key) { Move(home, 0); Check($"untick {home} from PC"); Move(home, 1); Check($"tick {home} back into PC"); }
        Move(key, 1); Check($"tick {key} into PC");
        Move(key, 2); Check($"tick {key} into Outside again");
        Move(key, 0); Check($"untick {key} again");
        Say("done");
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

    /// <summary>Demo PC plus two simulated Hue groups at the end of the chain: a 3-lamp entertainment area
    /// (with left/centre/right positions) and a 16-light zone.</summary>
    static LedInfo[] TestRig(bool repeat)
    {
        var pc = Engine.DemoRig().ToList();
        int n = pc.Max(l => l.Order) + 3;
        var leds = pc.Select(l => l with { DeviceCount = n, Pos = (l.Order + l.X) / n }).ToList();
        double[] desk = { 0, 0.485, 1 };
        foreach (var x in desk) leds.Add(new LedInfo(HueDesk, n - 2, n, (n - 2 + x) / n, x, 0.5, false));
        for (int k = 0; k < 16; k++) { double x = k / 15.0; leds.Add(new LedInfo(HueZone, n - 1, n, (n - 1 + x) / n, x, 0.5, false)); }
        return repeat ? leds.Select(l => l with { Pos = l.X }).ToArray() : leds.ToArray();
    }
    const int HueDesk = -1000, HueZone = -1001;

    /// <summary>`--scenes-preview`: draws every scene on the demo PC (one row per device, keyboard as a grid) to scenes.png.</summary>
    public static int ScenesPreview()
    {
        var leds = TestRig(false);
        var names = EffectRegistry.All.Where(e => e.Category is "Scenes" or "Holidays").Select(e => e.Name).ToList();
        const int W = 260, H = 150, Cols = 4;
        using var bmp = new Bitmap(W * Cols, H * ((names.Count + Cols - 1) / Cols));
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(14, 14, 18));
        using var font = new Font("Segoe UI", 9f, FontStyle.Bold);
        for (int n = 0; n < names.Count; n++)
        {
            var fx = EffectRegistry.Create(names[n]); fx.Reset(leds);
            var o = new Rgb[leds.Length];
            var f = new Frame { Rng = new Random(3) };
            for (int k = 0; k < 300; k++) { f.Dt = 1 / 30.0; f.T += f.Dt; fx.Render(f, leds, o); }
            int ox = (n % Cols) * W, oy = (n / Cols) * H;
            g.DrawString(names[n], font, Brushes.White, ox + 6, oy + 3);
            var rows = leds.Select((l, i) => (l, i)).GroupBy(x => x.l.Order).OrderBy(x => x.Key).ToList();
            float y = oy + 22;
            foreach (var row in rows)
            {
                var items = row.ToList();
                bool matrix = items[0].l.IsMatrix;
                float rh = matrix ? 30 : 9;
                foreach (var (l, i) in items)
                {
                    var c = o[i];
                    using var br = new SolidBrush(Color.FromArgb((int)(Math.Clamp(c.R, 0, 1) * 255), (int)(Math.Clamp(c.G, 0, 1) * 255), (int)(Math.Clamp(c.B, 0, 1) * 255)));
                    if (matrix) g.FillRectangle(br, ox + 6 + (float)l.X * (W - 22), y + (float)l.Y * (rh - 5), (W - 12) / 18f - 1, rh / 6f - 1);
                    else g.FillRectangle(br, ox + 6 + (float)l.X * (W - 12 - (W - 12f) / items.Count), y, Math.Max(2, (W - 12f) / items.Count - 1), rh - 2);
                }
                y += rh;
            }
        }
        bmp.Save(Path.Combine(AppContext.BaseDirectory, "scenes.png"));
        return 0;
    }

    public static int Run()
    {
        var report = new List<string> { "effect                              mode    PC bright  motion   ms/frame | Hue: lit%  colours  red+blue" };
        int failures = 0;
        foreach (var (name, _) in EffectRegistry.All)
            foreach (bool repeat in new[] { false, true })
            {
                var leds = TestRig(repeat);
                var fx = EffectRegistry.Create(name);
                fx.Reset(leds);
                var o = new Rgb[leds.Length];
                var f = new Frame { C1 = Rgb.FromArgb(unchecked((int)0xFF00B4FF)), C2 = Rgb.FromArgb(unchecked((int)0xFFFF2BD6)), Cpu = 0.6, Rng = new Random(7) };
                f.Screen = Enumerable.Range(0, ScreenSampler.Columns).Select(i => Rgb.Hsv(i / 12.0)).ToArray();
                double sum = 0, change = 0; bool bad = false; var prev = new Rgb[o.Length];
                int hueFrames = 0, hueLitFrames = 0; var hues = new HashSet<int>(); bool sawRed = false, sawBlue = false;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    for (int frame = 0; frame < 600; frame++) // 20 s at 30 fps
                    {
                        f.Dt = 1 / 30.0; f.T += f.Dt;
                        // fake music: a beat twice a second plus moving bands
                        double beat = Math.Exp(-((f.T * 2) % 1) * 6);
                        f.Audio = new AudioSnapshot { Bands = Enumerable.Range(0, 16).Select(i => 0.5 + 0.5 * Math.Sin(i + f.T * 3)).ToArray(), Bass = beat, Level = 0.3 + 0.5 * beat };
                        fx.Render(f, leds, o);
                        bool hueLit = false;
                        for (int i = 0; i < o.Length; i++)
                        {
                            var c = o[i];
                            if (float.IsNaN(c.R) || float.IsNaN(c.G) || float.IsNaN(c.B)) bad = true;
                            sum += c.R + c.G + c.B;
                            change += Math.Abs(c.R - prev[i].R) + Math.Abs(c.G - prev[i].G) + Math.Abs(c.B - prev[i].B);
                            if (leds[i].Device is HueDesk or HueZone)
                            {
                                float mx = Math.Max(c.R, Math.Max(c.G, c.B));
                                if (mx > 0.08f)
                                {
                                    hueLit = true;
                                    hues.Add(HueBucket(c));
                                    if (c.R > 0.6f && c.G < 0.2f && c.B < 0.2f) sawRed = true;
                                    if (c.B > 0.6f && c.R < 0.2f) sawBlue = true;
                                }
                            }
                        }
                        hueFrames++; if (hueLit) hueLitFrames++;
                        Array.Copy(o, prev, o.Length);
                    }
                }
                catch (Exception ex) { report.Add($"FAIL  {name}: {ex.GetType().Name} {ex.Message}"); failures++; continue; }
                double ms = sw.Elapsed.TotalMilliseconds / 600;
                int litPct = 100 * hueLitFrames / hueFrames;
                var problems = new List<string>();
                if (bad) problems.Add("NaN");
                if (sum == 0 && name != "Off") problems.Add("all black");
                // every effect must reach the Hue lights when repeated per device (Off excepted)
                if (repeat && name != "Off" && litPct == 0) problems.Add("never reaches Hue");
                if (name == "Police" && !(sawRed && sawBlue)) problems.Add("Hue missing red or blue");
                if (problems.Count > 0) failures++;
                report.Add($"{(problems.Count > 0 ? "FAIL" : "ok  ")}  {name,-32} {(repeat ? "repeat" : "flow  ")}  {sum / 600 / o.Length / 3,5:0.00}  {change / 600 / o.Length,7:0.000}  {ms,7:0.000}  | {litPct,4}%  {hues.Count,6}  {(sawRed && sawBlue ? "yes" : "-"),6}  {string.Join(", ", problems)}");
            }
        report.Add(failures == 0 ? "ALL PASSED" : failures + " FAILED");
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "selftest.txt"), report);
        return failures;
    }

    static int HueBucket(Rgb c)
    {
        float max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        if (max - min < 0.15f * max) return -1; // white/grey
        double h = max == c.R ? (c.G - c.B) / (max - min) : max == c.G ? 2 + (c.B - c.R) / (max - min) : 4 + (c.R - c.G) / (max - min);
        return (int)Math.Floor(((h / 6 + 1) % 1) * 12); // 12 hue buckets
    }
}
