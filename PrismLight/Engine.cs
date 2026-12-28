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
    LedInfo[] _previewLeds = Array.Empty<LedInfo>(); // real chain layout, for the preview rows

    /// <summary>One independently running effect per section (Main + extras), drawing onto its own LEDs.</summary>
    sealed class SectionRun
    {
        public string EffectName = "";
        public Effect Effect = new OffEffect();
        public double Phase;
        public int[] Map = Array.Empty<int>();          // section LED → global LED index
        public LedInfo[] Leds = Array.Empty<LedInfo>(); // positions re-spread across just this section
        public Rgb[] Out = Array.Empty<Rgb>();
        public readonly Frame Frame = new();
        // schedule state (re-evaluated every 15 s)
        public bool On = true;
        public string? ScheduledEffect;
        public string Status = "";
        public DateTime NextCheck = DateTime.MinValue;
    }
    /// <summary>Per-section status line for the UI, e.g. "Christmas · on until 12:00 AM".</summary>
    public string SectionStatus(int i) { var r = _runs; return i >= 0 && i < r.Count ? r[i].Status : ""; }
    readonly List<SectionRun> _runs = new();
    public int[] LedSection { get; private set; } = Array.Empty<int>(); // global LED → section index, for the preview
    (int deviceIndex, int start, int count)[] _spans = Array.Empty<(int, int, int)>();
    readonly Dictionary<int, Color[]> _lastSent = new();
    // Hue: catalogue of rooms/zones/areas from the bridge, and where each Hue light sits in the frame
    List<HueGroup> _hueCatalog = new();
    int[] _hueRestLeds = Array.Empty<int>(), _hueStreamLeds = Array.Empty<int>();
    readonly HueStreamer _stream = new();
    public IReadOnlyList<HueGroup> HueCatalog => _hueCatalog;
    public string HueStatus => _stream.Status;
    /// <summary>One line describing what the engine and Hue senders are doing, for troubleshooting.</summary>
    public string Describe() => $"frame={(DateTime.UtcNow - _lastFrame).TotalSeconds:0.0}s ago, {_hue.Describe()}, stream: {(_stream.Status == "" ? "off" : _stream.Status)}";
    DateTime _lastFrame, _nextWatchdog;

    readonly AudioAnalyzer _audio = new();
    readonly CpuMonitor _cpu = new();
    readonly ScreenSampler _screen = new();
    readonly HueOutput _hue = new();
    readonly OrgbIo _io = new(); // every OpenRGB call goes through this, with a time limit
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
        _thread = new Thread(Run) { IsBackground = true, Name = "PrismLight engine", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        // if the effect loop itself ever stops producing frames, note it in the log (with what it was last doing)
        _stallTimer = new System.Threading.Timer(_ =>
        {
            double stalled = _lastFrame == default ? 0 : (DateTime.UtcNow - _lastFrame).TotalSeconds;
            if (stalled <= 15) { _stallReported = DateTime.MinValue; return; }
            if (DateTime.UtcNow - _stallReported < TimeSpan.FromMinutes(10)) return; // once, then every 10 minutes
            _stallReported = DateTime.UtcNow;
            Diag.Log($"Engine stalled: no frame for {stalled:0}s, while {_phase}. Status: {Status}. {_hue.Describe()}");
        }, null, 10000, 10000);
    }
    readonly System.Threading.Timer _stallTimer;
    DateTime _stallReported = DateTime.MinValue;
    volatile string _phase = "starting";

    public void Apply(Settings s)
    {
        var old = _settings;
        _settings = s.Clone();
        if (!old.DeviceOrder.SequenceEqual(s.DeviceOrder) || !old.DisabledDevices.SequenceEqual(s.DisabledDevices)
            || old.HueEnabled != s.HueEnabled || !old.HueLights.SequenceEqual(s.HueLights)
            || old.RepeatPerDevice != s.RepeatPerDevice || old.Active != s.Active || SectionShape(old) != SectionShape(s))
            _layoutDirty = true;
        if (old.HueAppKey != s.HueAppKey || old.HueBridgeIp != s.HueBridgeIp || old.HueClientKey != s.HueClientKey
            || !old.HueGroups.SequenceEqual(s.HueGroups) || old.HueEnabled != s.HueEnabled || !old.HueLights.SequenceEqual(s.HueLights))
            _rescan = true; // re-reads the bridge and updates the device list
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
                _io.Run(() => _client!.ResizeZone(d.Index, (int)z.Index, want));
                changed = true;
            }
        return changed;
    }

    public void Rescan() => _rescan = true;

    DateTime _nextDeviceCheck = DateTime.MinValue, _missingSince = DateTime.MinValue;
    const string OpenRgbTask = "PrismLight - OpenRGB (admin)";

    /// <summary>Every 10 s: (1) if OpenRGB's device count changed (it finished detecting after we connected, or a device
    /// was plugged in), rescan; (2) if PC devices that are in a zone have been missing for a minute — at boot OpenRGB can
    /// collide with NZXT CAM and give up before reaching some devices — restart OpenRGB once via its admin sign-in task.</summary>
    void CheckDevices(Settings s)
    {
        if (DateTime.UtcNow < _nextDeviceCheck || _client is not { Connected: true }) return;
        _nextDeviceCheck = DateTime.UtcNow.AddSeconds(10);
        int count = _io.Run(() => _client.GetControllerCount());
        if (count != _devices.Length) { _rescan = true; return; }
        var have = _devices.Select(Key).ToHashSet();
        // test hook: PRISMLIGHT_TEST_HIDE_DEVICE=text pretends devices whose key contains it weren't found
        if (Environment.GetEnvironmentVariable("PRISMLIGHT_TEST_HIDE_DEVICE") is { Length: > 0 } hide) have.RemoveWhere(k => k.Contains(hide, StringComparison.OrdinalIgnoreCase));
        var missing = s.Sections.SelectMany(x => x.Devices).Where(k => !k.StartsWith("hue:", StringComparison.Ordinal))
                       .Where(k => !s.DisabledDevices.Contains(k) && !have.Contains(k)).Distinct().ToList();
        if (missing.Count == 0) { _missingSince = DateTime.MinValue; return; }
        if (_missingSince == DateTime.MinValue) { _missingSince = DateTime.UtcNow; return; }
        // up to two tries per run (3 minutes apart), so a device that's really unplugged doesn't cause restart loops
        if (_openRgbRestarts >= 2 || (DateTime.UtcNow - _missingSince).TotalSeconds < 60 || DateTime.UtcNow < _nextOpenRgbRestart) return;
        _openRgbRestarts++; _nextOpenRgbRestart = DateTime.UtcNow.AddMinutes(3);
        Diag.Log("OpenRGB didn't find " + string.Join(", ", missing.Select(k => k.Split('|')[0])) + $" — restarting OpenRGB to detect again (try {_openRgbRestarts} of 2)");
        Status = "Some devices are missing — restarting OpenRGB…";
        Task.Run(RestartOpenRgb);
    }
    int _openRgbRestarts;
    DateTime _nextOpenRgbRestart = DateTime.MinValue;

    /// <summary>Restarts OpenRGB through its admin sign-in task. NZXT CAM holds the NZXT controller in a way that makes
    /// OpenRGB's detection stall on it and give up before reaching the devices after it (such as the keyboard), so CAM
    /// is closed while OpenRGB detects, then reopened (it shares the controller fine once OpenRGB has it).</summary>
    static void RestartOpenRgb()
    {
        string? cam = null;
        try
        {
            var procs = Process.GetProcessesByName("NZXT CAM");
            foreach (var p in procs) { try { cam ??= p.MainModule?.FileName; } catch { } }
            if (procs.Length > 0)
            {
                cam ??= @"C:\Program Files\NZXT CAM\NZXT CAM.exe";
                foreach (var p in procs.Concat(Process.GetProcessesByName("cam_helper"))) { try { p.Kill(); } catch { } }
                Diag.Log("Closed NZXT CAM while OpenRGB detects devices");
                Thread.Sleep(3000);
            }
            using var t = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{OpenRgbTask}\"") { CreateNoWindow = true, UseShellExecute = false });
            t?.WaitForExit(10000);
            if (t is { ExitCode: not 0 }) Diag.Log("Couldn't run the OpenRGB sign-in task (is it installed? tools/install-startup-task.ps1)");
            Thread.Sleep(30000); // the task restarts OpenRGB, which needs a few seconds to detect everything
        }
        catch (Exception ex) { Diag.Log("Couldn't restart OpenRGB: " + ex.Message); }
        finally
        {
            if (cam != null && File.Exists(cam))
                try { Process.Start(new ProcessStartInfo(cam, "--startup") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized }); Diag.Log("Reopened NZXT CAM"); }
                catch (Exception ex) { Diag.Log("Couldn't reopen NZXT CAM: " + ex.Message); }
        }
    }

    void UpdateSchedule(Settings s, int r, SectionRun run)
    {
        if (DateTime.Now < run.NextCheck) return;
        run.NextCheck = DateTime.Now.AddSeconds(15);
        if (r == 0) { run.On = true; run.ScheduledEffect = null; run.Status = ""; return; } // Main always runs
        var sec = s.Sections[r - 1];
        var st = Scheduler.Evaluate(sec.Schedule, sec.Effect, s.Latitude, s.Longitude, DateTime.Now);
        run.On = st.On; run.ScheduledEffect = st.Effect; run.Status = st.Status;
    }
    /// <summary>Forces schedules to be re-checked now (after the user edits one).</summary>
    public void RecheckSchedules() { foreach (var r in _runs) r.NextCheck = DateTime.MinValue; }

    /// <summary>Everything about sections that changes which LEDs belong where.</summary>
    static string SectionShape(Settings s) =>
        string.Join(";", s.Sections.Select(x => x.Name + ":" + x.Active + ":" + x.RepeatPerDevice + ":" + string.Join(",", x.Devices)));

    void Run()
    {
        var sw = Stopwatch.StartNew();
        double last = 0;
        while (!_stop)
        {
            var s = _settings;
            double now = sw.Elapsed.TotalSeconds, dt = Math.Min(0.1, now - last); last = now;

            try
            {
                _phase = "connecting to OpenRGB"; EnsureConnected(s);
                _phase = "checking the Hue bridge"; RetryHueIfNeeded(s);
                _phase = "checking devices"; CheckDevices(s);
                if (_rescan) { _phase = "scanning devices"; ScanDevices(s); }
                if (_layoutDirty) { _phase = "building the layout"; BuildLayout(s); }
                _phase = "schedules";

                // switch effects per section; only run the sensors some section needs
                for (int r = 0; r < _runs.Count; r++)
                {
                    var look = s.LookAt(r); var run = _runs[r];
                    UpdateSchedule(s, r, run);
                    string want = run.ScheduledEffect ?? look.Effect;
                    if (run.EffectName != want) { run.EffectName = want; run.Effect = EffectRegistry.Create(want); run.Effect.Reset(run.Leds); }
                }
                bool audio = _runs.Any(r => r.Effect.NeedsAudio), cpu = _runs.Any(r => r.Effect.NeedsCpu), screen = _runs.Any(r => r.Effect.NeedsScreen);
                _phase = "audio"; if (audio) _audio.Start(); else if (_audio.Running) _audio.Stop();
                var audioSnap = audio ? _audio.Snapshot() : AudioSnapshot.Silent;
                double cpuVal = cpu ? _cpu.Read() : 0;
                _phase = "screen capture"; var screenCols = screen ? _screen.Sample(s.ScreenSync) : Array.Empty<Rgb>();

                var shown = new Rgb[_previewLeds.Length];
                for (int r = 0; r < _runs.Count; r++)
                {
                    var look = s.LookAt(r); var run = _runs[r];
                    if (run.Leds.Length == 0) continue;
                    if (!run.On) continue; // scheduled off: its lights stay black (Hue lights get one "off", then are left alone)
                    double speed = Math.Pow(2, (look.Speed - 50) / 20.0);
                    run.Phase += dt * speed;
                    var frame = run.Frame;
                    frame.T = run.Phase; frame.Dt = dt * speed;
                    frame.C1 = Rgb.FromArgb(look.Color1); frame.C2 = Rgb.FromArgb(look.Color2); frame.Reverse = look.ReverseDirection;
                    frame.Audio = audioSnap; frame.Cpu = cpuVal; frame.Screen = screenCols;
                    _phase = "rendering " + run.EffectName; run.Effect.Render(frame, run.Leds, run.Out);
                    float bright = look.Brightness / 100f;
                    for (int j = 0; j < run.Out.Length; j++)
                    {
                        var c = run.Out[j];
                        shown[run.Map[j]] = new Rgb(Math.Clamp(c.R, 0, 1) * bright, Math.Clamp(c.G, 0, 1) * bright, Math.Clamp(c.B, 0, 1) * bright);
                    }
                }
                Preview = (_previewLeds, shown);
                _phase = "sending to OpenRGB"; Send(shown);
                _phase = "re-asserting keyboard mode"; ReassertDirect();
                _phase = "sending to Hue"; PushHue(shown);
                _lastFrame = DateTime.UtcNow;
                if (DateTime.UtcNow >= _nextWatchdog) { _nextWatchdog = DateTime.UtcNow.AddSeconds(5); _hue.EnsureAlive(); }
            }
            catch (Exception ex)
            {
                Status = "OpenRGB connection lost — retrying… (" + ex.Message + ")";
                Diag.Log("Engine error: " + ex);
                Disconnect();
            }

            if (_io.Broken)
            {
                _io.Broken = false;
                Diag.Log("OpenRGB stopped answering (in " + _io.BrokenIn + ") — reconnecting");
                Status = "OpenRGB stopped answering — reconnecting…";
                Disconnect(); _nextConnect = DateTime.UtcNow.AddSeconds(1);
            }
            _phase = "between frames";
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
        var old = _client; // disposed in the background: a client stuck mid-request must not block the engine
        if (old != null) Task.Run(() => { try { old.Dispose(); } catch { } });
        _client = null; _devices = Array.Empty<Device>(); _lastSent.Clear(); _layoutDirty = true;
    }

    void ScanDevices(Settings s)
    {
        _rescan = false;
        _devices = _client is { Connected: true } ? _io.Run(() => _client.GetAllControllerData(), 8000) : Array.Empty<Device>();
        if (_client is { Connected: true } && ApplyZoneSizes(s))
        {
            Thread.Sleep(200);
            _devices = _io.Run(() => _client.GetAllControllerData(), 8000);
            _rescan = false; // our own resize triggers a DeviceListUpdated; already handled
        }
        ResizableZones = _devices.SelectMany(d => d.Zones.Where(z => z.LedsMax > z.LedsMin)
            .Select(z => (Key(d) + "|" + z.Name, d.Name, z.Name, (int)z.LedCount, (int)Math.Min(z.LedsMax, 300)))).ToList();
        var list = _devices.Select((d, i) => new DeviceEntry(Key(d), d.Name, d.Type.ToString(), d.Leds.Length, i)).ToList();
        LoadHueCatalog(s);
        var hue = SelectedHueGroups(s);
        for (int n = 0; n < hue.Count; n++)
            list.Add(new DeviceEntry(hue[n].Key, "Hue · " + hue[n].Name, "Hue " + (hue[n].Type == "Entertainment" ? "entertainment area" : hue[n].Type.ToLowerInvariant()), hue[n].Lights.Count, HueIndex(n)));
        Devices = list;
        _layoutDirty = true;
        _lastSent.Clear();
        DevicesChanged?.Invoke();
    }

    static string Key(Device d) => d.Name + "|" + d.Location;
    static int HueIndex(int n) => -1000 - n; // Hue "devices" use negative indexes so they never clash with OpenRGB ones

    bool _hueLoaded;
    HashSet<string> _hueControlled = new();
    readonly Dictionary<string, string> _hueSaved = new(); // light id → its state before PrismLight took it over
    DateTime _nextHueRetry = DateTime.MinValue;

    /// <summary>At boot PrismLight often starts before the network can reach the Hue Bridge, or while the bridge itself is
    /// still booting (it then answers with empty lists). Until every selected Hue room is really there, retry every 10 s;
    /// after that, refresh every 5 minutes so renamed or changed rooms are picked up. (A rescan re-reads the bridge.)</summary>
    void RetryHueIfNeeded(Settings s)
    {
        if (!s.HueEnabled || s.HueAppKey == "" || s.HueBridgeIp == "") return;
        if (s.HueGroups.Count == 0 && s.HueLights.Count == 0) return;
        if (DateTime.UtcNow < _nextHueRetry) return;
        _nextHueRetry = DateTime.UtcNow.AddSeconds(_hueLoaded ? 300 : 10);
        if (!_hueLoaded) { _rescan = true; return; }
        // periodic check: only rebuild (which briefly re-takes the PC devices) if the rooms really changed
        try
        {
            var cat = HueOutput.LoadGroupsAsync(s.HueBridgeIp, s.HueAppKey).GetAwaiter().GetResult();
            static string Sig(IEnumerable<HueGroup> g) => string.Join(";", g.Select(x => x.Id + ":" + x.Name + ":" + string.Join(",", x.Lights)));
            if (s.HueGroups.All(id => cat.Any(g => g.Id == id)) && Sig(cat) != Sig(_hueCatalog)) _rescan = true;
        }
        catch { /* bridge briefly unreachable: keep what we have */ }
    }

    void LoadHueCatalog(Settings s)
    {
        if (!s.HueEnabled || s.HueAppKey == "" || s.HueBridgeIp == "") { _hueCatalog = new(); return; }
        // test hook: PRISMLIGHT_TEST_HUE_FAIL_SECONDS=N makes the bridge look unreachable for the first N seconds (simulates boot)
        if (int.TryParse(Environment.GetEnvironmentVariable("PRISMLIGHT_TEST_HUE_FAIL_SECONDS"), out var failFor)
            && (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds < failFor) { _hueLoaded = false; return; }
        // test hook: PRISMLIGHT_TEST_HUE_EMPTY_SECONDS=N makes the bridge answer with no rooms for N seconds (bridge still booting)
        if (int.TryParse(Environment.GetEnvironmentVariable("PRISMLIGHT_TEST_HUE_EMPTY_SECONDS"), out var emptyFor)
            && (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds < emptyFor)
        { _hueLoaded = s.HueGroups.Count == 0; _nextHueRetry = DateTime.UtcNow.AddSeconds(10); return; }
        try
        {
            var cat = HueOutput.LoadGroupsAsync(s.HueBridgeIp, s.HueAppKey).GetAwaiter().GetResult();
            // a bridge that is still booting answers with missing rooms: only accept a complete answer
            bool complete = s.HueGroups.All(id => cat.Any(g => g.Id == id));
            if (complete || cat.Count >= _hueCatalog.Count) _hueCatalog = cat;
            _hueLoaded = complete;
            if (!complete) _nextHueRetry = DateTime.UtcNow.AddSeconds(10);
        }
        catch { _hueLoaded = false; _nextHueRetry = DateTime.UtcNow.AddSeconds(10); /* bridge not reachable yet: retried */ }
    }

    /// <summary>Selected rooms/zones/areas, plus the hand-picked individual lights as their own pseudo-group.</summary>
    List<HueGroup> SelectedHueGroups(Settings s)
    {
        if (!s.HueEnabled || s.HueAppKey == "" || s.HueBridgeIp == "") return new();
        var res = s.HueGroups.Select(id => _hueCatalog.FirstOrDefault(g => g.Id == id)).OfType<HueGroup>().ToList();
        if (s.HueLights.Count > 0)
        {
            var names = _hueCatalog.SelectMany(g => g.LightNames).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.First().Value);
            res.Add(new HueGroup("lights", "Selected lights", "LightGroup", s.HueLights.ToList(), new(), names));
        }
        return res;
    }

    void PushHue(Rgb[] shown)
    {
        if (_hueStreamLeds.Length > 0)
        {
            Span<Rgb> c = stackalloc Rgb[_hueStreamLeds.Length];
            for (int i = 0; i < c.Length; i++) c[i] = shown[_hueStreamLeds[i]];
            _stream.Push(c);
        }
        if (_hueRestLeds.Length > 0)
        {
            var c = new Rgb[_hueRestLeds.Length];
            for (int i = 0; i < c.Length; i++) c[i] = shown[_hueRestLeds[i]];
            _hue.Push(c);
        }
    }

    void BuildLayout(Settings s)
    {
        _layoutDirty = false;
        _lampArrays.Clear();
        // One ordered chain of "units": OpenRGB devices and Hue groups, user order first, then newly found ones.
        var hueGroups = SelectedHueGroups(s);
        var used = new HashSet<string>(); // a Hue light in several ticked groups is driven once, by the first group
        var units = new List<(string key, int idx, Device? dev, HueGroup? hue, List<string> lights, int fallback)>();
        for (int i = 0; i < _devices.Length; i++)
            if (_devices[i].Leds.Length > 0) units.Add((Key(_devices[i]), i, _devices[i], null, new(), 1000 + i));
        for (int n = 0; n < hueGroups.Count; n++) units.Add((hueGroups[n].Key, HueIndex(n), null, hueGroups[n], new(), 2000 + n));
        // switched-off sections are left out entirely: PrismLight lets go of their lights (Hue returns to the Hue app)
        // with zones, lights that aren't in any zone are left alone (index 0 = "not in a zone")
        units = units.Where(u => !s.DisabledDevices.Contains(u.key) && (!s.ZonesV2 || s.SectionOf(u.key) > 0) && s.LookAt(s.SectionOf(u.key)).Active)
            .OrderBy(u => { int o = s.DeviceOrder.IndexOf(u.key); return o < 0 ? u.fallback : o; }).ToList();
        foreach (var u in units.Where(u => u.hue != null))
            foreach (var l in u.hue!.Lights) if (used.Add(l)) u.lights.Add(l);
        units = units.Where(u => u.hue == null || u.lights.Count > 0).ToList();

        int groups = units.Count;
        var leds = new List<LedInfo>();
        var spans = new List<(int, int, int)>();
        var restLeds = new List<int>(); var restIds = new List<string>();
        var streamLeds = new List<int>(); var streamIds = new List<string>(); string streamGroup = "";
        for (int order = 0; order < units.Count; order++)
        {
            var u = units[order];
            int start = leds.Count;
            if (u.dev is { } d)
            {
                var xy = LedPositions(d);
                for (int l = 0; l < d.Leds.Length; l++)
                {
                    var (x, y, isMatrix) = xy[l];
                    leds.Add(new LedInfo(u.idx, order, groups, (order + x) / groups, x, y, isMatrix));
                }
                spans.Add((u.idx, start, d.Leds.Length));
                if (_client is { Connected: true }) { try { TakeControl(d, u.idx); } catch { } }
                continue;
            }
            // Hue group: real positions for entertainment areas (x: left→right, z: floor→ceiling), else spread evenly
            var g = u.hue!;
            bool stream = s.HueClientKey != "" && g.Type == "Entertainment" && streamGroup == "" && u.lights.Count == g.Lights.Count;
            if (stream) streamGroup = g.Id;
            for (int k = 0; k < u.lights.Count; k++)
            {
                string id = u.lights[k];
                double x = u.lights.Count == 1 ? 0.5 : (double)k / (u.lights.Count - 1), y = 0.5;
                if (g.Positions.TryGetValue(id, out var p)) { x = Math.Clamp((p.x + 1) / 2, 0, 1); y = Math.Clamp(1 - (p.z + 1) / 2, 0, 1); }
                (stream ? streamLeds : restLeds).Add(leds.Count);
                (stream ? streamIds : restIds).Add(id);
                leds.Add(new LedInfo(u.idx, order, groups, (order + x) / groups, x, y, false));
            }
        }
        _hueRestLeds = restLeds.ToArray(); _hueStreamLeds = streamLeds.ToArray();
        // remember how newly taken Hue lights looked, so they can be put back when PrismLight lets go of them
        var nowControlled = restIds.Concat(streamIds).ToHashSet();
        var taken = nowControlled.Where(id => !_hueControlled.Contains(id) && !_hueSaved.ContainsKey(id)).ToList();
        if (taken.Count > 0)
            try { foreach (var (id, st) in HueOutput.CaptureStates(s.HueBridgeIp, s.HueAppKey, taken)) _hueSaved[id] = st; } catch { }
        _hue.Configure(restIds.Count > 0 ? s.HueBridgeIp : "", s.HueAppKey, restIds);
        _stream.Configure(s.HueBridgeIp, s.HueAppKey, s.HueClientKey, streamGroup, streamIds);
        Diag.Log($"Layout: {units.Count} units, Hue groups selected={hueGroups.Count} (catalogue {_hueCatalog.Count}), rest lights={restIds.Count}, streamed={streamIds.Count}" + (streamGroup == "" ? "" : $" via area {streamGroup}"));
        // lights PrismLight no longer drives (section switched off, room unticked): restore their saved look
        var released = _hueControlled.Where(id => !nowControlled.Contains(id) && _hueSaved.ContainsKey(id))
                                     .ToDictionary(id => id, id => _hueSaved[id]);
        foreach (var id in released.Keys) _hueSaved.Remove(id);
        _hueControlled = nowControlled;
        if (released.Count > 0 && s.HueBridgeIp != "")
        {
            string ip = s.HueBridgeIp, key = s.HueAppKey;
            Task.Run(() => { Thread.Sleep(400); HueOutput.RestoreStates(ip, key, released); });
        }

        // Nothing connected yet: render a demo rig in the preview only, so effects can be browsed before setup.
        bool demo = leds.Count == 0 && _devices.Length == 0 && hueGroups.Count == 0; // only when nothing is connected at all
        if (demo) leds.AddRange(DemoRig());

        _previewLeds = leds.ToArray();
        // PC parts that just left PrismLight's control (section switched off) go dark instead of freezing on their last colour
        if (_client is { Connected: true })
            foreach (var (dev, _, _) in _spans.Where(o => !spans.Any(n => n.Item1 == o.deviceIndex)))
                try { if (dev >= 0 && dev < _devices.Length) _io.Run(() => _client.UpdateLeds(dev, new Color[_devices[dev].Leds.Length])); } catch { }
        _spans = spans.ToArray();
        _lastSent.Clear();

        // Split the chain into sections. Each section re-spreads its own units over 0..1, so a flowing effect
        // travels across just that section's devices (in chain order).
        int sectionCount = 1 + s.Sections.Count;
        var ledSection = new int[leds.Count];
        for (int i = 0; i < leds.Count; i++)
            ledSection[i] = demo ? 0 : s.SectionOf(units[leds[i].Order].key);
        LedSection = ledSection;
        while (_runs.Count < sectionCount) _runs.Add(new SectionRun());
        while (_runs.Count > sectionCount) _runs.RemoveAt(_runs.Count - 1);
        for (int r = 0; r < sectionCount; r++)
        {
            var look = s.LookAt(r);
            var idx = Enumerable.Range(0, leds.Count).Where(i => ledSection[i] == r).ToArray();
            var orders = idx.Select(i => leds[i].Order).Distinct().OrderBy(o => o).ToList();
            int m = Math.Max(1, orders.Count);
            var local = idx.Select(i =>
            {
                var l = leds[i]; int k = orders.IndexOf(l.Order);
                // "Repeat on each device": every unit runs the whole effect, so its own 0..1 position replaces the chain position
                return l with { Order = k, DeviceCount = m, Pos = look.RepeatPerDevice ? l.X : (k + l.X) / m };
            }).ToArray();
            var run = _runs[r];
            run.Map = idx; run.Leds = local; run.Out = new Rgb[local.Length];
            string want = run.ScheduledEffect ?? look.Effect; // keep a scheduled effect (e.g. Christmas) running through a rebuild
            if (run.EffectName != want) { run.EffectName = want; run.Effect = EffectRegistry.Create(want); }
            run.Effect.Reset(local);
        }
    }

    /// <summary>Puts a device into PrismLight-controlled mode. LampArray devices get an Autonomous→Direct toggle,
    /// because OpenRGB may think it is already in Direct while the device is really running its own effect.</summary>
    void TakeControl(Device d, int idx)
    {
        int direct = Array.FindIndex(d.Modes, m => m.Name == "Direct");
        int auto = Array.FindIndex(d.Modes, m => m.Name == "Autonomous");
        if (direct >= 0 && auto >= 0)
        {
            _io.Run(() => _client!.UpdateMode(idx, auto));
            Thread.Sleep(100);
            _io.Run(() => _client!.UpdateMode(idx, direct));
            _lampArrays.Add((idx, direct));
        }
        else _io.Run(() => _client!.SetCustomMode(idx));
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
            _io.Run(() => _client!.UpdateMode(dev, direct));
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
            _io.Run(() => _client!.UpdateLeds(dev, buf));
            _lastSent[dev] = buf;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _stallTimer.Dispose();
        _thread.Join(1000);
        _audio.Dispose(); _screen.Dispose(); _hue.Dispose(); _stream.Dispose();
        // on exit, hand every Hue light back the way it was
        var s = _settings;
        if (_hueSaved.Count > 0 && s.HueBridgeIp != "") try { HueOutput.RestoreStates(s.HueBridgeIp, s.HueAppKey, _hueSaved); } catch { }
        Disconnect();
    }
}
