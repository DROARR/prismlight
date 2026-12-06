using System.Text.Json;

namespace PrismLight;

public sealed class Settings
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

    /// <summary>Device keys (name + location) in the order effects should flow across them.</summary>
    public List<string> DeviceOrder { get; set; } = new();
    /// <summary>Device keys the user has switched off (left untouched by PrismLight).</summary>
    public List<string> DisabledDevices { get; set; } = new();
    /// <summary>LED counts for resizable zones (ARGB headers, strip channels), keyed "deviceKey|zoneName".
    /// OpenRGB can't detect what's plugged into a header, so PrismLight re-applies these on every connect.</summary>
    public Dictionary<string, int> ZoneSizes { get; set; } = new();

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

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrismLight");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* corrupt file: fall back to defaults */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { /* non-fatal */ }
    }

    public Settings Clone() => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(this))!;
}
