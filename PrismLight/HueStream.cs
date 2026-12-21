using System.Net;
using System.Net.Sockets;
using System.Text;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace PrismLight;

/// <summary>Philips Hue Entertainment streaming (the same mechanism Hue Sync uses): colours for every light in one
/// entertainment area are sent ~25×/s over an encrypted UDP (DTLS-PSK) connection to the bridge, so updates are
/// smooth instead of being limited to ~10 REST commands per second. Only one area per bridge can stream at a time,
/// and not while the Hue Sync app is syncing.</summary>
public sealed class HueStreamer : IDisposable
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    string _ip = "", _user = "", _clientKey = "", _group = "";
    ushort[] _ids = Array.Empty<ushort>();
    Rgb[] _colors = Array.Empty<Rgb>();
    readonly object _lock = new();
    CancellationTokenSource? _cts;
    Task? _loop;

    public string Status { get; private set; } = "";
    public bool Active => _loop is { IsCompleted: false };

    /// <summary>Starts (or restarts) streaming to an entertainment group. Same arguments again = no-op.</summary>
    public void Configure(string ip, string user, string clientKey, string groupId, IEnumerable<string> lightIds)
    {
        var ids = lightIds.Select(ushort.Parse).ToArray();
        lock (_lock)
        {
            if (Active && ip == _ip && user == _user && groupId == _group && ids.SequenceEqual(_ids)) return;
        }
        Stop();
        if (groupId == "" || ids.Length == 0) return;
        lock (_lock) { _ip = ip; _user = user; _clientKey = clientKey; _group = groupId; _ids = ids; _colors = new Rgb[ids.Length]; }
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(() => Run(ct), ct);
    }

    public void Push(ReadOnlySpan<Rgb> colors)
    {
        lock (_lock) for (int i = 0; i < _colors.Length && i < colors.Length; i++) _colors[i] = colors[i];
    }

    void Run(CancellationToken ct)
    {
        // this run's own copy of where it streams, so a run that stops late can't touch the next area's stream
        string ip, user, group, clientKey; int count;
        lock (_lock) { ip = _ip; user = _user; group = _group; clientKey = _clientKey; count = _ids.Length; }
        while (!ct.IsCancellationRequested)
        {
            DtlsTransport? dtls = null;
            UdpClient? udp = null;
            try
            {
                Status = "Starting Hue Entertainment stream…";
                SetStreamActive(ip, user, group, true);
                udp = new UdpClient();
                udp.Connect(ip, 2100);
                var psk = Convert.FromHexString(clientKey);
                dtls = new DtlsClientProtocol().Connect(new HuePskClient(user, psk), new UdpTransport(udp));
                Status = $"Streaming to Hue entertainment area ({count} lights)"; Diag.Log($"Hue stream started: area {group}, {count} lights");
                byte seq = 0;
                while (!ct.IsCancellationRequested)
                {
                    var msg = BuildMessage(seq++);
                    dtls.Send(msg, 0, msg.Length);
                    Thread.Sleep(40); // 25 Hz
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Status = "Hue stream error: " + ex.Message + " — retrying in 5 s (is Hue Sync running?)"; Diag.Log("Hue stream error (area " + group + "): " + ex.Message);
                try { Task.Delay(5000, ct).Wait(ct); } catch { }
            }
            catch { }
            finally
            {
                try { dtls?.Close(); } catch { }
                udp?.Dispose();
            }
        }
        try { SetStreamActive(ip, user, group, false); } catch { }
        if (ct.IsCancellationRequested && _cts == null) Status = "";
        Diag.Log("Hue stream stopped: area " + group);
    }

    byte[] BuildMessage(byte seq)
    {
        lock (_lock)
        {
            // HueStream v1: "HueStream", version 1.0, sequence, 2 reserved, colour space RGB, 1 reserved, then 9 bytes per light
            var buf = new byte[16 + 9 * _ids.Length];
            Encoding.ASCII.GetBytes("HueStream").CopyTo(buf, 0);
            buf[9] = 1; buf[10] = 0; buf[11] = seq; buf[14] = 0;
            for (int i = 0; i < _ids.Length; i++)
            {
                int o = 16 + 9 * i;
                buf[o] = 0; // device type: light
                buf[o + 1] = (byte)(_ids[i] >> 8); buf[o + 2] = (byte)_ids[i];
                Put16(buf, o + 3, _colors[i].R); Put16(buf, o + 5, _colors[i].G); Put16(buf, o + 7, _colors[i].B);
            }
            return buf;
        }
        static void Put16(byte[] b, int o, float v) { ushort u = (ushort)(Math.Clamp(v, 0, 1) * 65535); b[o] = (byte)(u >> 8); b[o + 1] = (byte)u; }
    }

    static void SetStreamActive(string ip, string user, string group, bool on)
    {
        var body = new StringContent("{\"stream\":{\"active\":" + (on ? "true" : "false") + "}}", Encoding.UTF8, "application/json");
        var resp = Http.PutAsync($"http://{ip}/api/{user}/groups/{group}", body).GetAwaiter().GetResult();
        var text = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (on && text.Contains("\"error\"")) throw new InvalidOperationException(ExtractError(text));
    }

    static string ExtractError(string json)
    {
        int i = json.IndexOf("\"description\":\"", StringComparison.Ordinal);
        if (i < 0) return "bridge refused to start streaming";
        i += 15; int j = json.IndexOf('"', i);
        return j > i ? json[i..j] : "bridge refused to start streaming";
    }

    void Stop()
    {
        var cts = _cts; var loop = _loop;
        _cts = null; _loop = null;
        if (cts == null) return;
        cts.Cancel();
        try { if (loop != null && !loop.Wait(3000)) Diag.Log("Hue stream did not stop within 3 s"); } catch { }
    }

    public void Dispose() => Stop();

    sealed class HuePskClient : PskTlsClient
    {
        public HuePskClient(string identity, byte[] psk)
            : base(new BcTlsCrypto(new SecureRandom()), new BasicTlsPskIdentity(identity, psk)) { }
        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();
        protected override int[] GetSupportedCipherSuites() => new[] { CipherSuite.TLS_PSK_WITH_AES_128_GCM_SHA256 };
    }

    sealed class UdpTransport : DatagramTransport
    {
        readonly UdpClient _udp;
        public UdpTransport(UdpClient udp) => _udp = udp;
        public int GetReceiveLimit() => 1500;
        public int GetSendLimit() => 1400;
        public int Receive(byte[] buf, int off, int len, int waitMillis)
        {
            _udp.Client.ReceiveTimeout = Math.Max(1, waitMillis);
            try
            {
                var ep = new IPEndPoint(IPAddress.Any, 0);
                var data = _udp.Receive(ref ep);
                int n = Math.Min(len, data.Length);
                Array.Copy(data, 0, buf, off, n);
                return n;
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut) { return -1; }
        }
        public void Send(byte[] buf, int off, int len) => _udp.Client.Send(buf, off, len, SocketFlags.None);
        public void Send(ReadOnlySpan<byte> buf) => _udp.Client.Send(buf, SocketFlags.None);
        public int Receive(Span<byte> buf, int waitMillis)
        {
            var tmp = new byte[buf.Length];
            int n = Receive(tmp, 0, tmp.Length, waitMillis);
            if (n > 0) tmp.AsSpan(0, n).CopyTo(buf);
            return n;
        }
        public void Close() => _udp.Close();
    }
}
