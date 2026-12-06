using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismLight;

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

    /// <summary>Call within 30 s of pressing the bridge's link button. Returns the app key or throws with the bridge's message.</summary>
    public static async Task<string> PairAsync(string ip)
    {
        var resp = await Http.PostAsync($"http://{ip}/api",
            new StringContent("{\"devicetype\":\"prismlight#pc\"}", Encoding.UTF8, "application/json"));
        var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync()) as JsonArray;
        var first = arr?[0];
        var key = first?["success"]?["username"]?.GetValue<string>();
        if (key != null) return key;
        throw new InvalidOperationException(first?["error"]?["description"]?.GetValue<string>() ?? "Bridge did not respond.");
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
