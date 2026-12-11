using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SarjTray.Phone;

/// <summary>Telefonun son gönderdiği pil durumu.</summary>
public sealed record PhoneReport(string Id, string Name, int Level, bool Charging, bool Full, DateTime Time);

/// <summary>
/// Aynı Wi-Fi'deki Android telefonlarla konuşan küçük HTTP sunucusu.
/// <list type="bullet">
/// <item>GET  /pair?t=…     QR kodun açtığı sayfa: uygulamayı indir + eşleştir düğmeleri</item>
/// <item>GET  /app.apk?t=…  Android uygulaması (setup ile birlikte gelir)</item>
/// <item>GET  /hello?t=…    Bağlantı denemesi</item>
/// <item>POST /report       Pil raporu (JSON, gizli anahtarla)</item>
/// </list>
/// Ayrıca UDP 47801'de "SARJDURUMU?&lt;pc&gt;" sorusuna yanıt verir: bilgisayarın IP'si
/// değişirse telefon onu yayın mesajıyla yeniden bulur.
/// </summary>
public sealed class PhoneServer : IDisposable
{
    public const int BasePort = 47800;
    public const int DiscoveryPort = 47801;
    public const string AppPackage = "com.sarjdurumu.telefon";
    public const string ApkFileName = "SarjDurumu-Telefon.apk";
    /// <summary>Telefon bu kadar süre rapor göndermezse "bağlı değil" sayılır (telefon 3 dk'da bir yoklama gönderir).</summary>
    public static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(12);

    readonly Func<string> _token;
    readonly string _pcId;
    readonly ConcurrentDictionary<string, PhoneReport> _reports = new();
    CancellationTokenSource? _cts;
    TcpListener? _tcp;
    UdpClient? _udp;

    /// <summary>Telefondan rapor geldi (arka plan iş parçacığında çağrılır).</summary>
    public event Action<PhoneReport>? Reported;
    /// <summary>Kaldırılmış bir telefon QR ile yeniden eşleşti (arka plan iş parçacığında çağrılır).</summary>
    public event Action<string>? Unblocked;

    /// <summary>Kullanıcının kaldırdığı telefonlar: yeniden QR ile eşleşene kadar raporları reddedilir.</summary>
    readonly ConcurrentDictionary<string, byte> _blocked = new();
    public void Block(string id) { _blocked[id] = 0; Forget(id); }
    public void SetBlocked(IEnumerable<string> ids) { _blocked.Clear(); foreach (var id in ids) _blocked[id] = 0; }

    public PhoneServer(Func<string> token, string pcId)
    {
        _token = token;
        _pcId = pcId;
    }

    public int Port { get; private set; }
    public bool IsRunning => _tcp != null;
    public string? Error { get; private set; }
    public IReadOnlyCollection<PhoneReport> Reports => _reports.Values.ToList();

    public static string PcName => Environment.MachineName;

    public static string? ApkPath
    {
        get
        {
            var p = Path.Combine(AppContext.BaseDirectory, ApkFileName);
            return File.Exists(p) ? p : null;
        }
    }

    public void Start()
    {
        if (IsRunning) return;
        Error = null;
        _cts = new CancellationTokenSource();
        for (int port = BasePort; port < BasePort + 10; port++)
        {
            if (port == DiscoveryPort) continue;
            try
            {
                var l = new TcpListener(IPAddress.Any, port);
                l.Start();
                _tcp = l;
                Port = port;
                break;
            }
            catch (SocketException) { }
        }
        if (_tcp == null) { Error = "Telefon bağlantısı için boş port bulunamadı."; return; }
        _ = AcceptLoop(_tcp, _cts.Token);

        try
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            _ = DiscoveryLoop(_udp, _cts.Token);
        }
        catch (Exception ex) { App.Log(ex); } // keşif olmadan da QR'daki adresle çalışır
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _tcp?.Stop(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _tcp = null;
        _udp = null;
    }

    public void Dispose() => Stop();

    public void Forget(string phoneId) => _reports.TryRemove(phoneId, out _);
    public void ForgetAll() => _reports.Clear();

