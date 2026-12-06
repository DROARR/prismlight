using System.Diagnostics;
using OpenRGB.NET;
using Color = OpenRGB.NET.Color;

namespace PrismLight;

public sealed record DeviceEntry(string Key, string Name, string Type, int LedCount, int Index);

/// <summary>Runs effects on one background thread and pushes frames to OpenRGB (and optionally Hue).</summary>
public sealed class Engine : IDisposable
{
    volatile Settings _settings;
    volatile bool _layoutDirty = true, _rescan = true;
    readonly Thread _thread;
    volatile bool _stop;

    OpenRgbClient? _client;
    Device[] _devices = Array.Empty<Device>();
    Effect _effect;
    string _effectName;
    LedInfo[] _leds = Array.Empty<LedInfo>();
    Rgb[] _frame = Array.Empty<Rgb>();
    (int deviceIndex, int start, int count)[] _spans = Array.Empty<(int, int, int)>();
    readonly Dictionary<int, Color[]> _lastSent = new();
    int _hueStart, _hueCount;

    readonly AudioAnalyzer _audio = new();
    readonly CpuMonitor _cpu = new();
    readonly ScreenSampler _screen = new();
    readonly HueOutput _hue = new();
    DateTime _nextConnect = DateTime.MinValue;
    bool _launchedOpenRgb;
    // HID LampArray devices (e.g. ROG keyboards on the Omni receiver) drop back to their own "Autonomous" effect when
    // Windows Dynamic Lighting or the device itself resets (sleep/wake). We re-assert Direct mode periodically.
    readonly List<(int dev, int direct)> _lampArrays = new();
    DateTime _nextReassert = DateTime.MinValue;

    public event Action? DevicesChanged;
    public string Status { get; private set; } = "Starting…";
    public IReadOnlyList<DeviceEntry> Devices { get; private set; } = Array.Empty<DeviceEntry>();

    /// <summary>Last rendered frame (after brightness) with its layout, for the on-screen preview.</summary>
    public (LedInfo[] leds, Rgb[] colors) Preview { get; private set; } = (Array.Empty<LedInfo>(), Array.Empty<Rgb>());

