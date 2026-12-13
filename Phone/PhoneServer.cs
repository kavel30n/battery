using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SarjTray.Phone;

/// <summary>Telefonun son gönderdiği pil durumu.</summary>
/// <param name="Web">Uygulamasız anlık mod: rapor telefonun tarayıcısındaki sayfadan geliyor (sayfa açık kaldıkça).</param>
public sealed record PhoneReport(string Id, string Name, int Level, bool Charging, bool Full, DateTime Time, bool Web = false)
{
    public bool IsOnline(DateTime now) => now - Time < (Web ? PhoneServer.WebOfflineAfter : PhoneServer.OfflineAfter);
}

/// <summary>
/// Aynı Wi-Fi'deki Android telefonlarla konuşan küçük HTTP sunucusu.
/// <list type="bullet">
/// <item>GET  /pair?t=…     QR kodun açtığı anlık mod sayfası: telefonun tarayıcısı, sayfa açık kaldıkça pili gönderir</item>
/// <item>GET  /hello?t=…    Bağlantı denemesi</item>
/// <item>POST /report       Pil raporu (JSON, gizli anahtarla)</item>
/// </list>
/// Tarayıcının pil API'si yalnızca HTTPS sayfada çalıştığı için aynı port hem HTTP hem HTTPS konuşur: ilk bayt
/// TLS el sıkışmasıysa kendinden imzalı sertifikayla HTTPS. Önceden kurulmuş Android uygulaması HTTP ile çalışmaya devam eder.
/// Ayrıca UDP 47801'de "SARJDURUMU?&lt;pc&gt;" sorusuna yanıt verir: bilgisayarın IP'si
/// değişirse telefon onu yayın mesajıyla yeniden bulur.
/// </summary>
public sealed class PhoneServer : IDisposable
{
    public const int BasePort = 47800;
    public const int DiscoveryPort = 47801;
    public const string AppPackage = "com.sarjdurumu.telefon";
    /// <summary>Telefon bu kadar süre rapor göndermezse "bağlı değil" sayılır (telefon 3 dk'da bir yoklama gönderir).</summary>
    public static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(12);
    /// <summary>Anlık mod sayfası 20 sn'de bir gönderir; sayfa kapanınca ya da telefon kilitlenince bu süre sonra "bağlı değil".</summary>
    public static readonly TimeSpan WebOfflineAfter = TimeSpan.FromSeconds(75);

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

    X509Certificate2? _cert;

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
        try { _cert ??= LocalCertificate.Get(); }
        catch (Exception ex) { App.Log(ex); } // sertifikasız yalnızca HTTP (eski uygulama) çalışır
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

    public string PairUrl(IPAddress host) => $"{(_cert != null ? "https" : "http")}://{host}:{Port}/pair?t={_token()}";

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

    sealed record Request(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers, byte[] Body, string RemoteIp, bool Tls);

