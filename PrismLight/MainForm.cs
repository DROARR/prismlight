namespace PrismLight;

/// <summary>Control window. Closing it just hides it — PrismLight keeps running in the tray.</summary>
sealed class MainForm : Form
{
    static readonly Color Bg = Color.FromArgb(22, 22, 28), Panel2 = Color.FromArgb(32, 32, 40),
        Fg = Color.FromArgb(230, 230, 238), Dim = Color.FromArgb(150, 150, 165), Accent = Color.FromArgb(0, 170, 255);

    readonly Settings _s;
    readonly Engine _engine;
    readonly Action _changed;
    bool _syncing;

    readonly PreviewPanel _preview;
    readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Bottom, Height = 26, ForeColor = Dim, Padding = new Padding(10, 5, 0, 0) };
    readonly Panel _pages = new() { Dock = DockStyle.Fill };
    readonly FlowLayoutPanel _tabs = new() { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 6, 0, 0), BackColor = Bg };
    readonly List<(Button btn, Control page)> _tabList = new();

    // effects page
    readonly ListView _effects = new() { View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Left, Width = 250, BorderStyle = BorderStyle.None };
    readonly TrackBar _speed = Slider(1, 100), _bright = Slider(0, 100);
    readonly Button _c1 = new(), _c2 = new();
    readonly CheckBox _reverse = Check("Reverse direction");
    readonly CheckBox _repeat = Check("Repeat on each device (every PC part and Hue room runs the whole effect)");
    // sections: which section the Effects tab is editing (0 = Main)
    int _sec;
    ILook L => _s.LookAt(_sec);
    readonly ComboBox _section = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, FlatStyle = FlatStyle.Flat };
    readonly ComboBox _devSection = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, FlatStyle = FlatStyle.Flat };
    readonly CheckBox _active = new() { Text = "On", AutoSize = true, Margin = new Padding(8, 9, 3, 3), Font = new Font("Segoe UI Semibold", 10f) };
    readonly Label _schedStatus = new() { AutoSize = true, ForeColor = Accent, Margin = new Padding(8, 9, 3, 3), UseMnemonic = false };
    Button? _schedBtn;
    string SectionName(int i) => i <= 0 ? "Not in a zone" : _s.Sections[i - 1].Name;
    // devices page
    readonly CheckedListBox _devices = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, CheckOnClick = true, IntegralHeight = false };
    // hue page
    readonly TextBox _hueIp = new() { Width = 160 };
    readonly Label _hueStatus = new() { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Accent, Margin = new Padding(3, 8, 3, 3) };
    readonly CheckBox _hueOn = Check("Send PrismLight effects to the ticked Hue rooms, areas and lights");
    readonly Label _hueMsg = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Dim };
    // settings page
    readonly TextBox _orgbPath = new() { Width = 360 };
    readonly NumericUpDown _fps = new() { Minimum = 5, Maximum = 60, Width = 60 };
    readonly CheckBox _startup = Check("Start PrismLight with Windows (in the tray)");

    public MainForm(Settings s, Engine engine, Action changed)
    {
        _s = s; _engine = engine; _changed = changed;
        Text = "PrismLight"; Icon = AppIcon.Create();
        ClientSize = new Size(820, 700); MinimumSize = new Size(700, 560);
        BackColor = Bg; ForeColor = Fg; Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;

        _preview = new PreviewPanel(engine, i => i <= 0 || i > _s.Sections.Count ? "" : _s.Sections[i - 1].Name) { Dock = DockStyle.Top, Height = 172 };
        Controls.Add(_pages); Controls.Add(_tabs); Controls.Add(_preview); Controls.Add(_status);

        AddTab("Effects", BuildEffectsPage());
        AddTab("Devices", BuildDevicesPage());
        AddTab("Philips Hue", BuildHuePage());
        AddTab("Settings", BuildSettingsPage());
        SelectTab(0);

        _engine.DevicesChanged += () => { if (IsHandleCreated) BeginInvoke(RefreshDevices); };
        var t = new System.Windows.Forms.Timer { Interval = 33 };
        t.Tick += (_, _) =>
        {
            _preview.Invalidate(); _status.Text = _engine.Status; _hueStatus.Text = _engine.HueStatus;
            _schedStatus.Text = _engine.SectionStatus(_sec);
            if (_schedBtn != null) _schedBtn.Enabled = _sec > 0;
        };
        t.Start();
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        RefreshSectionLists();
        SyncFromSettings();
        RefreshDevices();
    }

    // ───────── pages ─────────

    Control BuildEffectsPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        _effects.BackColor = Panel2; _effects.ForeColor = Fg;
        _effects.Columns.Add("", 210);
        foreach (var grp in EffectRegistry.All.GroupBy(e => e.Category).OrderBy(g => Array.IndexOf(EffectRegistry.CategoryOrder, g.Key)))
        {
            var g = new ListViewGroup(grp.Key, grp.Key);
            _effects.Groups.Add(g);
            foreach (var (name, _) in grp) _effects.Items.Add(new ListViewItem(name, g) { Name = name });
        }
        _effects.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing || _effects.SelectedItems.Count == 0) return;
            L.Effect = _effects.SelectedItems[0].Text; _changed(); SyncScreenPanel();
        };

        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(20, 0, 0, 0), AutoScroll = true };
        right.Controls.Add(BuildScreenPanel());
        right.Controls.Add(Header("Speed")); right.Controls.Add(_speed);
        right.Controls.Add(Header("Brightness")); right.Controls.Add(_bright);
        right.Controls.Add(Header("Colours (used by Static, Gradient, Breathing, Comet, Color Wave, Lava Lamp, Starfield…)"));
        var colors = new FlowLayoutPanel { AutoSize = true };
        StyleColorButton(_c1, "Colour 1"); StyleColorButton(_c2, "Colour 2");
        var swap = Btn("⇄ Swap", (_, _) => { (L.Color1, L.Color2) = (L.Color2, L.Color1); SyncFromSettings(); _changed(); });
        colors.Controls.AddRange(new Control[] { _c1, _c2, swap });
        right.Controls.Add(colors);
        right.Controls.Add(_reverse);
        right.Controls.Add(_repeat);
        right.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(480, 0), ForeColor = Dim, Margin = new Padding(3, 16, 3, 3),
            Text = "Flowing effects travel across your devices in the order set on the Devices tab.\n" +
                   "Music effects react to whatever your PC is playing. Screen Ambient follows the colours on your monitor, " +
                   "so it matches what Philips Hue Sync does with your room lights."
        });

        _speed.ValueChanged += (_, _) => { if (!_syncing) { L.Speed = _speed.Value; _changed(); } };
        _bright.ValueChanged += (_, _) => { if (!_syncing) { L.Brightness = _bright.Value; _changed(); } };
        _c1.Click += (_, _) => PickColor(true); _c2.Click += (_, _) => PickColor(false);
        _reverse.CheckedChanged += (_, _) => { if (!_syncing) { L.ReverseDirection = _reverse.Checked; _changed(); } };
        _repeat.CheckedChanged += (_, _) => { if (!_syncing) { L.RepeatPerDevice = _repeat.Checked; _changed(); } };

        // zone bar: every control on this tab edits the chosen zone
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        bar.Controls.Add(new Label { Text = "Zone:", AutoSize = true, Margin = new Padding(3, 8, 3, 3), Font = new Font("Segoe UI Semibold", 10f) });
        _section.BackColor = Panel2; _section.ForeColor = Fg;
        _section.SelectedIndexChanged += (_, _) => { if (_syncing) return; _sec = _section.SelectedIndex + 1; SyncFromSettings(); };
        bar.Controls.Add(_section);
        _active.CheckedChanged += (_, _) => { if (_syncing || _sec == 0) return; L.Active = _active.Checked; _changed(); RefreshSectionLists(); };
        bar.Controls.Add(_active);
        bar.Controls.Add(Btn("+ New zone", (_, _) => NewSection()));
        bar.Controls.Add(Btn("Rename", (_, _) => RenameSection()));
        bar.Controls.Add(Btn("Delete", (_, _) => DeleteSection()));
        bar.Controls.Add(Btn("Lights…", (_, _) => { if (_sec > 0) EditSectionLights(); }));
        _schedBtn = Btn("Schedule…", (_, _) => EditSchedule());
        bar.Controls.Add(_schedBtn);
        bar.Controls.Add(_schedStatus);
        _rightPanel = right;

        page.Controls.Add(right); page.Controls.Add(_effects); page.Controls.Add(bar);
        return page;
    }
    Control? _rightPanel;

    /// <summary>Opens a tab by its name (used by --tab NAME).</summary>
    public void SelectTabByName(string name)
    {
        int i = _tabList.FindIndex(t => t.btn.Text.StartsWith(name, StringComparison.OrdinalIgnoreCase) || t.btn.Text.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) SelectTab(i);
    }

    /// <summary>Shows a zone on the Effects tab (used by --section NAME --show). Index 1 = first zone.</summary>
    public void SelectSection(int index)
    {
        _sec = _s.Sections.Count == 0 ? 0 : Math.Clamp(index, 1, _s.Sections.Count);
        RefreshSectionLists(); SyncFromSettings(); SelectTab(0);
    }

    /// <summary>Zone dropdowns everywhere list exactly the zones you've built — nothing more, nothing less.</summary>
    void RefreshSectionLists()
    {
        bool was = _syncing; _syncing = true;
        var names = _s.Sections.Select(z => z.Name + (z.Active ? "" : "   — off")).ToArray();
        _section.Items.Clear(); _section.Items.AddRange(names);
        _sec = _s.Sections.Count == 0 ? 0 : Math.Clamp(_sec == 0 ? 1 : _sec, 1, _s.Sections.Count);
        _section.SelectedIndex = _sec - 1;
        _section.Enabled = _s.Sections.Count > 0;
        _devSection.Items.Clear(); _devSection.Items.AddRange(Enumerable.Range(0, _s.Sections.Count + 1).Select(SectionName).ToArray());
        _hueZonePick.Items.Clear(); _hueZonePick.Items.AddRange(names);
        _hueZonePick.Enabled = _s.Sections.Count > 0;
        if (_sec > 0) _hueZonePick.SelectedIndex = _sec - 1;
        _syncing = was;
    }

    void NewSection()
    {
        var name = Prompt("New zone", "Name for the new zone (e.g. PC, Outside, Guest Room):", _s.Sections.Count == 0 ? "PC" : "");
        if (string.IsNullOrWhiteSpace(name)) return;
        _s.Sections.Add(new Section { Name = name.Trim() });
        _sec = _s.Sections.Count;
        _changed(); RefreshSectionLists(); SyncFromSettings(); RefreshDevices();
        EditSectionLights(); // straight to choosing its lights
    }

    void RenameSection()
    {
        if (_sec == 0) { MessageBox.Show(this, "Create a zone first with + New zone.", "PrismLight"); return; }
        var name = Prompt("Rename zone", "New name:", _s.Sections[_sec - 1].Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        _s.Sections[_sec - 1].Name = name.Trim();
        _changed(); RefreshSectionLists(); RefreshDevices();
    }

    void DeleteSection()
    {
        if (_sec == 0) return;
        var sec = _s.Sections[_sec - 1];
        if (MessageBox.Show(this, $"Delete zone \"{sec.Name}\"? Its lights are let go (Hue lights go back to the Hue app).", "PrismLight",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        foreach (var key in sec.Devices.Where(k => k.StartsWith("hue:", StringComparison.Ordinal))) _s.HueGroups.Remove(key[4..]);
        _s.Sections.RemoveAt(_sec - 1);
        _sec = Math.Min(_sec, _s.Sections.Count);
        _changed(); RefreshSectionLists(); SyncFromSettings(); RefreshDevices();
    }

    /// <summary>Schedule editor for the selected (non-Main) section: on/off times and effect by date.</summary>
    /// <summary>Moves a device / Hue group key into a section (0 = Main), out of every other section.</summary>
    void AssignToSection(string key, int section)
    {
        foreach (var sec in _s.Sections) sec.Devices.Remove(key);
        if (section > 0) _s.Sections[section - 1].Devices.Add(key);
        _s.DisabledDevices.Remove(key);
    }

    /// <summary>Tick the PC parts and Hue rooms/zones/areas that belong to the selected section.</summary>
    void EditSectionLights()
    {
        string secName = SectionName(_sec);
        var pc = _engine.Devices.Where(d => !d.Key.StartsWith("hue:", StringComparison.Ordinal)).ToList();
        var hue = _engine.HueCatalog.ToList();
        bool hueReady = _s.HueAppKey != "" && _s.HueBridgeIp != "";

        string Where(string key, bool hueGroup)
        {
            if (hueGroup && !_s.HueGroups.Contains(key[4..])) return "not used";
            if (!hueGroup && _s.DisabledDevices.Contains(key)) return "not controlled";
            return SectionName(_s.SectionOf(key));
        }
        bool InThis(string key, bool hueGroup) =>
            (!hueGroup || _s.HueGroups.Contains(key[4..])) && !_s.DisabledDevices.Contains(key) && _s.SectionOf(key) == _sec;

        using var dlg = new Form
        {
            Text = $"Lights in {secName}", BackColor = Bg, ForeColor = Fg, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(14)
        };
        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        dlg.Controls.Add(flow);
        flow.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Dim,
            Text = $"Tick what belongs in zone \"{secName}\". Unticked lights are left alone (Hue rooms go back to the Hue app).\n" +
                   "A Hue light that's in several ticked Hue rooms follows whichever comes first in the Devices order (⚠ marks these)."
        });
        CheckedListBox List(int h) => new() { Width = 560, Height = h, BackColor = Panel2, ForeColor = Fg, BorderStyle = BorderStyle.None, CheckOnClick = true, IntegralHeight = false };

        flow.Controls.Add(Header("PC devices"));
        var pcList = List(Math.Min(200, 22 * Math.Max(2, pc.Count) + 6));
        foreach (var d in pc) pcList.Items.Add(new MemberItem(d.Key, d.Name, Where(d.Key, false)), InThis(d.Key, false));
        flow.Controls.Add(pcList);

        flow.Controls.Add(Header("Philips Hue rooms, zones and entertainment areas"));
        var hueList = List(Math.Min(260, 22 * Math.Max(2, hue.Count) + 6));
        if (!hueReady || hue.Count == 0)
            flow.Controls.Add(new Label { AutoSize = true, ForeColor = Dim, Text = "Pair a Hue Bridge on the Philips Hue tab (and turn it on) to add Hue rooms here." });
        // which used group currently owns each Hue light (first in the device order wins), to warn about overlaps
        var owner = new Dictionary<string, HueGroup>();
        foreach (var g in hue.Where(g => _s.HueGroups.Contains(g.Id))
                             .OrderBy(g => { int o = _s.DeviceOrder.IndexOf(g.Key); return o < 0 ? int.MaxValue : o; }))
            foreach (var l in g.Lights) owner.TryAdd(l, g);
        foreach (var g in hue)
        {
            var others = g.Lights.Where(l => owner.TryGetValue(l, out var o) && o.Id != g.Id).Select(l => owner[l].Name).Distinct().ToList();
            int shared = g.Lights.Count(l => owner.TryGetValue(l, out var o) && o.Id != g.Id);
            string warn = shared == 0 ? "" : shared == g.Lights.Count
                ? $"   ⚠ all its lights are already run by {string.Join(", ", others)}"
                : $"   ⚠ {shared} of its lights are run by {string.Join(", ", others)}";
            hueList.Items.Add(new MemberItem(g.Key, g.Label + $"  ({g.Lights.Count} lights)" + warn, Where(g.Key, true)), InThis(g.Key, true));
        }
        flow.Controls.Add(hueList);

        var ok = Btn("Save", (_, _) => dlg.DialogResult = DialogResult.OK);
        flow.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        for (int i = 0; i < pcList.Items.Count; i++)
        {
            var it = (MemberItem)pcList.Items[i];
            bool want = pcList.GetItemChecked(i), was = InThis(it.Key, false);
            if (want && !was) AssignToSection(it.Key, _sec);
            else if (!want && was)
            {
                AssignToSection(it.Key, 0); // out of the zone: no longer controlled
            }
        }
        bool anyHue = false;
        for (int i = 0; i < hueList.Items.Count; i++)
        {
            var it = (MemberItem)hueList.Items[i];
            string id = it.Key[4..];
            bool want = hueList.GetItemChecked(i), was = InThis(it.Key, true);
            if (want && !was)
            {
                if (!_s.HueGroups.Contains(id)) _s.HueGroups.Add(id);
                AssignToSection(it.Key, _sec);
                anyHue = true;
            }
            else if (!want && was)
            {
                _s.HueGroups.Remove(id);                                  // release it back to the Hue app
                foreach (var sec in _s.Sections) sec.Devices.Remove(it.Key);
            }
        }
        if (anyHue) _s.HueEnabled = true;
        _changed(); RefreshDevices(); SyncFromSettings();
        _ = LoadHueGroups(); // refresh the Philips Hue tab's ticks
    }

    sealed record MemberItem(string Key, string Name, string Where)
    {
        public override string ToString() => $"{Name}     ·  now: {Where}";
    }

    void EditSchedule()
    {
        if (_sec == 0) return;
        var sec = _s.Sections[_sec - 1];
        var sc = sec.Schedule;
        using var dlg = new Form
        {
            Text = $"Schedule · {sec.Name}", BackColor = Bg, ForeColor = Fg, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(14)
        };
        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        dlg.Controls.Add(flow);
        Control Row(params Control[] cs) { var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false }; r.Controls.AddRange(cs); return r; }
        Label Lbl(string t, int w = 0) => new() { Text = t, AutoSize = w == 0, Width = w, Margin = new Padding(3, 7, 3, 3) };
        ComboBox Combo(params string[] items) { var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, BackColor = Panel2, ForeColor = Fg, FlatStyle = FlatStyle.Flat }; c.Items.AddRange(items); return c; }
        DateTimePicker Time(string hhmm)
        {
            var p = new DateTimePicker { Format = DateTimePickerFormat.Time, ShowUpDown = true, Width = 110 };
            p.Value = DateTime.Today + (TimeSpan.TryParse(hhmm, out var t) ? t : TimeSpan.FromHours(17));
            return p;
        }
        NumericUpDown Offset(int v) => new() { Minimum = -180, Maximum = 180, Value = Math.Clamp(v, -180, 180), Width = 60, BackColor = Panel2, ForeColor = Fg };

        var enabled = Check("Turn this zone on and off on a schedule"); enabled.Checked = sc.Enabled; flow.Controls.Add(enabled);

        var onMode = Combo("At sunset", "At a set time"); onMode.SelectedIndex = sc.OnMode == "sunset" ? 0 : 1;
        var onTime = Time(sc.OnTime); var onOff = Offset(sc.OnOffsetMinutes);
        flow.Controls.Add(Row(Lbl("On:", 40), onMode, onTime, Lbl("offset (min)"), onOff));
        var offMode = Combo("At a set time", "At sunrise"); offMode.SelectedIndex = sc.OffMode == "sunrise" ? 1 : 0;
        var offTime = Time(sc.OffTime); var offOff = Offset(sc.OffOffsetMinutes);
        flow.Controls.Add(Row(Lbl("Off:", 40), offMode, offTime, Lbl("offset (min)"), offOff));
        void SyncTimes() { onTime.Enabled = onMode.SelectedIndex == 1; offTime.Enabled = offMode.SelectedIndex == 0; }
        onMode.SelectedIndexChanged += (_, _) => SyncTimes(); offMode.SelectedIndexChanged += (_, _) => SyncTimes(); SyncTimes();
        flow.Controls.Add(new Label { AutoSize = true, ForeColor = Dim, MaximumSize = new Size(560, 0),
            Text = "Offset moves the time, e.g. -15 = 15 minutes before sunset. When the zone turns off, its lights switch off once " +
                   "and are then left alone, so your Hue app and automations work normally until it turns back on." });

        // location for sunset / sunrise (never sent anywhere)
        flow.Controls.Add(Header("Location (for sunset and sunrise)"));
        var city = Combo(new[] { "(choose nearest city)" }.Concat(Cities.All.Select(c => c.Name)).ToArray()); city.Width = 230;
        var lat = new TextBox { Width = 80, BackColor = Panel2, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle, Text = _s.Latitude?.ToString("0.###") ?? "" };
        var lon = new TextBox { Width = 80, BackColor = Panel2, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle, Text = _s.Longitude?.ToString("0.###") ?? "" };
        int ci = Array.FindIndex(Cities.All, c => c.Name == _s.LocationName); city.SelectedIndex = ci + 1;
        city.SelectedIndexChanged += (_, _) =>
        {
            if (city.SelectedIndex <= 0) return;
            var c = Cities.All[city.SelectedIndex - 1];
            lat.Text = c.Lat.ToString("0.###"); lon.Text = c.Lon.ToString("0.###");
        };
        flow.Controls.Add(Row(city, Lbl("lat"), lat, Lbl("lon"), lon));
        var sunInfo = new Label { AutoSize = true, ForeColor = Accent };
        void ShowSun()
        {
            if (double.TryParse(lat.Text, out var la) && double.TryParse(lon.Text, out var lo))
                sunInfo.Text = $"Today: sunset {Scheduler.Sun(DateTime.Today, la, lo, true):h:mm tt}, sunrise tomorrow {Scheduler.Sun(DateTime.Today.AddDays(1), la, lo, false):h:mm tt}";
            else sunInfo.Text = "Pick a city or type latitude/longitude to use sunset and sunrise.";
        }
        lat.TextChanged += (_, _) => ShowSun(); lon.TextChanged += (_, _) => ShowSun(); ShowSun();
        flow.Controls.Add(sunInfo);

        // effect by date
        flow.Controls.Add(Header("Effect by date"));
        var seasons = Check("Switch effect by date (first matching row wins; other dates use the zone's own effect)");
        seasons.Checked = sc.SeasonsEnabled; flow.Controls.Add(seasons);
        var grid = new DataGridView
        {
            Width = 560, Height = 200, BackgroundColor = Panel2, ForeColor = Color.Black, AllowUserToAddRows = true, AllowUserToDeleteRows = true,
            RowHeadersWidth = 24, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None
        };
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "From (MM-DD)", FillWeight = 18 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "To (MM-DD)", FillWeight = 18 });
        // effects as a list (several = rotate through them); edit with "Pick effects…" or type names separated by commas
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Effects (rotates if several)", FillWeight = 64 });
        foreach (var r in sc.Seasons) grid.Rows.Add(r.From, r.To, string.Join(", ", r.Effects.Count > 0 ? r.Effects : new List<string> { r.Effect }));
        flow.Controls.Add(grid);
        flow.Controls.Add(Btn("Pick effects for the selected row…", (_, _) =>
        {
            var row = grid.CurrentRow;
            if (row == null) return;
            if (row.IsNewRow) { int i = grid.Rows.Add("01-01", "01-01", ""); row = grid.Rows[i]; }
            var picked = PickEffects(dlg, $"Effects for {row.Cells[0].Value}–{row.Cells[1].Value}", ParseEffects(row.Cells[2].Value as string));
            if (picked != null) row.Cells[2].Value = string.Join(", ", picked);
        }));

        // everyday rotation + rotation speed
        flow.Controls.Add(Header("Rotation"));
        var everyday = new List<string>(sc.Rotation);
        var everydayLbl = new Label { AutoSize = true, ForeColor = Dim, MaximumSize = new Size(560, 0) };
        void ShowEveryday() => everydayLbl.Text = everyday.Count == 0
            ? $"Other dates: the zone's own effect ({sec.Effect})."
            : "Other dates rotate: " + string.Join(", ", everyday);
        ShowEveryday();
        flow.Controls.Add(everydayLbl);
        flow.Controls.Add(Btn("Pick everyday rotation…", (_, _) =>
        {
            var picked = PickEffects(dlg, "Everyday rotation (leave empty to use the zone's own effect)", everyday);
            if (picked != null) { everyday = picked; ShowEveryday(); }
        }));
        var rotMin = new NumericUpDown { Minimum = 1, Maximum = 240, Value = Math.Clamp(sc.RotateMinutes, 1, 240), Width = 60, BackColor = Panel2, ForeColor = Fg };
        flow.Controls.Add(Row(Lbl("Switch to the next effect every"), rotMin, Lbl("minutes")));

        var ok = Btn("Save", (_, _) => dlg.DialogResult = DialogResult.OK);
        flow.Controls.Add(ok);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        sc.Enabled = enabled.Checked;
        sc.OnMode = onMode.SelectedIndex == 0 ? "sunset" : "time"; sc.OnTime = onTime.Value.ToString("HH:mm"); sc.OnOffsetMinutes = (int)onOff.Value;
        sc.OffMode = offMode.SelectedIndex == 1 ? "sunrise" : "time"; sc.OffTime = offTime.Value.ToString("HH:mm"); sc.OffOffsetMinutes = (int)offOff.Value;
        sc.SeasonsEnabled = seasons.Checked;
        sc.Seasons = grid.Rows.Cast<DataGridViewRow>()
            .Where(r => !r.IsNewRow && r.Cells[0].Value is string && ParseEffects(r.Cells[2].Value as string).Count > 0)
            .Select(r =>
            {
                var fx = ParseEffects(r.Cells[2].Value as string);
                return new SeasonRule { From = ((string)r.Cells[0].Value).Trim(), To = ((string?)r.Cells[1].Value ?? (string)r.Cells[0].Value).Trim(), Effect = fx[0], Effects = fx };
            })
            .ToList();
        sc.Rotation = everyday;
        sc.RotateMinutes = (int)rotMin.Value;
        if (double.TryParse(lat.Text, out var la2) && double.TryParse(lon.Text, out var lo2)) { _s.Latitude = la2; _s.Longitude = lo2; }
        _s.LocationName = city.SelectedIndex > 0 ? Cities.All[city.SelectedIndex - 1].Name : "";
        _changed();
        _engine.RecheckSchedules();
    }

    /// <summary>"Christmas, Candy Cane" → known effect names (case-insensitive, unknown names dropped).</summary>
    static List<string> ParseEffects(string? text) => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(n => EffectRegistry.All.FirstOrDefault(e => e.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Name)
        .OfType<string>().Distinct().ToList();

    /// <summary>Tick-list of every effect (grouped like the Effects tab). Returns the ticked ones, or null if cancelled.</summary>
    List<string>? PickEffects(IWin32Window owner, string title, List<string> current)
    {
        using var dlg = new Form
        {
            Text = title, BackColor = Bg, ForeColor = Fg, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
            MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12)
        };
        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        dlg.Controls.Add(flow);
        flow.Controls.Add(new Label { AutoSize = true, ForeColor = Dim, Text = "Tick the effects to rotate through (they run in this list's order)." });
        var list = new CheckedListBox { Width = 380, Height = 420, BackColor = Panel2, ForeColor = Fg, BorderStyle = BorderStyle.None, CheckOnClick = true, IntegralHeight = false };
        foreach (var grp in EffectRegistry.All.GroupBy(e => e.Category).OrderBy(g => Array.IndexOf(EffectRegistry.CategoryOrder, g.Key)))
            foreach (var (name, cat) in grp) list.Items.Add(new PickItem(name, cat), current.Contains(name));
        flow.Controls.Add(list);
        var ok = Btn("OK", (_, _) => dlg.DialogResult = DialogResult.OK);
        flow.Controls.Add(ok); dlg.AcceptButton = ok;
        if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
        return list.CheckedItems.Cast<PickItem>().Select(p => p.Name).ToList();
    }
    sealed record PickItem(string Name, string Category) { public override string ToString() => $"{Name}    ·  {Category}"; }

    string? Prompt(string title, string text, string value)
    {
        using var dlg = new Form { Text = title, BackColor = Bg, ForeColor = Fg, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(380, 120) };
        var lbl = new Label { Text = text, AutoSize = true, Location = new Point(12, 12) };
        var box = new TextBox { Text = value, Location = new Point(12, 40), Width = 350, BackColor = Panel2, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle };
        var ok = Btn("OK", (_, _) => dlg.DialogResult = DialogResult.OK); ok.Location = new Point(290, 76);
        dlg.Controls.AddRange(new Control[] { lbl, box, ok });
        dlg.AcceptButton = ok;
        return dlg.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    Control BuildDevicesPage()
    {
        var page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        _devices.BackColor = Panel2; _devices.ForeColor = Fg;
        var side = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 150, FlowDirection = FlowDirection.TopDown, Padding = new Padding(10, 0, 0, 0) };
        side.Controls.Add(Btn("▲ Move up", (_, _) => MoveDevice(-1)));
        side.Controls.Add(Btn("▼ Move down", (_, _) => MoveDevice(1)));
        side.Controls.Add(Btn("⟳ Rescan", (_, _) => _engine.Rescan()));
        side.Controls.Add(Btn("LED counts…", (_, _) => EditZoneSizes()));
        side.Controls.Add(new Label { Text = "Zone:", AutoSize = true, Margin = new Padding(3, 14, 3, 0) });
        _devSection.BackColor = Panel2; _devSection.ForeColor = Fg;
        _devSection.SelectedIndexChanged += (_, _) => { if (!_syncing) AssignSelectedDevice(_devSection.SelectedIndex); };
        side.Controls.Add(_devSection);
        _devices.SelectedIndexChanged += (_, _) =>
        {
            if (_devices.SelectedItem is not DeviceItem it) return;
            bool was = _syncing; _syncing = true; _devSection.SelectedIndex = _s.SectionOf(it.Entry.Key); _syncing = was;
        };
        var info = new Label
        {
            Dock = DockStyle.Top, Height = 44, ForeColor = Dim,
            Text = "Tick the devices PrismLight should control. Unticked devices are left alone.\nOrder = the path flowing effects take (e.g. RAM → motherboard → GPU → AIO → case fans → keyboard → mouse)."
        };
        _devices.ItemCheck += (_, e) =>
        {
            if (_syncing) return;
            var key = ((DeviceItem)_devices.Items[e.Index]).Entry.Key;
            _s.DisabledDevices.Remove(key);
            if (e.NewValue == CheckState.Unchecked) _s.DisabledDevices.Add(key);
            _changed();
        };
        page.Controls.Add(_devices); page.Controls.Add(side); page.Controls.Add(info);
        return page;
    }

    Control BuildHuePage()
    {
        var page = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16), AutoScroll = true };
        page.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Dim,
            Text = "Pick one of your zones below and tick the Hue rooms that belong to it. Entertainment areas stream smoothly like Hue Sync (one at a time); " +
                   "rooms and zones update more slowly, so they suit calm effects."
        });
        page.Controls.Add(Header("Hue Bridge"));
        var row = new FlowLayoutPanel { AutoSize = true };
        _hueIp.BackColor = Panel2; _hueIp.ForeColor = Fg; _hueIp.BorderStyle = BorderStyle.FixedSingle;
        row.Controls.Add(new Label { Text = "Bridge IP:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        row.Controls.Add(_hueIp);
        row.Controls.Add(Btn("Find bridge", async (_, _) =>
        {
            _hueMsg.Text = "Searching…";
            var ips = await HueOutput.DiscoverAsync();
            if (ips.Count > 0) { _hueIp.Text = ips[0]; _s.HueBridgeIp = ips[0]; _changed(); _hueMsg.Text = "Found bridge at " + ips[0] + ". Now press the round button on the bridge, then click Pair."; }
            else _hueMsg.Text = "No bridge found automatically. Type its IP (shown in the Hue app → Settings → Bridges).";
        }));
        row.Controls.Add(Btn("Pair", async (_, _) =>
        {
            _s.HueBridgeIp = _hueIp.Text.Trim();
            try
            {
                // keep trying for 60 s so the bridge button can be pressed before or after clicking Pair
                (string, string)? keys = null;
                Exception? last = null;
                for (int i = 60; i > 0 && keys == null; i -= 2)
                {
                    _hueMsg.Text = $"Press the round button on your Hue Bridge now… ({i} s)";
                    try { keys = await HueOutput.PairAsync(_s.HueBridgeIp); }
                    catch (Exception ex) { last = ex; await Task.Delay(2000); }
                }
                if (keys == null) throw last ?? new TimeoutException("timed out");
                (_s.HueAppKey, _s.HueClientKey) = keys.Value;
                _changed();
                _hueMsg.Text = _s.HueClientKey != "" ? "Paired, with Entertainment streaming enabled. Tick rooms and areas below."
                                                     : "Paired (this bridge didn't provide a streaming key, so everything uses normal updates).";
                await LoadHueGroups();
            }
            catch (Exception ex) { _hueMsg.Text = "Pairing failed: " + ex.Message + " — press the bridge button, then click Pair within 30 seconds."; }
        }));
        page.Controls.Add(row);
        page.Controls.Add(_hueMsg);
        if (_s.HueAppKey != "" && _s.HueClientKey == "")
            _hueMsg.Text = "To stream entertainment areas smoothly, press the button on the bridge and click Pair again.";

        page.Controls.Add(Header("Zone"));
        var zp = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _hueZonePick.BackColor = Panel2; _hueZonePick.ForeColor = Fg;
        _hueZonePick.SelectedIndexChanged += (_, _) => { if (_syncing) return; _sec = _hueZonePick.SelectedIndex + 1; RefreshSectionLists(); SyncFromSettings(); ShowZone(); };
        zp.Controls.Add(_hueZonePick);
        zp.Controls.Add(Btn("+ New zone", (_, _) => { NewSection(); ShowZone(); }));
        page.Controls.Add(zp);
        page.Controls.Add(_zoneInfo);
        _hueRooms.BackColor = Panel2; _hueRooms.ForeColor = Fg;
        _hueRooms.ItemCheck += (_, e) =>
        {
            if (_syncing) return; // ticks made while the list is being filled are not user changes
            if (!_userTick) { e.NewValue = e.CurrentValue; return; } // e.g. Windows toggling on a second click of the name
            if (e.Index < 0 || e.Index >= _hueRooms.Items.Count) return;
            // which room, and for which zone, is decided now: the list may be rebuilt before the change runs
            var g = ((HueGroupItem)_hueRooms.Items[e.Index]).Group; int zone = _sec;
            bool on = e.NewValue == CheckState.Checked;
            BeginInvoke(() => SetRoomInZone(g, zone, on));
        };
        // only a click on the tick box changes membership; clicking a room's name just selects it (to read or flash it)
        _hueRooms.MouseDown += (_, e) =>
        {
            int i = _hueRooms.IndexFromPoint(e.Location);
            if (i < 0 || e.Button != MouseButtons.Left) return;
            int box = SystemInformation.MenuCheckSize.Width + 6;
            if (e.X <= _hueRooms.GetItemRectangle(i).Left + box) BeginInvoke(() => ToggleRoom(i));
        };
        _hueRooms.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Space || _hueRooms.SelectedIndex < 0) return;
            e.Handled = e.SuppressKeyPress = true;
            ToggleRoom(_hueRooms.SelectedIndex);
        };
        _hueRooms.SelectedIndexChanged += (_, _) => ShowRoomDetails();
        page.Controls.Add(_hueRooms);
        var fr = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        fr.Controls.Add(Btn("Flash selected room", async (_, _) =>
        {
            if (_hueRooms.SelectedItem is not HueGroupItem it) { _zoneWarn.Text = "Click a room in the list first."; return; }
            _zoneWarn.Text = "Blinking " + it.Group.Name + "…";
            try { await HueOutput.FlashGroupAsync(_s.HueBridgeIp, _s.HueAppKey, it.Group.Id); } catch { }
            ShowRoomDetails();
        }));
        page.Controls.Add(fr);
        page.Controls.Add(_zoneWarn);
        page.Controls.Add(_zoneSummary);

        page.Controls.Add(Btn("Reload from bridge", async (_, _) => await LoadHueGroups()));
        _hueOn.CheckedChanged += (_, _) => { if (!_syncing) { _s.HueEnabled = _hueOn.Checked; _changed(); } };
        page.Controls.Add(_hueOn);
        page.Controls.Add(_hueStatus);
        if (_s.HueAppKey != "") _ = LoadHueGroups();
        return page;
    }

    // ───────── Philips Hue tab: pick one of YOUR zones, tick the Hue rooms that belong to it ─────────
    readonly ComboBox _hueZonePick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, FlatStyle = FlatStyle.Flat };
    readonly CheckedListBox _hueRooms = new() { Width = 600, Height = 220, BorderStyle = BorderStyle.None, CheckOnClick = false, IntegralHeight = false };
    bool _userTick; // set only while a real click on a tick box (or Space) is changing a room's tick
    readonly Label _zoneInfo = new() { AutoSize = true, ForeColor = Dim, Margin = new Padding(3, 6, 3, 3), MaximumSize = new Size(600, 0), UseMnemonic = false };
    readonly Label _zoneWarn = new() { AutoSize = true, ForeColor = Color.FromArgb(255, 190, 80), MaximumSize = new Size(600, 0), UseMnemonic = false };
    readonly Label _zoneSummary = new() { AutoSize = true, ForeColor = Accent, MaximumSize = new Size(600, 0), Margin = new Padding(3, 10, 3, 3), UseMnemonic = false };
    List<HueGroup> _zones = new();

    void ShowZone()
    {
        bool was = _syncing; _syncing = true;
        int keepSel = _hueRooms.SelectedIndex;
        _hueRooms.Items.Clear();
        if (_s.Sections.Count == 0) _zoneInfo.Text = "You haven't built any zones yet. Click + New zone to create one, then tick its Hue rooms here.";
        else if (_s.HueAppKey == "") _zoneInfo.Text = "Pair your Hue Bridge above to see its rooms.";
        else
        {
            _zoneInfo.Text = $"Tick the Hue rooms, zones and entertainment areas that belong to \"{SectionName(_sec)}\". " +
                             "Entertainment areas stream smoothly; rooms and zones update more slowly.";
            foreach (var g in _zones)
            {
                int owner = _s.HueGroups.Contains(g.Id) ? _s.SectionOf(g.Key) : 0;
                string usedBy = owner > 0 && owner != _sec ? SectionName(owner) : "";
                _hueRooms.Items.Add(new HueGroupItem(g, _s.HueClientKey != "", usedBy), owner == _sec && _sec > 0);
            }
            if (keepSel >= 0 && keepSel < _hueRooms.Items.Count) _hueRooms.SelectedIndex = keepSel;
        }
        _hueRooms.Enabled = _s.Sections.Count > 0;
        var used = _zones.Where(z => _s.HueGroups.Contains(z.Id) && _s.SectionOf(z.Key) > 0)
                         .Select(z => $"{z.Name} → {SectionName(_s.SectionOf(z.Key))}").ToList();
        _zoneSummary.Text = used.Count == 0 ? "No Hue rooms are in a zone yet." : "In zones:  " + string.Join("   ·   ", used);
        _syncing = was;
        ShowRoomDetails();
    }

    void ShowRoomDetails()
    {
        if (_hueRooms.SelectedItem is not HueGroupItem it) { _zoneWarn.Text = ""; return; }
        var g = it.Group;
        string lights = string.Join(", ", g.Lights.Select(l => g.LightNames.GetValueOrDefault(l, "Light " + l)));
        string warn = OverlapText(g);
        _zoneWarn.Text = $"{g.Name}: {lights}" + (warn == "" ? "" : "\n" + warn) +
                         (it.UsedBy != "" ? $"\nThis room is in zone \"{it.UsedBy}\"; ticking it here moves it to \"{SectionName(_sec)}\"." : "");
    }

    /// <summary>Warns when some of a room's lights are already run by another room (first in the device order wins).</summary>
    string OverlapText(HueGroup g)
    {
        var owner = new Dictionary<string, HueGroup>();
        foreach (var z in _zones.Where(z => _s.HueGroups.Contains(z.Id))
                                .OrderBy(z => { int o = _s.DeviceOrder.IndexOf(z.Key); return o < 0 ? int.MaxValue : o; }))
            foreach (var l in z.Lights) owner.TryAdd(l, z);
        var others = g.Lights.Where(l => owner.TryGetValue(l, out var o) && o.Id != g.Id).Select(l => owner[l].Name).Distinct().ToList();
        int shared = g.Lights.Count(l => owner.TryGetValue(l, out var o) && o.Id != g.Id);
        if (shared == 0) return "";
        return shared == g.Lights.Count
            ? $"⚠ All of its lights are already run by {string.Join(", ", others)}."
            : $"⚠ {shared} of its {g.Lights.Count} lights are run by {string.Join(", ", others)}.";
    }

    void ToggleRoom(int i)
    {
        if (i < 0 || i >= _hueRooms.Items.Count) return;
        _userTick = true;
        try { _hueRooms.SetItemChecked(i, !_hueRooms.GetItemChecked(i)); }
        finally { _userTick = false; }
    }

    void SetRoomInZone(HueGroup g, int zone, bool inZone)
    {
        if (zone == 0 || zone > _s.Sections.Count) return;
        bool already = _s.HueGroups.Contains(g.Id) && _s.SectionOf(g.Key) == zone;
        if (already == inZone) return; // nothing changed
        if (inZone)
        {
            int owner = _s.HueGroups.Contains(g.Id) ? _s.SectionOf(g.Key) : 0;
            if (owner > 0 && owner != zone && MessageBox.Show(this,
                    $"\"{g.Name}\" is in zone \"{SectionName(owner)}\". Move it to \"{SectionName(zone)}\"?", "PrismLight",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            { ShowZone(); return; } // put the tick back the way it was
            if (!_s.HueGroups.Contains(g.Id)) _s.HueGroups.Add(g.Id);
            AssignToSection(g.Key, zone);
            _s.HueEnabled = true;
        }
        else
        {
            _s.HueGroups.Remove(g.Id);                                       // hand it back to the Hue app
            foreach (var sec in _s.Sections) sec.Devices.Remove(g.Key);
        }
        _changed(); RefreshDevices();
        ShowZone();
    }

    async Task LoadHueGroups()
    {
        if (_s.HueAppKey == "" || _s.HueBridgeIp == "") return;
        try
        {
            var groups = await HueOutput.LoadGroupsAsync(_s.HueBridgeIp, _s.HueAppKey);
            var lights = await HueOutput.ListLightsAsync(_s.HueBridgeIp, _s.HueAppKey);
            _syncing = true;
            _zones = groups;
            _syncing = false;
            ShowZone();
            if (groups.Count == 0) _hueMsg.Text = "No rooms or zones with colour lights found on that bridge.";
        }
        catch (Exception ex) { _syncing = false; _hueMsg.Text = "Couldn't reach the bridge: " + ex.Message; }
    }

    Control BuildSettingsPage()
    {
        var page = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
        page.Controls.Add(Header("OpenRGB (the hardware layer PrismLight talks to)"));
        var row = new FlowLayoutPanel { AutoSize = true };
        _orgbPath.BackColor = Panel2; _orgbPath.ForeColor = Fg; _orgbPath.BorderStyle = BorderStyle.FixedSingle;
        _orgbPath.TextChanged += (_, _) => { if (!_syncing) { _s.OpenRgbExePath = _orgbPath.Text.Trim(); _changed(); } };
        row.Controls.Add(_orgbPath);
        row.Controls.Add(Btn("Browse…", (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "OpenRGB.exe|OpenRGB.exe", Title = "Find OpenRGB.exe" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _orgbPath.Text = dlg.FileName;
        }));
        page.Controls.Add(row);
        page.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(620, 0), ForeColor = Dim, Text = "If set, PrismLight starts OpenRGB as a hidden background server automatically, so you never need to open OpenRGB's own window." });
        page.Controls.Add(Header("Frame rate (lower = lighter on USB/CPU)"));
        _fps.BackColor = Panel2; _fps.ForeColor = Fg;
        _fps.ValueChanged += (_, _) => { if (!_syncing) { _s.Fps = (int)_fps.Value; _changed(); } };
        page.Controls.Add(_fps);
        page.Controls.Add(Header("Startup"));
        _startup.Checked = Startup.Enabled;
        _startup.CheckedChanged += (_, _) => Startup.Enabled = _startup.Checked;
        page.Controls.Add(_startup);
        return page;
    }

    // ───────── sync / helpers ─────────

    // ───────── Screen Sync panel (shown when the section runs Screen Ambient) ─────────
    readonly FlowLayoutPanel _screenPanel = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 10) };
    readonly List<Button> _levelBtns = new();
    readonly TrackBar _resp = Slider(0, 100), _boost = Slider(0, 100), _dyn = Slider(0, 100), _flash = Slider(0, 100);
    readonly ComboBox _display = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, FlatStyle = FlatStyle.Flat };

    Control BuildScreenPanel()
    {
        var ss = _s.ScreenSync;
        _screenPanel.Controls.Add(Header("Screen Sync intensity"));
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        foreach (var level in ScreenSync.Levels)
        {
            var b = Btn(level, (_, _) => { _s.ScreenSync.ApplyPreset(level); SyncFromSettings(); _changed(); });
            b.AutoSize = true; b.MinimumSize = new Size(90, 0);
            _levelBtns.Add(b); row.Controls.Add(b);
        }
        _screenPanel.Controls.Add(row);
        _screenPanel.Controls.Add(new Label { AutoSize = true, ForeColor = Dim, MaximumSize = new Size(470, 0),
            Text = "Subtle = slow, soft glow. Intense = instant, vivid, dark scenes go dark and bright moments flash. Fine-tune below." });
        void Fine(string label, TrackBar bar, Action<int> set)
        {
            bar.Width = 300;
            _screenPanel.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
            _screenPanel.Controls.Add(bar);
            bar.ValueChanged += (_, _) => { if (_syncing) return; set(bar.Value); _s.ScreenSync.Intensity = "Custom"; SyncLevelButtons(); _changed(); };
        }
        Fine("Responsiveness (slow fades ↔ follows every frame)", _resp, v => _s.ScreenSync.Responsiveness = v);
        Fine("Colour boost (true colours ↔ vivid)", _boost, v => _s.ScreenSync.ColourBoost = v);
        Fine("Brightness dynamics (steady glow ↔ dark stays dark, bright blazes)", _dyn, v => _s.ScreenSync.Dynamics = v);
        Fine("Flash on bright moments (off ↔ big flashes)", _flash, v => _s.ScreenSync.Flash = v);
        _screenPanel.Controls.Add(new Label { Text = "Display to follow", AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        _display.BackColor = Panel2; _display.ForeColor = Fg;
        _display.SelectedIndexChanged += (_, _) => { if (_syncing) return; _s.ScreenSync.Display = _display.SelectedIndex - 1; _changed(); };
        _screenPanel.Controls.Add(_display);
        return _screenPanel;
    }

    void SyncLevelButtons()
    {
        foreach (var b in _levelBtns)
        {
            bool on = b.Text == _s.ScreenSync.Intensity;
            b.BackColor = on ? Accent : Panel2; b.ForeColor = on ? Color.Black : Fg;
        }
    }

    void SyncScreenPanel()
    {
        bool was = _syncing; _syncing = true;
        var ss = _s.ScreenSync;
        _screenPanel.Visible = L.Effect.StartsWith("Screen Ambient", StringComparison.Ordinal);
        _resp.Value = Math.Clamp(ss.Responsiveness, 0, 100); _boost.Value = Math.Clamp(ss.ColourBoost, 0, 100);
        _dyn.Value = Math.Clamp(ss.Dynamics, 0, 100); _flash.Value = Math.Clamp(ss.Flash, 0, 100);
        _display.Items.Clear(); _display.Items.Add("Primary display"); _display.Items.AddRange(ScreenSampler.DisplayNames());
        _display.SelectedIndex = Math.Clamp(ss.Display + 1, 0, _display.Items.Count - 1);
        SyncLevelButtons();
        _syncing = was;
    }

    public void SyncFromSettings()
    {
        if (InvokeRequired) { BeginInvoke(SyncFromSettings); return; }
        _syncing = true;
        foreach (ListViewItem it in _effects.Items) it.Selected = it.Text == L.Effect;
        _speed.Value = Math.Clamp(L.Speed, 1, 100);
        _bright.Value = Math.Clamp(L.Brightness, 0, 100);
        _c1.BackColor = Color.FromArgb(L.Color1); _c2.BackColor = Color.FromArgb(L.Color2);
        _c1.ForeColor = Contrast(_c1.BackColor); _c2.ForeColor = Contrast(_c2.BackColor);
        _reverse.Checked = L.ReverseDirection;
        _repeat.Checked = L.RepeatPerDevice;
        _active.Checked = L.Active;
        // nothing to edit until a zone exists
        _effects.Enabled = _sec > 0; _active.Enabled = _sec > 0;
        if (_rightPanel != null) _rightPanel.Enabled = _sec > 0;
        SyncScreenPanel();
        _hueIp.Text = _s.HueBridgeIp; _hueOn.Checked = _s.HueEnabled;
        _orgbPath.Text = _s.OpenRgbExePath; _fps.Value = Math.Clamp(_s.Fps, 5, 60);
        _syncing = false;
    }

    void RefreshDevices()
    {
        // grow the preview so every device and Hue group gets a readable row
        float dpi = DeviceDpi / 96f;
        _preview.Height = (int)(Math.Clamp(14 + 17 * Math.Max(4, _engine.Devices.Count(d => !_s.DisabledDevices.Contains(d.Key))), 120, 300) * dpi);
        _syncing = true;
        // unknown devices go to the end in the engine's own order (OpenRGB devices, then Hue groups)
        var devs = _engine.Devices.Select((d, i) => (d, i))
            .OrderBy(x => { int o = _s.DeviceOrder.IndexOf(x.d.Key); return o < 0 ? 1000 + x.i : o; }).Select(x => x.d).ToList();
        _devices.Items.Clear();
        foreach (var d in devs) _devices.Items.Add(new DeviceItem(d, _s.SectionOf(d.Key) == 0 ? "" : SectionName(_s.SectionOf(d.Key))), !_s.DisabledDevices.Contains(d.Key));
        _syncing = false;
        _s.DeviceOrder = devs.Select(d => d.Key).Union(_s.DeviceOrder).ToList(); // remember devices that are temporarily missing
    }

    void MoveDevice(int dir)
    {
        int i = _devices.SelectedIndex, j = i + dir;
        if (i < 0 || j < 0 || j >= _devices.Items.Count) return;
        _syncing = true;
        var item = _devices.Items[i]; bool chk = _devices.GetItemChecked(i);
        _devices.Items.RemoveAt(i); _devices.Items.Insert(j, item); _devices.SetItemChecked(j, chk);
        _devices.SelectedIndex = j;
        _syncing = false;
        var visible = _devices.Items.Cast<DeviceItem>().Select(d => d.Entry.Key).ToList();
        _s.DeviceOrder = visible.Concat(_s.DeviceOrder.Except(visible)).ToList();
        _changed();
    }

    void PickColor(bool first)
    {
        using var dlg = new ColorDialog { FullOpen = true, Color = Color.FromArgb(first ? L.Color1 : L.Color2) };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (first) L.Color1 = dlg.Color.ToArgb(); else L.Color2 = dlg.Color.ToArgb();
        SyncFromSettings(); _changed();
    }

    void AddTab(string name, Control page)
    {
        int idx = _tabList.Count;
        var b = new Button { Text = name, AutoSize = true, FlatStyle = FlatStyle.Flat, Height = 30, Padding = new Padding(10, 0, 10, 0), Margin = new Padding(0, 0, 4, 0) };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => SelectTab(idx);
        _tabs.Controls.Add(b);
        page.Visible = false; page.Dock = DockStyle.Fill;
        _pages.Controls.Add(page);
        _tabList.Add((b, page));
    }

    void SelectTab(int idx)
    {
        // Philips Hue tab: if its lists are empty (e.g. the bridge wasn't ready when the window opened), reload them
        if (idx < _tabList.Count && _tabList[idx].btn.Text == "Philips Hue" && _zones.Count == 0 && _s.HueAppKey != "") _ = LoadHueGroups();
        else if (idx < _tabList.Count && _tabList[idx].btn.Text == "Philips Hue") ShowZone();
        for (int i = 0; i < _tabList.Count; i++)
        {
            var (b, p) = _tabList[i];
            p.Visible = i == idx;
            b.BackColor = i == idx ? Accent : Panel2;
            b.ForeColor = i == idx ? Color.Black : Fg;
        }
    }

    static TrackBar Slider(int min, int max) => new() { Minimum = min, Maximum = max, TickStyle = TickStyle.None, Width = 420 };
    static CheckBox Check(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
    static Label Header(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(560, 0), Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(3, 14, 3, 4) };
    /// <summary>Lets the user say how many LEDs are on each ARGB header / strip channel (OpenRGB can't detect it).</summary>
    void EditZoneSizes()
    {
        var zones = _engine.ResizableZones;
        using var dlg = new Form
        {
            Text = "LED counts for headers and channels", BackColor = Bg, ForeColor = Fg, Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12)
        };
        var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        flow.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(460, 0), ForeColor = Dim,
            Text = zones.Count == 0 ? "No resizable headers found (is OpenRGB connected?)."
                : "Set how many LEDs are plugged into each header (0 = nothing plugged in). Too many is harmless; " +
                  "too few leaves the end of the strip dark. Typical: one ARGB fan ≈ 8–12 LEDs, strips ≈ 15–60."
        });
        var inputs = new List<(string key, NumericUpDown box)>();
        foreach (var (key, device, zone, count, max) in zones)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            row.Controls.Add(new Label { Text = $"{device} — {zone}", AutoSize = false, Width = 360, Height = 26, TextAlign = ContentAlignment.MiddleLeft });
            var box = new NumericUpDown { Minimum = 0, Maximum = max, Value = Math.Min(count, max), Width = 70, BackColor = Panel2, ForeColor = Fg };
            row.Controls.Add(box);
            flow.Controls.Add(row);
            inputs.Add((key, box));
        }
        var ok = Btn("Save", (_, _) => dlg.DialogResult = DialogResult.OK);
        flow.Controls.Add(ok);
        dlg.Controls.Add(flow);
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        foreach (var (key, box) in inputs) _s.ZoneSizes[key] = (int)box.Value;
        _changed();
    }

    static Button Btn(string text, EventHandler onClick)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Panel2, ForeColor = Fg, Height = 30, Margin = new Padding(3) };
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 85);
        b.Click += onClick;
        return b;
    }
    static void StyleColorButton(Button b, string text)
    {
        b.Text = text; b.Width = 110; b.Height = 34; b.FlatStyle = FlatStyle.Flat; b.Margin = new Padding(3);
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 85);
    }
    static Color Contrast(Color c) => c.R * 0.3 + c.G * 0.59 + c.B * 0.11 > 140 ? Color.Black : Color.White;

    sealed record DeviceItem(DeviceEntry Entry, string Section)
    {
        public override string ToString() => $"{Entry.Name}   ·  {Entry.Type}, {Entry.LedCount} LEDs" + (Section == "" ? "" : $"   →  {Section}");
    }

    void AssignSelectedDevice(int section)
    {
        if (_devices.SelectedItem is not DeviceItem it || section < 0) return;
        foreach (var sec in _s.Sections) sec.Devices.Remove(it.Entry.Key);
        if (section > 0) _s.Sections[section - 1].Devices.Add(it.Entry.Key);
        int keep = _devices.SelectedIndex;
        _changed(); RefreshDevices();
        if (keep >= 0 && keep < _devices.Items.Count) _devices.SelectedIndex = keep;
    }
    sealed record HueItem(string Id, string Name) { public override string ToString() => Name; }
    sealed record HueGroupItem(HueGroup Group, bool CanStream, string UsedBy = "")
    {
        public override string ToString() => $"{Group.Label}  ({Group.Lights.Count} lights)" + (UsedBy == "" ? "" : $"   ✓ {UsedBy}");
    }
}