    public Engine(Settings s)
    {
        _settings = s.Clone();
        _effectName = _settings.Effect;
        _effect = EffectRegistry.Create(_effectName);
        _thread = new Thread(Run) { IsBackground = true, Name = "PrismLight engine", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Apply(Settings s)
    {
        var old = _settings;
        _settings = s.Clone();
        if (!old.DeviceOrder.SequenceEqual(s.DeviceOrder) || !old.DisabledDevices.SequenceEqual(s.DisabledDevices)
            || old.HueEnabled != s.HueEnabled || !old.HueLights.SequenceEqual(s.HueLights) || old.HueAppKey != s.HueAppKey)
            _layoutDirty = true;
        if (old.OpenRgbHost != s.OpenRgbHost || old.OpenRgbPort != s.OpenRgbPort) { Disconnect(); _nextConnect = DateTime.MinValue; }
        if (old.ZoneSizes.Count != s.ZoneSizes.Count || old.ZoneSizes.Any(kv => !s.ZoneSizes.TryGetValue(kv.Key, out var v) || v != kv.Value))
            _rescan = true; // ScanDevices applies the new sizes
    }

    /// <summary>Resizable zones (e.g. motherboard ARGB headers) for the size editor.</summary>
    public IReadOnlyList<(string key, string device, string zone, int count, int max)> ResizableZones { get; private set; }
        = Array.Empty<(string, string, string, int, int)>();

    /// <summary>Applies remembered LED counts to headers/channels. Returns true if anything changed.</summary>
    bool ApplyZoneSizes(Settings s)
    {
        bool changed = false;
        foreach (var d in _devices)
            foreach (var z in d.Zones)
            {
                if (z.LedsMax <= z.LedsMin) continue; // fixed-size zone
                if (!s.ZoneSizes.TryGetValue(Key(d) + "|" + z.Name, out var want)) continue;
                want = (int)Math.Clamp(want, z.LedsMin, z.LedsMax);
                if (want == z.LedCount) continue;
                _client!.ResizeZone(d.Index, (int)z.Index, want);
                changed = true;
            }
        return changed;
    }

    public void Rescan() => _rescan = true;

    void Run()
    {
        var sw = Stopwatch.StartNew();
        double last = 0, phase = 0;
        var frame = new Frame();
        while (!_stop)
        {
            var s = _settings;
            double now = sw.Elapsed.TotalSeconds, dt = Math.Min(0.1, now - last); last = now;
            double speed = Math.Pow(2, (s.Speed - 50) / 20.0);
            phase += dt * speed;

            try
            {
                EnsureConnected(s);
                if (_rescan) ScanDevices(s);
                if (_effectName != s.Effect) { _effectName = s.Effect; _effect = EffectRegistry.Create(s.Effect); _effect.Reset(_leds); }
                if (_layoutDirty) BuildLayout(s);

                // only run the sensors this effect needs
                if (_effect.NeedsAudio) _audio.Start(); else if (_audio.Running) _audio.Stop();
                frame.T = phase; frame.Dt = dt * speed;
                frame.C1 = Rgb.FromArgb(s.Color1); frame.C2 = Rgb.FromArgb(s.Color2); frame.Reverse = s.ReverseDirection;
                frame.Audio = _effect.NeedsAudio ? _audio.Snapshot() : AudioSnapshot.Silent;
                frame.Cpu = _effect.NeedsCpu ? _cpu.Read() : 0;
                frame.Screen = _effect.NeedsScreen ? _screen.Sample() : Array.Empty<Rgb>();

                _effect.Render(frame, _leds, _frame);
                float bright = s.Brightness / 100f;
                var shown = new Rgb[_frame.Length];
                for (int i = 0; i < _frame.Length; i++)
                {
                    var c = _frame[i];
                    shown[i] = new Rgb(Math.Clamp(c.R, 0, 1) * bright, Math.Clamp(c.G, 0, 1) * bright, Math.Clamp(c.B, 0, 1) * bright);
                }
                Preview = (_leds, shown);
                Send(shown);
                ReassertDirect();
                if (_hueCount > 0) _hue.Push(shown.AsSpan(_hueStart, _hueCount));
            }
            catch (Exception ex)
            {
                Status = "OpenRGB connection lost — retrying… (" + ex.Message + ")";
                Disconnect();
            }

            int fps = Math.Clamp(s.Fps, 5, 60);
            double wait = 1.0 / fps - (sw.Elapsed.TotalSeconds - now);
            if (wait > 0) Thread.Sleep(TimeSpan.FromSeconds(wait));
        }
    }

    void EnsureConnected(Settings s)
    {
        if (_client is { Connected: true } || DateTime.UtcNow < _nextConnect) return;
        _nextConnect = DateTime.UtcNow.AddSeconds(3);
        try
        {
            _client = new OpenRgbClient(s.OpenRgbHost, s.OpenRgbPort, "PrismLight", autoConnect: true, timeoutMs: 1500);
            _client.DeviceListUpdated += (_, _) => _rescan = true;
            _rescan = true;
            Status = "Connected to OpenRGB";
        }
        catch
        {
            _client = null;
            if (!_launchedOpenRgb && File.Exists(s.OpenRgbExePath))
            {
                _launchedOpenRgb = true;
                try
                {
                    Process.Start(new ProcessStartInfo(s.OpenRgbExePath, "--server --startminimized")
                    { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized, WorkingDirectory = Path.GetDirectoryName(s.OpenRgbExePath)! });
                    Status = "Starting OpenRGB server…";
                    _nextConnect = DateTime.UtcNow.AddSeconds(6); // it needs a moment to detect hardware
                    return;
                }
                catch { }
            }
            Status = "Waiting for OpenRGB server on " + s.OpenRgbHost + ":" + s.OpenRgbPort + " (is OpenRGB running with the SDK server on?)";
            if (_rescan) ScanDevices(s); // still lets Hue-only setups work
        }
    }

    void Disconnect()
    {
        try { _client?.Dispose(); } catch { }
        _client = null; _devices = Array.Empty<Device>(); _lastSent.Clear(); _layoutDirty = true;
    }

    void ScanDevices(Settings s)
    {
        _rescan = false;
        _devices = _client is { Connected: true } ? _client.GetAllControllerData() : Array.Empty<Device>();
        if (_client is { Connected: true } && ApplyZoneSizes(s))
        {
            Thread.Sleep(200);
            _devices = _client.GetAllControllerData();
            _rescan = false; // our own resize triggers a DeviceListUpdated; already handled
        }
        ResizableZones = _devices.SelectMany(d => d.Zones.Where(z => z.LedsMax > z.LedsMin)
            .Select(z => (Key(d) + "|" + z.Name, d.Name, z.Name, (int)z.LedCount, (int)Math.Min(z.LedsMax, 300)))).ToList();
        Devices = _devices.Select((d, i) => new DeviceEntry(Key(d), d.Name, d.Type.ToString(), d.Leds.Length, i)).ToList();
        _layoutDirty = true;
        _lastSent.Clear();
        DevicesChanged?.Invoke();
    }

    static string Key(Device d) => d.Name + "|" + d.Location;

    void BuildLayout(Settings s)
    {
        _layoutDirty = false;
        _lampArrays.Clear();
        // ordered: user order first, then any newly found devices
        var enabled = _devices.Select((d, i) => (d, i))
            .Where(x => !s.DisabledDevices.Contains(Key(x.d)) && x.d.Leds.Length > 0)
            .OrderBy(x => { int o = s.DeviceOrder.IndexOf(Key(x.d)); return o < 0 ? 1000 + x.i : o; })
            .ToList();

        var hueIds = s.HueEnabled && s.HueAppKey != "" && s.HueBridgeIp != "" ? s.HueLights : new List<string>();
        int groups = enabled.Count + (hueIds.Count > 0 ? 1 : 0);
        var leds = new List<LedInfo>();
        var spans = new List<(int, int, int)>();
        for (int order = 0; order < enabled.Count; order++)
        {
            var (d, idx) = enabled[order];
            int start = leds.Count;
            var xy = LedPositions(d);
            for (int l = 0; l < d.Leds.Length; l++)
            {
                var (x, y, isMatrix) = xy[l];
                leds.Add(new LedInfo(idx, order, groups, (order + x) / Math.Max(1, groups), x, y, isMatrix));
            }
            spans.Add((idx, start, d.Leds.Length));
            if (_client is { Connected: true }) { try { TakeControl(d, idx); } catch { } }
        }
        // Hue lights are treated as one more "device" at the end of the rig
        _hueStart = leds.Count; _hueCount = hueIds.Count;
        for (int h = 0; h < hueIds.Count; h++)
        {
            double x = hueIds.Count == 1 ? 0.5 : (double)h / (hueIds.Count - 1);
            leds.Add(new LedInfo(-1, groups - 1, groups, (groups - 1 + x) / groups, x, 0.5, false));
        }
        if (hueIds.Count > 0) _hue.Configure(s.HueBridgeIp, s.HueAppKey, hueIds); else _hue.Configure("", "", Array.Empty<string>());

        // Nothing connected yet: render a demo rig in the preview only, so effects can be browsed before setup.
        if (leds.Count == 0) leds.AddRange(DemoRig());

        _leds = leds.ToArray();
        _frame = new Rgb[_leds.Length];
        _spans = spans.ToArray();
        _lastSent.Clear();
        _effect.Reset(_leds);
    }

    /// <summary>Puts a device into PrismLight-controlled mode. LampArray devices get an Autonomous→Direct toggle,
    /// because OpenRGB may think it is already in Direct while the device is really running its own effect.</summary>
    void TakeControl(Device d, int idx)
    {
        int direct = Array.FindIndex(d.Modes, m => m.Name == "Direct");
        int auto = Array.FindIndex(d.Modes, m => m.Name == "Autonomous");
        if (direct >= 0 && auto >= 0)
        {
            _client!.UpdateMode(idx, auto);
            Thread.Sleep(100);
            _client.UpdateMode(idx, direct);
            _lampArrays.Add((idx, direct));
        }
        else _client!.SetCustomMode(idx);
        _lastSent.Remove(idx); // force a full frame
    }

    DateTime _nextRefresh = DateTime.MinValue;
    void ReassertDirect()
    {
        if (DateTime.UtcNow >= _nextRefresh) { _nextRefresh = DateTime.UtcNow.AddSeconds(5); _lastSent.Clear(); } // full resend
        if (_lampArrays.Count == 0 || DateTime.UtcNow < _nextReassert || _client is not { Connected: true }) return;
        _nextReassert = DateTime.UtcNow.AddSeconds(15);
        foreach (var (dev, direct) in _lampArrays)
        {
            _client.UpdateMode(dev, direct);
            _lastSent.Remove(dev); // resend colours too, in case the device forgot them
        }
    }

    public static readonly string[] DemoNames = { "Demo · RAM", "Demo · Motherboard", "Demo · GPU", "Demo · AIO pump", "Demo · Case fans", "Demo · Keyboard", "Demo · Mouse" };
    public static IEnumerable<LedInfo> DemoRig()
    {
        int[] counts = { 16, 12, 18, 24, 48, 0, 3 };
        int n = DemoNames.Length;
        for (int d = 0; d < n; d++)
        {
            int dev = -100 - d;
            if (d == 5) // keyboard as a 6×18 matrix
            {
                for (int r = 0; r < 6; r++) for (int c = 0; c < 18; c++)
                    { double x = c / 17.0, y = r / 5.0; yield return new LedInfo(dev, d, n, (d + x) / n, x, y, true); }
                continue;
            }
            for (int i = 0; i < counts[d]; i++)
            { double x = counts[d] == 1 ? 0.5 : (double)i / (counts[d] - 1); yield return new LedInfo(dev, d, n, (d + x) / n, x, 0.5, false); }
        }
    }

    /// <summary>Real X/Y for matrix devices (keyboards); evenly spread along the strip for everything else.</summary>
    static (double x, double y, bool matrix)[] LedPositions(Device d)
    {
        var res = new (double, double, bool)[d.Leds.Length];
        for (int i = 0; i < res.Length; i++) res[i] = (res.Length == 1 ? 0.5 : (double)i / (res.Length - 1), 0.5, false);
        int zoneStart = 0;
        foreach (var z in d.Zones)
        {
            var m = z.MatrixMap;
            if (m != null && m.Width > 0 && m.Height > 0)
            {
                for (int r = 0; r < m.Height; r++)
                    for (int c = 0; c < m.Width; c++)
                    {
                        uint v = m.Matrix[r, c];
                        if (v == uint.MaxValue) continue;
                        int li = zoneStart + (int)v;
                        if (li >= 0 && li < res.Length)
                            res[li] = (m.Width == 1 ? 0.5 : (double)c / (m.Width - 1), m.Height == 1 ? 0.5 : (double)r / (m.Height - 1), true);
                    }
            }
            zoneStart += (int)z.LedCount;
        }
        return res;
    }

    void Send(Rgb[] shown)
    {
        if (_client is not { Connected: true }) return;
        foreach (var (dev, start, count) in _spans)
        {
            bool changed = !_lastSent.TryGetValue(dev, out var prev) || prev.Length != count; // always send the first frame
            prev ??= Array.Empty<Color>();
            var buf = new Color[count];
            for (int i = 0; i < count; i++)
            {
                var c = shown[start + i];
                buf[i] = new Color((byte)(c.R * 255 + 0.5f), (byte)(c.G * 255 + 0.5f), (byte)(c.B * 255 + 0.5f));
                if (!changed && (buf[i].R != prev[i].R || buf[i].G != prev[i].G || buf[i].B != prev[i].B)) changed = true;
            }
            if (!changed) continue;
            _client.UpdateLeds(dev, buf);
            _lastSent[dev] = buf;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(1000);
        _audio.Dispose(); _screen.Dispose(); _hue.Dispose();
        Disconnect();
    }
}
