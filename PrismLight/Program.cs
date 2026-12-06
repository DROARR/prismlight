using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace PrismLight;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--selftest")) { Environment.Exit(SelfTest.Run()); return; }
        if (args.Contains("--devices")) { Environment.Exit(SelfTest.ListDevices()); return; }
        if (args.Contains("--check-settings"))
        {
            // `--check-settings [file]`: can PrismLight read this settings file? Writes the answer to check-settings.txt.
            int ai = Array.IndexOf(args, "--check-settings");
            string file = ai + 1 < args.Length ? args[ai + 1] : Path.Combine(Settings.Folder, "settings.json");
            var st = Settings.Load(file, strict: args.Contains("--strict"));
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "check-settings.txt"), Settings.LoadError == null
                ? $"OK: effect={st.Effect}, sections={st.Sections.Count} ({string.Join(", ", st.Sections.Select(x => x.Name + (x.Schedule.Enabled ? " [scheduled]" : "")))}), hue groups={st.HueGroups.Count}, paired={st.HueAppKey != ""}, location={st.LocationName}"
                : "FAILED: " + Settings.LoadError);
            Environment.Exit(Settings.LoadError == null ? 0 : 1); return;
        }
        if (args.Contains("--scenes-preview")) { Environment.Exit(SelfTest.ScenesPreview()); return; }
        if (args.Contains("--suntest"))
        {
            var d = new DateTime(2026, 12, 5);
            var sc = new Schedule { Enabled = true, OnMode = "sunset", OffMode = "time", OffTime = "00:00" };
            var lines = new List<string>();
            foreach (var t in new[] { "2026-12-05 15:00", "2026-12-05 17:00", "2026-12-05 23:59", "2026-12-06 00:01", "2026-12-06 06:00",
                                      "2026-10-15 20:00", "2026-12-31 20:00", "2026-08-10 20:00", "2026-07-04 21:00" })
            {
                var now = DateTime.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
                var st = Scheduler.Evaluate(sc, "Forest", 34.05, -118.24, now);
                lines.Add($"{t}  on={st.On,-5}  effect={st.Effect ?? "(own: Forest)",-16} {st.Status}");
            }
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "schedtest.txt"), lines);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "suntest.txt"),
                $"LA {d:MMM d}: sunrise {Scheduler.Sun(d, 34.05, -118.24, false):h:mm tt}, sunset {Scheduler.Sun(d, 34.05, -118.24, true):h:mm tt}" + Environment.NewLine +
                $"Seattle Jun 21: sunrise {Scheduler.Sun(new DateTime(2026, 6, 21), 47.61, -122.33, false):h:mm tt}, sunset {Scheduler.Sun(new DateTime(2026, 6, 21), 47.61, -122.33, true):h:mm tt}");
            return;
        }
        if (args.Contains("--identify"))
        {
            int n = args.SkipWhile(a => a != "--identify").Skip(1).Select(a => int.TryParse(a, out var v) ? v : 0).FirstOrDefault();
            Environment.Exit(SelfTest.Identify(n > 0 ? n : 30)); return;
        }
        using var mutex = new Mutex(true, "PrismLight.SingleInstance", out bool first);
        if (!first)
        {
            // already running: forward any commands (e.g. --effect "Aurora" --brightness 60) to it and exit
            if (!args.Contains("--minimized")) Remote.Send(args.Length > 0 ? args : new[] { "--show" }); // plain re-launch opens the window
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp(args.Contains("--minimized")));
    }
}

