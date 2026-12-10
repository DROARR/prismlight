using System.Text.Json;

namespace PrismLight;

/// <summary>Everything that defines how a group of lights looks. The Main section is the top-level Settings itself;
/// extra sections (e.g. "Outside") each carry their own.</summary>
public interface ILook
{
    string Effect { get; set; }
    int Speed { get; set; }
    int Brightness { get; set; }
    int Color1 { get; set; }
    int Color2 { get; set; }
    bool ReverseDirection { get; set; }
    bool RepeatPerDevice { get; set; }
    /// <summary>Off = PrismLight lets go of this section's lights entirely (Hue lights return to the Hue app).</summary>
    bool Active { get; set; }
}

/// <summary>A separately controlled group of lights (its own effect, colours, speed, brightness).</summary>
public sealed class Section : ILook
{
    public string Name { get; set; } = "Section";
    /// <summary>Device keys (OpenRGB "name|location" or "hue:<groupId>") that belong to this section.</summary>
    public List<string> Devices { get; set; } = new();
    public string Effect { get; set; } = "Rainbow Wave";
    public int Speed { get; set; } = 50;
    public int Brightness { get; set; } = 100;
    public int Color1 { get; set; } = unchecked((int)0xFFFF7A00);
    public int Color2 { get; set; } = unchecked((int)0xFF8A2BE2);
    public bool ReverseDirection { get; set; }
    public bool RepeatPerDevice { get; set; }
    public bool Active { get; set; } = true;
    public Schedule Schedule { get; set; } = new();
}

public sealed class Settings : ILook
{
    public string Effect { get; set; } = "Rainbow Wave";
    public int Speed { get; set; } = 50;          // 1..100
    public int Brightness { get; set; } = 100;    // 0..100
    public int Color1 { get; set; } = unchecked((int)0xFF00B4FF); // ARGB
    public int Color2 { get; set; } = unchecked((int)0xFFFF2BD6);
    public int Fps { get; set; } = 30;
    public bool ReverseDirection { get; set; }
    /// <summary>true = every device / Hue room runs the whole effect on its own; false = one effect flows across the chain.</summary>
    public bool RepeatPerDevice { get; set; }
    /// <summary>Main section on/off.</summary>
    public bool Active { get; set; } = true;

    /// <summary>Device keys (name + location) in the order effects should flow across them.</summary>
    public List<string> DeviceOrder { get; set; } = new();
    /// <summary>Device keys the user has switched off (left untouched by PrismLight).</summary>
    public List<string> DisabledDevices { get; set; } = new();
    /// <summary>LED counts for resizable zones (ARGB headers, strip channels), keyed "deviceKey|zoneName".
    /// OpenRGB can't detect what's plugged into a header, so PrismLight re-applies these on every connect.</summary>
    public Dictionary<string, int> ZoneSizes { get; set; } = new();
    /// <summary>Screen Ambient intensity, colour and display settings (like Hue Sync).</summary>
    public ScreenSync ScreenSync { get; set; } = new();
    /// <summary>true once settings use the zones model: only lights inside a zone are controlled (no "Main" catch-all).
    /// New installs start this way with no zones; older settings migrate once (Main becomes a zone named "PC").</summary>
    public bool ZonesV2 { get; set; }
    /// <summary>Extra sections, each run separately. Devices not in any of them belong to the Main section.</summary>
    public List<Section> Sections { get; set; } = new();
    /// <summary>Location for sunset/sunrise schedules (picked from a built-in city list or typed; never sent anywhere).</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string LocationName { get; set; } = "";

    /// <summary>Main (index 0) followed by the extra sections.</summary>
    public IEnumerable<ILook> AllLooks() { yield return this; foreach (var s in Sections) yield return s; }
    public ILook LookAt(int i) => i <= 0 || i > Sections.Count ? this : Sections[i - 1];
    /// <summary>Which section a device belongs to: 0 = Main, n = Sections[n-1].</summary>
    public int SectionOf(string deviceKey) { int i = Sections.FindIndex(s => s.Devices.Contains(deviceKey)); return i + 1; }

    // Philips Hue: when enabled, PrismLight drives the chosen Hue lights with the same effect.
    // (Leave off while the Hue Sync app is syncing — it owns those lights during a sync.)
    public bool HueEnabled { get; set; }
    public string HueBridgeIp { get; set; } = "";
    public string HueAppKey { get; set; } = "";
    public List<string> HueLights { get; set; } = new();
    /// <summary>Selected Hue rooms/zones/entertainment areas (bridge group ids). Each becomes a device in the chain.</summary>
    public List<string> HueGroups { get; set; } = new();
    /// <summary>Entertainment streaming key from pairing (empty = paired before streaming support; re-pair to get it).</summary>
    public string HueClientKey { get; set; } = "";

    public string OpenRgbHost { get; set; } = "127.0.0.1";
    public int OpenRgbPort { get; set; } = 6742;
    /// <summary>Optional path to OpenRGB.exe; if set, PrismLight starts it as a hidden server when needed.</summary>
    public string OpenRgbExePath { get; set; } = "";

    /// <summary>Settings live in Documents\PrismLight. AppData is avoided on purpose: when PrismLight is started from a
    /// sandboxed (MSIX-packaged) app, Windows silently redirects AppData to a private copy, so the PrismLight that
    /// Windows starts at sign-in would read different settings than the one you configured.</summary>
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PrismLight");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static string OldFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrismLight", "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Why the last Load fell back to defaults (null when it read fine).</summary>
    public static string? LoadError { get; private set; }

    public static Settings Load()
    {
        // one-time move from the old AppData location
        if (!File.Exists(FilePath) && File.Exists(OldFilePath))
            try { Directory.CreateDirectory(Folder); File.Copy(OldFilePath, FilePath); } catch { }
        return Load(FilePath);
    }

    public static string SettingsPath => FilePath;

    public static Settings Load(string path, bool strict = false)
    {
        LoadError = null;
        if (!File.Exists(path)) return new Settings { ZonesV2 = true, Active = false }; // fresh install: no zones
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), strict ? Strict : Read) ?? throw new JsonException("file is empty");
        }
        catch (Exception ex)
        {
            // Never lose settings: keep the unreadable file aside before defaults are used (and later saved).
            LoadError = ex.Message;
            if (!strict) try { File.Copy(path, path + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: false); } catch { }
            return new Settings();
        }
    }

    static readonly JsonSerializerOptions Strict = new();
    // tolerant reading: hand-edited files may use different capitalisation, numbers as strings or trailing commas
    static readonly JsonSerializerOptions Read = new()
    {
        PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    public void Save()
    {
        try
        {
            // atomic save: write a temp file, then swap it in, so a crash or power cut can't leave half a file
            Directory.CreateDirectory(Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".previous", ignoreMetadataErrors: true);
            else File.Move(tmp, FilePath);
        }
        catch { /* non-fatal */ }
    }

    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this))!;
}
