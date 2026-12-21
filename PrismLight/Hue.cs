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
    CancellationTokenSource _cts = new();
    static bool _testStopped;
    Task? _loop;

    public int LightCount { get { lock (_lock) return _ids.Length; } }

    public void Configure(string ip, string key, IEnumerable<string> ids)
    {
        lock (_lock)
        {
            _ip = ip; _key = key; _ids = ids.ToArray();
            _target = new Rgb[_ids.Length]; _sent = new Rgb[_ids.Length]; _everSent = new bool[_ids.Length];
        }
        if (_loop == null || _loop.IsCompleted)
        {
            if (_loop != null) Diag.Log("Hue sender had stopped (" + (_loop.Exception?.GetBaseException().Message ?? "no error") + ") — restarting it");
            var ct = _cts.Token;
            _loop = Task.Run(() => Loop(ct));
        }
    }

    /// <summary>Watchdog, called by the engine every few seconds: if the sender has lights to drive but hasn't gone round
    /// its loop for 10 s (stopped or stuck), log it and start a fresh one.</summary>
    public void EnsureAlive()
    {
        bool has; lock (_lock) has = _ids.Length > 0 && _ip != "";
        if (!has || _loop == null) return;
        bool dead = _loop.IsCompleted, stuck = LastTick != default && (DateTime.UtcNow - LastTick).TotalSeconds > 10;
        if (!dead && !stuck) return;
        Diag.Log($"Hue watchdog: sender {(dead ? "had stopped (" + (_loop.Exception?.GetBaseException().ToString() ?? "no error") + ")" : $"stuck for {(DateTime.UtcNow - LastTick).TotalSeconds:0}s")} — restarting it");
        try { _cts.Cancel(); } catch { }
        _cts = new CancellationTokenSource();
        LastTick = DateTime.UtcNow;
        var ct = _cts.Token;
        _loop = Task.Run(() => Loop(ct));
    }

    /// <summary>For troubleshooting: when the sender last went round its loop and last sent a command.</summary>
    public DateTime LastTick { get; private set; }
    public DateTime LastSend { get; private set; }
    public string Describe() { lock (_lock) return $"rest lights={_ids.Length} bridge={(_ip == "" ? "-" : "set")} tick={Ago(LastTick)} send={Ago(LastSend)} loop={(_loop == null ? "none" : _loop.Status.ToString())}"; }
    static string Ago(DateTime t) => t == default ? "never" : $"{(DateTime.UtcNow - t).TotalSeconds:0.0}s ago";

    public void Push(ReadOnlySpan<Rgb> colors)
    {
        lock (_lock)
            for (int i = 0; i < _target.Length && i < colors.Length; i++)
            {
                var c = colors[i]; // a stray NaN from an effect would otherwise make this light look "never changed"
                _target[i] = new Rgb(float.IsFinite(c.R) ? c.R : 0, float.IsFinite(c.G) ? c.G : 0, float.IsFinite(c.B) ? c.B : 0);
            }
    }

    // when each light was last sent, and which lights the bridge says are unreachable (skipped to save the budget)
    readonly Dictionary<string, DateTime> _lastSentAt = new();
    HashSet<string> _unreachable = new();
    DateTime _nextReachCheck = DateTime.MinValue;

    async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(110, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; } // ≈9 commands/s total
            LastTick = DateTime.UtcNow;
            // test hook: PRISMLIGHT_TEST_HUE_STOP_SECONDS=N makes the first sender quit after N seconds (to test the watchdog)
            if (!_testStopped && int.TryParse(Environment.GetEnvironmentVariable("PRISMLIGHT_TEST_HUE_STOP_SECONDS"), out var stopAfter)
                && (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds > stopAfter) { _testStopped = true; return; }
            try { await Step(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { Diag.Log("Hue sender error: " + ex); } // never let one bad step end the loop
        }
    }

    async Task Step(CancellationToken ct)
    {
        {
            string ip, key, id; Rgb c; double age;
            lock (_lock) { ip = _ip; key = _key; }
            if (ip == "" || key == "") return;

            // every 30 s, ask the bridge which lights are unreachable (switched off at the wall, out of range…)
            if (DateTime.UtcNow >= _nextReachCheck)
            {
                _nextReachCheck = DateTime.UtcNow.AddSeconds(30);
                try
                {
                    var all = JsonNode.Parse(await Http.GetStringAsync($"http://{ip}/api/{key}/lights", ct).ConfigureAwait(false)) as JsonObject;
                    if (all != null)
                    {
                        var down = all.Where(kv => kv.Value?["state"]?["reachable"]?.GetValue<bool>() == false).Select(kv => kv.Key).ToHashSet();
                        lock (_lock) _unreachable = down;
                    }
                }
                catch { }
                return; // that request used this slot
            }

            lock (_lock)
            {
                if (_ids.Length == 0) return;
                // fair choice: how far a light has drifted, boosted by how long it has waited — so a light on a gentle
                // scene still gets regular turns even when other zones run a fast, high-contrast effect
                var now = DateTime.UtcNow;
                int best = -1; double bestScore = 0;
                for (int i = 0; i < _ids.Length; i++)
                {
                    if (_unreachable.Contains(_ids[i])) continue;
                    float d = _everSent[i] ? Diff(_target[i], _sent[i]) : 1;
                    if (d <= 0.03f) continue;
                    double waited = _lastSentAt.TryGetValue(_ids[i], out var t) ? (now - t).TotalSeconds : 10;
                    double score = d * (1 + waited * 3);
                    if (score > bestScore) { bestScore = score; best = i; }
                }
                if (best < 0) return;
                id = _ids[best]; c = _target[best];
                age = _lastSentAt.TryGetValue(id, out var last) ? (now - last).TotalSeconds : 1;
                _sent[best] = c; _everSent[best] = true; _lastSentAt[id] = now;
            }
            // fade over about the time since this light's last update, so slow-updating lights glide instead of jumping
            int transition = (int)Math.Clamp(age * 10, 1, 8);
            try { await Http.PutAsync($"http://{ip}/api/{key}/lights/{id}/state", Body(c, transition), ct).ConfigureAwait(false); LastSend = DateTime.UtcNow; }
            catch { /* bridge offline: keep trying quietly */ }
        }
    }

    static float Diff(Rgb a, Rgb b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    static StringContent Body(Rgb c, int transition = 1)
    {
        float max = Math.Max(c.R, Math.Max(c.G, c.B));
        string json;
        if (max < 0.01f) json = "{\"on\":false,\"transitiontime\":" + transition + "}";
        else
        {
            var (x, y) = ToXy(c);
            int bri = Math.Clamp((int)(max * 254), 1, 254);
            json = JsonSerializer.Serialize(new { on = true, bri, xy = new[] { Math.Round(x, 4), Math.Round(y, 4) }, transitiontime = transition });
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