/// <summary>Live preview of every controlled device — handy for picking effects (and testing without hardware).</summary>
sealed class PreviewPanel : Panel
{
    readonly Engine _engine;
    readonly Font _label = new("Segoe UI", 8.5f);
    readonly Func<int, string> _sectionName;
    public PreviewPanel(Engine engine, Func<int, string> sectionName)
    {
        _engine = engine; _sectionName = sectionName; DoubleBuffered = true; BackColor = Color.FromArgb(12, 12, 16);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var (leds, colors) = _engine.Preview;
        var g = e.Graphics;
        if (leds.Length == 0 || colors.Length != leds.Length)
        {
            TextRenderer.DrawText(g, "No devices yet — waiting for OpenRGB / Hue.", Font, ClientRectangle, Color.Gray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        // one horizontal row of swatches per device group
        var groups = leds.Select((l, i) => (l, i)).GroupBy(x => x.l.Order).OrderBy(x => x.Key).ToList();
        float rowH = Math.Min(24, (Height - 10f) / groups.Count);
        float labelW = 0, y = 5;
        var names = _engine.Devices.ToDictionary(d => d.Index, d => d.Name);
        foreach (var grp in groups)
        {
            int dev = grp.First().l.Device;
            string name = dev <= -100 && dev > -200 ? Engine.DemoNames[-100 - dev] : names.GetValueOrDefault(dev, "Device");
            var secMap = _engine.LedSection; int firstLed = grp.First().i;
            string sec = firstLed < secMap.Length ? _sectionName(secMap[firstLed]) : "";
            if (sec != "") name = "[" + sec + "] " + name;
            TextRenderer.DrawText(g, name, _label, new Rectangle(8, (int)y, 200, (int)rowH), Color.FromArgb(160, 160, 175), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            labelW = 210;
            var items = grp.ToList();
            float w = (Width - labelW - 10f) / items.Count;
            for (int k = 0; k < items.Count; k++)
            {
                var c = colors[items[k].i];
                using var br = new SolidBrush(Color.FromArgb((int)(c.R * 255), (int)(c.G * 255), (int)(c.B * 255)));
                g.FillRectangle(br, labelW + k * w, y + 2, Math.Max(1, w - (w > 4 ? 1 : 0)), rowH - 4);
            }
            y += rowH;
        }
    }
}