sealed class TrayApp : ApplicationContext
{
    readonly Settings _s = Settings.Load();
    readonly Engine _engine;
    readonly NotifyIcon _tray;
    readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 800 };
    MainForm? _form;

    public TrayApp(bool minimized)
    {
        // keep named Screen Sync levels in step with the current preset definitions
        if (ScreenSync.Levels.Contains(_s.ScreenSync.Intensity)) _s.ScreenSync.ApplyPreset(_s.ScreenSync.Intensity);
        _engine = new Engine(_s);
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _s.Save(); };
        _tray = new NotifyIcon { Icon = AppIcon.Create(), Text = "PrismLight", Visible = true, ContextMenuStrip = new ContextMenuStrip() };
        _tray.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowForm(); };
        if (!minimized) ShowForm(); // --minimized is used by "Start with Windows"
        var ui = SynchronizationContext.Current!;
        Remote.Listen(cmd => ui.Post(_ => ApplyCommand(cmd), null));
    }

    /// <summary>Handles commands from a second launch: [--section NAME] --effect NAME, --brightness N, --speed N,
    /// --color1/--color2 RRGGBB, --repeat on|off, --show. Without --section, the Main section is changed.</summary>
    void ApplyCommand(string[] a)
    {
        string? Arg(string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
        ILook look = _s;
        if (Arg("--section") is { } secName)
        {
            var sec = _s.Sections.FirstOrDefault(x => x.Name.Equals(secName, StringComparison.OrdinalIgnoreCase));
            if (sec == null) return; // unknown section: change nothing rather than the wrong lights
            look = sec;
        }
        if (Arg("--effect") is { } fx)
        {
            var match = EffectRegistry.All.FirstOrDefault(e => e.Name.Equals(fx, StringComparison.OrdinalIgnoreCase)).Name
                     ?? EffectRegistry.All.FirstOrDefault(e => e.Name.StartsWith(fx, StringComparison.OrdinalIgnoreCase)).Name;
            if (match != null) look.Effect = match;
        }
        if (int.TryParse(Arg("--brightness"), out var b)) look.Brightness = Math.Clamp(b, 0, 100);
        if (int.TryParse(Arg("--speed"), out var sp)) look.Speed = Math.Clamp(sp, 1, 100);
        if (Arg("--repeat") is { } rp) look.RepeatPerDevice = rp is "on" or "true" or "1";
        if (Arg("--color1") is { } c1 && int.TryParse(c1.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out var v1)) look.Color1 = unchecked((int)0xFF000000) | v1;
        if (Arg("--color2") is { } c2 && int.TryParse(c2.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out var v2)) look.Color2 = unchecked((int)0xFF000000) | v2;
        if (a.Contains("--show")) ShowForm();
        Changed();
        _form?.SyncFromSettings();
    }

    public void Changed()
    {
        _engine.Apply(_s);
        _saveTimer.Stop(); _saveTimer.Start();
    }

    void ShowForm()
    {
        if (_form == null || _form.IsDisposed) _form = new MainForm(_s, _engine, Changed);
        _form.Show();
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    void BuildMenu()
    {
        var m = _tray.ContextMenuStrip!;
        m.Items.Clear();
        m.Items.Add("Open PrismLight", null, (_, _) => ShowForm()).Font = new Font(m.Font, FontStyle.Bold);
        m.Items.Add(new ToolStripSeparator());
        var looks = _s.AllLooks().ToList();
        if (looks.Count == 1) AddLookItems(m.Items, _s);
        else // one submenu per section: "Main ▸", "Outside ▸", …
            for (int i = 0; i < looks.Count; i++)
            {
                var sub = new ToolStripMenuItem((i == 0 ? "Main" : _s.Sections[i - 1].Name) + "   (" + looks[i].Effect + ")");
                AddLookItems(sub.DropDownItems, looks[i]);
                m.Items.Add(sub);
            }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Exit", null, (_, _) => ExitApp());
    }

    void AddLookItems(ToolStripItemCollection items, ILook look)
    {
        foreach (var grp in EffectRegistry.All.GroupBy(e => e.Category).OrderBy(g => Array.IndexOf(EffectRegistry.CategoryOrder, g.Key)))
        {
            var sub = new ToolStripMenuItem(grp.Key);
            foreach (var (name, _) in grp)
            {
                var item = new ToolStripMenuItem(name) { Checked = look.Effect == name };
                item.Click += (_, _) => { look.Effect = name; Changed(); _form?.SyncFromSettings(); };
                sub.DropDownItems.Add(item);
            }
            items.Add(sub);
        }
        var bright = new ToolStripMenuItem("Brightness");
        foreach (var b in new[] { 100, 75, 50, 25, 10, 0 })
        {
            var item = new ToolStripMenuItem(b == 0 ? "Off" : b + "%") { Checked = look.Brightness == b };
            item.Click += (_, _) => { look.Brightness = b; Changed(); _form?.SyncFromSettings(); };
            bright.DropDownItems.Add(item);
        }
        items.Add(bright);
        var rep = new ToolStripMenuItem("Repeat on each device") { Checked = look.RepeatPerDevice };
        rep.Click += (_, _) => { look.RepeatPerDevice = !look.RepeatPerDevice; Changed(); _form?.SyncFromSettings(); };
        items.Add(rep);
    }

    void ExitApp()
    {
        _s.Save();
        _tray.Visible = false;
        _engine.Dispose();
        _form?.Dispose();
        ExitThread();
    }
}

static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("PrismLight") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("PrismLight", $"\"{Environment.ProcessPath}\" --minimized");
            else k.DeleteValue("PrismLight", false);
        }
    }
}

static class AppIcon
{
    public static Icon Create()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int a = 0; a < 360; a += 6)
            {
                using var pen = new Pen(ColorFromHue(a / 360.0), 5);
                g.DrawArc(pen, 4, 4, 24, 24, a, 7);
            }
            g.FillEllipse(Brushes.White, 12, 12, 8, 8);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
    static Color ColorFromHue(double h)
    {
        var c = Rgb.Hsv(h);
        return Color.FromArgb((int)(c.R * 255), (int)(c.G * 255), (int)(c.B * 255));
    }
}
