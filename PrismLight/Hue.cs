using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismLight;

/// <summary>A Hue room / zone / entertainment area. Lights are ordered left→right when the bridge has positions.</summary>
public sealed record HueGroup(string Id, string Name, string Type, List<string> Lights,
    Dictionary<string, (double x, double y, double z)> Positions, Dictionary<string, string> LightNames)
{
    public string Key => "hue:" + Id;
    public string Label => Type switch
    {
        "Entertainment" => $"Entertainment area · {Name}",
        "LightGroup" => $"Group · {Name}",
        _ => $"{Type} · {Name}",
    };
}

/// <summary>Minimal Philips Hue Bridge client (local REST API). Sends PrismLight's colours to Hue lights.
/// The bridge accepts roughly 10 commands/second, so updates are rate-limited and only sent on real change.</summary>
public sealed class HueOutput : IDisposable
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public static async Task<List<string>> DiscoverAsync()
    {
        // Hue's own discovery endpoint returns bridges on this network (no personal data sent)
        try
        {
            var arr = await Http.GetFromJsonAsync<JsonArray>("https://discovery.meethue.com/");
            return arr?.Select(n => n?["internalipaddress"]?.GetValue<string>()).OfType<string>().ToList() ?? new();
        }
        catch { return new(); }
    }

    /// <summary>Call within 30 s of pressing the bridge's link button. Returns the app key plus the client key
    /// used for Entertainment streaming, or throws with the bridge's message.</summary>
    public static async Task<(string appKey, string clientKey)> PairAsync(string ip)
    {
        var resp = await Http.PostAsync($"http://{ip}/api",
            new StringContent("{\"devicetype\":\"prismlight#pc\",\"generateclientkey\":true}", Encoding.UTF8, "application/json"));
        var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync()) as JsonArray;
        var first = arr?[0];
        var key = first?["success"]?["username"]?.GetValue<string>();
        if (key != null) return (key, first?["success"]?["clientkey"]?.GetValue<string>() ?? "");
        throw new InvalidOperationException(first?["error"]?["description"]?.GetValue<string>() ?? "Bridge did not respond.");
    }

    /// <summary>Rooms, zones, entertainment areas and light groups, with light positions for entertainment areas.</summary>
    public static async Task<List<HueGroup>> LoadGroupsAsync(string ip, string key)
    {
        var groups = JsonNode.Parse(await Http.GetStringAsync($"http://{ip}/api/{key}/groups")) as JsonObject;
        var lights = JsonNode.Parse(await Http.GetStringAsync($"http://{ip}/api/{key}/lights")) as JsonObject;
        var colour = lights?.Where(kv => kv.Value?["state"]?["xy"] != null).Select(kv => kv.Key).ToHashSet() ?? new();
        var res = new List<HueGroup>();
        if (groups == null) return res;
        foreach (var (id, g) in groups)
        {
            if (g == null) continue;
            string type = g["type"]?.GetValue<string>() ?? "";
            if (type is not ("Room" or "Zone" or "Entertainment" or "LightGroup")) continue;
            var ids = (g["lights"] as JsonArray)?.Select(n => n!.GetValue<string>()).Where(colour.Contains).ToList() ?? new();
            if (ids.Count == 0) continue;
            var pos = new Dictionary<string, (double x, double y, double z)>();
            if (g["locations"] is JsonObject loc)
                foreach (var (lid, p) in loc)
                    if (p is JsonArray a && a.Count >= 3)
                        pos[lid] = (a[0]!.GetValue<double>(), a[1]!.GetValue<double>(), a[2]!.GetValue<double>());
            if (pos.Count > 0) // entertainment areas: order lights left → right, then front → back
                ids = ids.OrderBy(l => pos.TryGetValue(l, out var p) ? p.x : 0).ThenBy(l => pos.TryGetValue(l, out var p) ? -p.y : 0).ToList();
            res.Add(new HueGroup(id, g["name"]?.GetValue<string>()?.Trim() ?? id, type, ids, pos,
                ids.ToDictionary(l => l, l => lights?[l]?["name"]?.GetValue<string>()?.Trim() ?? l)));
        }
        int Rank(string t) => t switch { "Entertainment" => 0, "Room" => 1, "Zone" => 2, _ => 3 };
        return res.OrderBy(g => Rank(g.Type)).ThenBy(g => g.Name).ToList();
    }

    /// <summary>Saves how each light looks right now (on/off, brightness, colour or white temperature) as a ready-to-send
    /// state body, so it can be put back exactly when PrismLight lets go of the light.</summary>
    public static Dictionary<string, string> CaptureStates(string ip, string key, IEnumerable<string> ids)
    {
        var res = new Dictionary<string, string>();
        var want = ids.ToHashSet();
        if (want.Count == 0) return res;
        var all = JsonNode.Parse(Http.GetStringAsync($"http://{ip}/api/{key}/lights").GetAwaiter().GetResult()) as JsonObject;
        if (all == null) return res;
        foreach (var (id, l) in all)
        {
            if (!want.Contains(id) || l?["state"] is not JsonObject st) continue;
            bool on = st["on"]?.GetValue<bool>() ?? false;
            if (!on) { res[id] = "{\"on\":false,\"transitiontime\":4}"; continue; }
            int bri = st["bri"]?.GetValue<int>() ?? 254;
            string mode = st["colormode"]?.GetValue<string>() ?? "xy";
            if (mode == "ct" && st["ct"] != null)
                res[id] = $"{{\"on\":true,\"bri\":{bri},\"ct\":{st["ct"]!.GetValue<int>()},\"transitiontime\":4}}";
            else if (st["xy"] is JsonArray xy && xy.Count == 2)
                res[id] = $"{{\"on\":true,\"bri\":{bri},\"xy\":[{xy[0]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture)},{xy[1]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture)}],\"transitiontime\":4}}";
            else res[id] = $"{{\"on\":true,\"bri\":{bri},\"transitiontime\":4}}";
        }
        return res;
    }

    /// <summary>Puts lights back the way <see cref="CaptureStates"/> saved them (paced to respect the bridge's rate limit).</summary>
    public static void RestoreStates(string ip, string key, IReadOnlyDictionary<string, string> states)
    {
        foreach (var (id, body) in states)
        {
            try { Http.PutAsync($"http://{ip}/api/{key}/lights/{id}/state", new StringContent(body, Encoding.UTF8, "application/json")).GetAwaiter().GetResult(); }
            catch { }
            Thread.Sleep(110);
        }
    }

    /// <summary>Makes every light in a room/zone blink for a few seconds so you can see which lights it contains.</summary>
    public static async Task FlashGroupAsync(string ip, string key, string groupId)
    {
        await Http.PutAsync($"http://{ip}/api/{key}/groups/{groupId}/action",
            new StringContent("{\"alert\":\"lselect\"}", Encoding.UTF8, "application/json"));
        await Task.Delay(6000);
        await Http.PutAsync($"http://{ip}/api/{key}/groups/{groupId}/action",
            new StringContent("{\"alert\":\"none\"}", Encoding.UTF8, "application/json"));
    }

    public static async Task<List<(string Id, string Name)>> ListLightsAsync(string ip, string key)
    {
        var obj = JsonNode.Parse(await Http.GetStringAsync($"http://{ip}/api/{key}/lights")) as JsonObject;
        if (obj == null) return new();
        return obj.Where(kv => kv.Value?["state"]?["xy"] != null) // colour-capable only
                  .Select(kv => (kv.Key, kv.Value!["name"]!.GetValue<string>())).ToList();
    }

    // ── streaming colours ──
    string _ip = "", _key = "";
    string[] _ids = Array.Empty<string>();
    Rgb[] _target = Array.Empty<Rgb>(), _sent = Array.Empty<Rgb>();
    bool[] _everSent = Array.Empty<bool>();
    readonly object _lock = new();
    readonly CancellationTokenSource _cts = new();
    Task? _loop;

    public int LightCount { get { lock (_lock) return _ids.Length; } }

    public void Configure(string ip, string key, IEnumerable<string> ids)
    {
        lock (_lock)
        {
            _ip = ip; _key = key; _ids = ids.ToArray();
            _target = new Rgb[_ids.Length]; _sent = new Rgb[_ids.Length]; _everSent = new bool[_ids.Length];
        }
        _loop ??= Task.Run(() => Loop(_cts.Token));
    }

    public void Push(ReadOnlySpan<Rgb> colors)
    {
        lock (_lock) for (int i = 0; i < _target.Length && i < colors.Length; i++) _target[i] = colors[i];
    }

    async Task Loop(CancellationToken ct)
    {
        int next = 0;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(110, ct).ConfigureAwait(false); // ≈9 commands/s total, within the bridge limit
            string ip, key, id; Rgb c;
            lock (_lock)
            {
                if (_ids.Length == 0 || _ip == "" || _key == "") continue;
                // pick the light whose colour has drifted most since we last sent it
                int best = -1; float bestDiff = 0.03f;
                for (int k = 0; k < _ids.Length; k++)
                {
                    int i = (next + k) % _ids.Length;
                    float d = _everSent[i] ? Diff(_target[i], _sent[i]) : 1;
                    if (d > bestDiff) { bestDiff = d; best = i; }
                }
                if (best < 0) continue;
                next = (best + 1) % _ids.Length;
                ip = _ip; key = _key; id = _ids[best]; c = _target[best];
                _sent[best] = c; _everSent[best] = true;
            }
            try { await Http.PutAsync($"http://{ip}/api/{key}/lights/{id}/state", Body(c), ct).ConfigureAwait(false); }
            catch { /* bridge offline: keep trying quietly */ }
        }
    }

    static float Diff(Rgb a, Rgb b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    static StringContent Body(Rgb c)
    {
        float max = Math.Max(c.R, Math.Max(c.G, c.B));
        string json;
        if (max < 0.01f) json = "{\"on\":false,\"transitiontime\":1}";
        else
        {
            var (x, y) = ToXy(c);
            int bri = Math.Clamp((int)(max * 254), 1, 254);
            json = JsonSerializer.Serialize(new { on = true, bri, xy = new[] { Math.Round(x, 4), Math.Round(y, 4) }, transitiontime = 1 });
        }
        return new StringContent(json, Encoding.UTF8, "application/json");
    }

    // sRGB → CIE xy (Philips' recommended conversion)
    static (double x, double y) ToXy(Rgb c)
    {
        static double G(double v) => v > 0.04045 ? Math.Pow((v + 0.055) / 1.055, 2.4) : v / 12.92;
        double r = G(c.R), g = G(c.G), b = G(c.B);
        double X = r * 0.4124 + g * 0.3576 + b * 0.1805, Y = r * 0.2126 + g * 0.7152 + b * 0.0722, Z = r * 0.0193 + g * 0.1192 + b * 0.9505;
        double s = X + Y + Z;
        return s <= 0 ? (0.3127, 0.3290) : (X / s, Y / s);
    }

    public void Dispose() { _cts.Cancel(); }
}