    /// <summary>Telefonların ulaşabileceği yerel IPv4 adresleri: ağ geçidi olan (gerçek ağa bağlı) kartlar önce;
    /// VMware/Hyper-V gibi sanal kartlar ve 169.254 adresleri elenir.</summary>
    public static List<IPAddress> LocalAddresses()
    {
        var list = new List<(IPAddress ip, int score)>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            string desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
            if (desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("vethernet") || desc.Contains("hyper-v")
                || desc.Contains("hamachi") || desc.Contains("vpn") || desc.Contains("tap-") || desc.Contains("wsl")) continue;

            var props = ni.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            foreach (var ua in props.UnicastAddresses)
            {
                var ip = ua.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ip.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue;
                bool isPrivate = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                if (!isPrivate) continue;
                int score = (hasGateway ? 10 : 0) + (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 2 : 0)
                          + (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 1 : 0);
                list.Add((ip, score));
            }
        }
        return list.OrderByDescending(x => x.score).Select(x => x.ip).ToList();
    }

    public string PairUrl(IPAddress host) => $"http://{host}:{Port}/pair?t={_token()}";

    // ---------- UDP keşif ----------

    async Task DiscoveryLoop(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(ct);
                var msg = Encoding.UTF8.GetString(r.Buffer);
                if (msg == "SARJDURUMU?" + _pcId)
                {
                    var reply = Encoding.UTF8.GetBytes($"SARJDURUMU!{_pcId}:{Port}");
                    await udp.SendAsync(reply, reply.Length, r.RemoteEndPoint);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { App.Log(ex); await Task.Delay(1000, ct).ContinueWith(_ => { }); }
        }
    }

    // ---------- HTTP ----------

    async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            _ = Task.Run(() => Handle(client));
        }
    }

    sealed record Request(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers, byte[] Body, string RemoteIp);

    async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = client.SendTimeout = 10000;
                var stream = client.GetStream();
                var req = await ReadRequest(stream, ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString());
                if (req == null) return;
                await Route(req, stream);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
            catch (Exception ex) { App.Log(ex); }
        }
    }

    static async Task<Request?> ReadRequest(NetworkStream s, string remote)
    {
        var buf = new byte[16 * 1024];
        int len = 0, headerEnd = -1;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (headerEnd < 0)
        {
            if (len == buf.Length) return null;
            int n = await s.ReadAsync(buf.AsMemory(len), cts.Token);
            if (n == 0) return null;
            len += n;
            headerEnd = IndexOf(buf, len, "\r\n\r\n"u8);
        }
        var head = Encoding.ASCII.GetString(buf, 0, headerEnd).Split("\r\n");
        var first = head[0].Split(' ');
        if (first.Length < 2) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in head.Skip(1))
        {
            int c = line.IndexOf(':');
            if (c > 0) headers[line[..c].Trim()] = line[(c + 1)..].Trim();
        }
        int bodyLen = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var v) ? v : 0;
        if (bodyLen < 0 || bodyLen > 8192) return null;
        var body = new byte[bodyLen];
        int have = Math.Min(bodyLen, len - (headerEnd + 4));
        Array.Copy(buf, headerEnd + 4, body, 0, have);
        while (have < bodyLen)
        {
            int n = await s.ReadAsync(body.AsMemory(have), cts.Token);
            if (n == 0) return null;
            have += n;
        }

        var target = first[1];
        int q = target.IndexOf('?');
        var path = q < 0 ? target : target[..q];
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (q >= 0)
            foreach (var kv in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int e = kv.IndexOf('=');
                query[Uri.UnescapeDataString(e < 0 ? kv : kv[..e])] = e < 0 ? "" : Uri.UnescapeDataString(kv[(e + 1)..].Replace('+', ' '));
            }
        return new Request(first[0].ToUpperInvariant(), path, query, headers, body, remote);
    }

    static int IndexOf(byte[] buf, int len, ReadOnlySpan<byte> pattern) => buf.AsSpan(0, len).IndexOf(pattern);

    bool TokenOk(string? t) => t != null && CryptographicEquals(t, _token());

    static bool CryptographicEquals(string a, string b) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    async Task Route(Request r, NetworkStream s)
    {
        switch (r.Method, r.Path)
        {
            case ("GET", "/pair"):
                if (!TokenOk(r.Query.GetValueOrDefault("t"))) { await Text(s, 403, "Bu QR kod artık geçerli değil. Bilgisayarda yeni QR kodu açın."); return; }
                await Send(s, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PairPage(r)));
                return;

            case ("GET", "/app.apk"):
                if (!TokenOk(r.Query.GetValueOrDefault("t"))) { await Text(s, 403, "Yetkisiz"); return; }
                if (ApkPath is not string apk) { await Text(s, 404, "Uygulama dosyası bulunamadı."); return; }
                var bytes = await File.ReadAllBytesAsync(apk);
                await Send(s, 200, "application/vnd.android.package-archive", bytes,
                    $"Content-Disposition: attachment; filename=\"{ApkFileName}\"\r\n");
                return;

            case ("GET", "/hello"):
                if (!TokenOk(r.Query.GetValueOrDefault("t"))) { await Json(s, 401, new { ok = false }); return; }
                await Json(s, 200, new { ok = true, pc = PcName, id = _pcId });
                return;

            case ("POST", "/report"):
                await HandleReport(r, s);
                return;

            default:
                await Text(s, 404, "Bulunamadı");
                return;
        }
    }

    async Task HandleReport(Request r, NetworkStream s)
    {
        JsonElement j;
        try { j = JsonDocument.Parse(r.Body).RootElement; }
        catch (JsonException) { await Json(s, 400, new { ok = false }); return; }

        if (!TokenOk(j.TryGetProperty("token", out var t) ? t.GetString() : null)) { await Json(s, 401, new { ok = false, error = "token" }); return; }
        string? id = j.TryGetProperty("id", out var i) ? i.GetString() : null;
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64 || !j.TryGetProperty("level", out var lv) || !lv.TryGetInt32(out int level))
        { await Json(s, 400, new { ok = false }); return; }

        bool pairing = j.TryGetProperty("pairing", out var pr) && pr.ValueKind == JsonValueKind.True;
        if (_blocked.ContainsKey(id))
        {
            if (!pairing) { await Json(s, 401, new { ok = false, error = "removed" }); return; }
            _blocked.TryRemove(id, out _);
            Unblocked?.Invoke(id);
        }

        string name = j.TryGetProperty("name", out var n) && n.GetString() is string nm && nm.Length > 0 ? nm : "Android telefon";
        if (name.Length > 60) name = name[..60];
        bool charging = j.TryGetProperty("charging", out var c) && c.ValueKind == JsonValueKind.True;
        bool full = j.TryGetProperty("full", out var f) && f.ValueKind == JsonValueKind.True;
        var report = new PhoneReport(id, name, Math.Clamp(level, 0, 100), charging, full, DateTime.Now);
        _reports[id] = report;
        await Json(s, 200, new { ok = true, pc = PcName, id = _pcId, port = Port });
        Reported?.Invoke(report);
    }

    string PairPage(Request r)
    {
        // Telefonun bu sayfayı açarken kullandığı adres en güvenilir olanı: listenin başına koy
        var hosts = new List<string>();
        if (r.Headers.TryGetValue("Host", out var hostHeader)) hosts.Add(hostHeader.Split(':')[0]);
        hosts.AddRange(LocalAddresses().Select(a => a.ToString()).Where(a => !hosts.Contains(a)));
        string first = hosts.FirstOrDefault() ?? "";
        string token = _token();
        string apkUrl = $"http://{first}:{Port}/app.apk?t={token}";
        string pairQuery = $"h={Uri.EscapeDataString(string.Join(",", hosts))}&p={Port}&t={token}&id={_pcId}&n={Uri.EscapeDataString(PcName)}";
        string intent = $"intent://pair?{pairQuery}#Intent;scheme=sarjdurumu;package={AppPackage};S.browser_fallback_url={Uri.EscapeDataString(apkUrl)};end";
        bool hasApk = ApkPath != null;

        return $$"""
<!DOCTYPE html>
<html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Şarj Durumu · telefon ekle</title>
<style>
body{margin:0;background:#141416;color:#f2f2f4;font:16px/1.5 system-ui,sans-serif;padding:28px 20px}
h1{font-size:24px;margin:0 0 4px}.pc{color:#9a9aa2;margin:0 0 26px}
.step{background:#1e1e21;border:1px solid rgba(255,255,255,.08);border-radius:14px;padding:18px;margin-bottom:14px}
.step h2{font-size:16px;margin:0 0 6px}.step p{margin:0 0 14px;color:#9a9aa2;font-size:14.5px}
a.btn{display:block;text-align:center;padding:14px;border-radius:12px;font-weight:600;text-decoration:none;color:#fff;background:#34c759}
a.btn.alt{background:#2a2a2e}
.note{color:#6e6e76;font-size:13px;margin-top:18px}
</style></head><body>
<h1>Şarj Durumu</h1>
<p class="pc">Bilgisayar: {{WebUtility.HtmlEncode(PcName)}}</p>
<div class="step"><h2>1. Uygulamayı kurun</h2>
<p>Telefonunuzda Şarj Durumu uygulaması yoksa indirip kurun. Android “bilinmeyen uygulama” izni isteyebilir: tarayıcıya izin verin.</p>
{{(hasApk ? $"<a class=\"btn alt\" href=\"{WebUtility.HtmlEncode(apkUrl)}\">Uygulamayı indir (APK)</a>" : "<p>Uygulama dosyası bu bilgisayarda bulunamadı.</p>")}}
</div>
<div class="step"><h2>2. Eşleştirin</h2>
<p>Uygulama kuruluysa düğmeye dokunun; telefonun pili bu bilgisayarda görünmeye başlar.</p>
<a class="btn" href="{{WebUtility.HtmlEncode(intent)}}">Bu bilgisayarla eşleştir</a>
</div>
<p class="note">Telefon ve bilgisayar aynı Wi-Fi ağında olmalı. Pil bilgisi yalnızca yerel ağda paylaşılır, internete gönderilmez.</p>
</body></html>
""";
    }

    static Task Text(NetworkStream s, int code, string text) =>
        Send(s, code, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));

    static Task Json(NetworkStream s, int code, object o) =>
        Send(s, code, "application/json", JsonSerializer.SerializeToUtf8Bytes(o));

    static async Task Send(NetworkStream s, int code, string type, byte[] body, string extraHeaders = "")
    {
        string reason = code switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Error" };
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n{extraHeaders}Connection: close\r\n\r\n");
        await s.WriteAsync(head);
        await s.WriteAsync(body);
        await s.FlushAsync();
    }
}