    async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = client.SendTimeout = 10000;
                Stream stream = client.GetStream();
                bool tls = false;
                using (var peekCts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    var first = new byte[1];
                    int n = await client.Client.ReceiveAsync(first, SocketFlags.Peek, peekCts.Token);
                    if (n == 0) return;
                    if (first[0] == 0x16) // TLS ClientHello
                    {
                        if (_cert == null) return;
                        var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                        stream = ssl;
                        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _cert }, peekCts.Token);
                        tls = true;
                    }
                }
                await using var _ = stream;
                var req = await ReadRequest(stream, ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString(), tls);
                if (req == null) return;
                await Route(req, stream);
            }
            // Telefon sertifika uyarısında beklerken bağlantıyı keser: bunlar olağan
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException
                                           or System.Security.Authentication.AuthenticationException) { }
            catch (Exception ex) { App.Log(ex); }
        }
    }

    static async Task<Request?> ReadRequest(Stream s, string remote, bool tls)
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
        return new Request(first[0].ToUpperInvariant(), path, query, headers, body, remote, tls);
    }

    static int IndexOf(byte[] buf, int len, ReadOnlySpan<byte> pattern) => buf.AsSpan(0, len).IndexOf(pattern);

    bool TokenOk(string? t) => t != null && CryptographicEquals(t, _token());

    static bool CryptographicEquals(string a, string b) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    async Task Route(Request r, Stream s)
    {
        switch (r.Method, r.Path)
        {
            case ("GET", "/pair"):
                if (!TokenOk(r.Query.GetValueOrDefault("t"))) { await Text(s, 403, "Bu QR kod artık geçerli değil. Bilgisayarda yeni QR kodu açın."); return; }
                if (!r.Tls && _cert != null)
                {
                    // Pil API'si yalnızca HTTPS'te çalışır: aynı adrese HTTPS ile yönlendir
                    string host = r.Headers.GetValueOrDefault("Host") ?? $"{LocalAddresses().FirstOrDefault()}:{Port}";
                    await Send(s, 302, "text/plain", Array.Empty<byte>(), $"Location: https://{host}/pair?t={_token()}\r\n");
                    return;
                }
                await Send(s, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PairPage(r)));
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

    async Task HandleReport(Request r, Stream s)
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
        bool web = j.TryGetProperty("web", out var w) && w.ValueKind == JsonValueKind.True;
        var report = new PhoneReport(id, name, Math.Clamp(level, 0, 100), charging, full, DateTime.Now, web);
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
        string token = _token();
        // Önceden kurulmuş Android uygulaması olanlar için: uygulamayla (arka planda sürekli) eşleştirme bağlantısı
        string pairQuery = $"h={Uri.EscapeDataString(string.Join(",", hosts))}&p={Port}&t={token}&id={_pcId}&n={Uri.EscapeDataString(PcName)}";
        string intent = $"intent://pair?{pairQuery}#Intent;scheme=sarjdurumu;package={AppPackage};end";
        string js(string v) => JsonSerializer.Serialize(v);

        return $$"""
<!DOCTYPE html>
<html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="theme-color" content="#141416">
<title>Şarj Durumu · anlık mod</title>
<style>
*{box-sizing:border-box}
body{margin:0;background:#141416;color:#f2f2f4;font:16px/1.5 system-ui,sans-serif;padding:28px 20px;max-width:520px;margin:0 auto}
h1{font-size:22px;margin:0 0 2px}.pc{color:#9a9aa2;margin:0 0 22px;font-size:14.5px}
.card{background:#1e1e21;border:1px solid rgba(255,255,255,.08);border-radius:16px;padding:20px;margin-bottom:14px}
.level{font-size:64px;font-weight:700;line-height:1;font-variant-numeric:tabular-nums}
.bar{height:10px;border-radius:5px;background:#2a2a2e;margin:16px 0 12px;overflow:hidden}
.bar i{display:block;height:100%;width:0;background:#34c759;border-radius:5px;transition:width .4s}
.status{display:flex;align-items:center;gap:8px;color:#9a9aa2;font-size:14.5px}
.dot{width:9px;height:9px;border-radius:50%;background:#6e6e76;flex:none}
.dot.ok{background:#34c759}.dot.err{background:#ff5a5f}
label{display:block;color:#9a9aa2;font-size:13px;margin-bottom:6px}
input{width:100%;background:#141416;color:#f2f2f4;border:1px solid rgba(255,255,255,.14);border-radius:10px;padding:11px 12px;font:inherit}
button{width:100%;margin-top:12px;padding:13px;border:0;border-radius:12px;font:inherit;font-weight:600;color:#fff;background:#2a2a2e}
button.on{background:#34c759}
.note{color:#6e6e76;font-size:13px;margin:16px 2px 0}
.note a{color:#9a9aa2}
.hide{display:none}
</style></head><body>
<h1>Şarj Durumu</h1>
<p class="pc">Bilgisayar: {{WebUtility.HtmlEncode(PcName)}}</p>

<div id="main" class="card">
  <div class="level" id="lvl">–</div>
  <div class="bar"><i id="fill"></i></div>
  <div class="status"><span class="dot" id="dot"></span><span id="st">Bağlanıyor…</span></div>
</div>

<div id="unsupported" class="card hide">
  <b>Bu tarayıcı pil bilgisini paylaşmıyor.</b>
  <p class="note" style="margin:8px 0 0">Sayfayı Android'de Chrome, Edge ya da Samsung Internet ile açın. iPhone (Safari) ve Firefox pil bilgisini vermez.</p>
</div>

<div class="card">
  <label for="name">Bu telefonun adı (bilgisayarda böyle görünür)</label>
  <input id="name" maxlength="40" autocomplete="off">
  <button id="wake" type="button">Ekranı açık tut</button>
</div>

<p class="note">Anlık mod: pil durumu bu sayfa açık kaldıkça gönderilir. Sayfayı kapatırsanız ya da ekran kilitlenirse telefon bilgisayarda kısa süre sonra “bağlı değil” görünür; tekrar okutup açmanız yeterli. Pil bilgisi yalnızca yerel ağda paylaşılır.</p>
<p class="note"><a href="{{WebUtility.HtmlEncode(intent)}}">Şarj Durumu uygulaması kuruluysa: uygulamayla eşleştir</a></p>

<script>
const TOKEN = {{js(token)}};
const $ = id => document.getElementById(id);
const rnd = () => (crypto.randomUUID ? crypto.randomUUID() : Math.random().toString(16).slice(2) + Date.now().toString(16)).replace(/-/g, '').slice(0, 24);
let id = localStorage.getItem('sarj-id'); if (!id) { id = 'web-' + rnd(); localStorage.setItem('sarj-id', id); }
const nameBox = $('name');
nameBox.value = localStorage.getItem('sarj-name') || 'Android telefon';
if (!localStorage.getItem('sarj-name') && navigator.userAgentData && navigator.userAgentData.getHighEntropyValues)
  navigator.userAgentData.getHighEntropyValues(['model']).then(v => { if (v.model && !localStorage.getItem('sarj-name')) { nameBox.value = v.model; send(); } }).catch(() => {});
nameBox.addEventListener('change', () => { const v = nameBox.value.trim(); if (v) localStorage.setItem('sarj-name', v); send(); });

let battery = null, paired = false, busy = false, again = false;

function status(text, cls) { $('st').textContent = text; $('dot').className = 'dot ' + (cls || ''); }
function draw() {
  const l = Math.round(battery.level * 100);
  $('lvl').textContent = '%' + l;
  const f = $('fill'); f.style.width = l + '%';
  f.style.background = battery.charging || l >= 50 ? '#34c759' : l > 20 ? '#ffb020' : '#ff5a5f';
}

async function send() {
  if (!battery) return;
  if (busy) { again = true; return; }
  busy = true;
  draw();
  const l = Math.round(battery.level * 100);
  const body = { token: TOKEN, id, name: nameBox.value.trim() || 'Android telefon', level: l,
                 charging: battery.charging, full: battery.charging && l >= 100, web: true };
  if (!paired) body.pairing = true;
  try {
    const r = await fetch('/report', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), cache: 'no-store' });
    const j = await r.json().catch(() => ({}));
    if (r.ok) {
      paired = true;
      const t = new Date().toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
      status((battery.charging ? (l >= 100 ? 'Tam dolu' : 'Şarj oluyor') : 'Pil kullanılıyor') + ' · bilgisayara gönderildi ' + t, 'ok');
    } else if (j.error === 'removed') {
      paired = false; status('Bu telefon bilgisayarda kaldırıldı. Yeniden eklemek için QR kodu tekrar okutun.', 'err');
    } else if (r.status === 401) {
      status('QR kod artık geçerli değil. Bilgisayarda yeni QR kodu okutun.', 'err');
    } else status('Bilgisayar yanıt vermedi (' + r.status + ').', 'err');
  } catch (e) {
    status('Bilgisayara ulaşılamıyor. Aynı Wi-Fi ağında mısınız?', 'err');
  } finally {
    busy = false;
    if (again) { again = false; send(); }
  }
}

// Ekranı açık tut (Wake Lock)
let lock = null, wantLock = false;
async function setLock(on) {
  wantLock = on;
  try {
    if (on && !lock && navigator.wakeLock) { lock = await navigator.wakeLock.request('screen'); lock.addEventListener('release', () => { lock = null; drawLock(); }); }
    if (!on && lock) { await lock.release(); lock = null; }
  } catch (e) { wantLock = false; }
  drawLock();
}
function drawLock() { const b = $('wake'); b.classList.toggle('on', !!lock); b.textContent = lock ? 'Ekran açık tutuluyor ✓' : 'Ekranı açık tut'; }
if (!navigator.wakeLock) $('wake').classList.add('hide');
$('wake').addEventListener('click', () => setLock(!lock));
document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') { if (wantLock) setLock(true); send(); } });

if (!navigator.getBattery) {
  $('main').classList.add('hide'); $('unsupported').classList.remove('hide');
} else {
  navigator.getBattery().then(b => {
    battery = b;
    b.addEventListener('levelchange', send);
    b.addEventListener('chargingchange', send);
    send();
    setInterval(send, 20000);
  }).catch(() => { $('main').classList.add('hide'); $('unsupported').classList.remove('hide'); });
}
</script>
</body></html>
""";
    }

    static Task Text(Stream s, int code, string text) =>
        Send(s, code, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));

    static Task Json(Stream s, int code, object o) =>
        Send(s, code, "application/json", JsonSerializer.SerializeToUtf8Bytes(o));

    static async Task Send(Stream s, int code, string type, byte[] body, string extraHeaders = "")
    {
        string reason = code switch { 200 => "OK", 302 => "Found", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Error" };
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n{extraHeaders}Connection: close\r\n\r\n");
        await s.WriteAsync(head);
        await s.WriteAsync(body);
        await s.FlushAsync();
    }
}
