using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DnsDegistirici
{
    // Tanılama metni için canlı bağlantı testleri. Amaç, "Discord açılmıyor" bildiriminden sorunun hangi katmanda olduğunu
    // tek seferde görebilmek:
    //  - Windows'un çözümlediği adres (NRPT kuralı varsa yerel aktarıcı), şifreli DNS'in (DoH) gerçek adresi ve
    //    şifresiz UDP DNS'in cevabı karşılaştırılır. Servis sağlayıcı düz DNS'i yolda yakalayıp sahte adres verirse
    //    (Chromium tabanlı uygulamalar kendi DNS istemcileriyle düz UDP sorabilir) burada görünür.
    //  - TLS iki yoldan denenir: uygulamaların izlediği yol (Windows'un verdiği adres) ve gerçek adrese doğrudan
    //    (bölmeden). Doğrudan yol "sıfırlandı" ama uygulama yolu "tamam" ise erişim işini yapıyordur.
    //    Sertifikayı veren kayda geçer: engel sayfası ya da HTTPS tarayan antivirüs buradan anlaşılır.
    //  - Ortam: NRPT kuralları, hosts satırları, proxy, IPv6, antivirüs, eski DPI araçları, tarayıcıların güvenli DNS
    //    ayarı, Discord'un ayarları ve son günlük satırları.
    // Her test kendi zaman sınırıyla, paralel çalışır; tamamı ~10 sn içinde biter. Kişisel veri, AppController.Scrub ile temizlenir.
    public static class NetCheck
    {
        static readonly string[] Hosts = { "discord.com", "gateway.discord.gg", "updates.discord.com", "cdn.discordapp.com" };
        const string ControlHost = "www.google.com";
        const int StepTimeout = 5000;

        public static string Run(Bypass bypass)
        {
            var sb = new StringBuilder();
            var sw = Stopwatch.StartNew();

            // Ağ testleri ve yavaş dış komutlar aynı anda başlar.
            var hostTasks = Hosts.Select(h => Task.Run(() => HostReport(h))).ToList();
            var controlTask = Task.Run(() => ControlReport());
            var clockTask = Task.Run(() => ClockReport());
            var avTask = Task.Run(() => AntivirusReport());
            var proxyTask = Task.Run(() => ProxyReport());

            sb.AppendLine("--- bağlantı testleri");
            sb.AppendLine("(sistem = Windows'un verdiği adres; düz = 1.1.1.1'e şifresiz UDP; doh = şifreli DNS; " +
                          "tls uyg. = uygulamaların izlediği yol; tls doğ. = gerçek adrese doğrudan, bölmeden)");
            foreach (var t in hostTasks) sb.Append(Wait(t, "zaman aşımı"));
            if (bypass != null) // testlerden sonra: sayaçlar testlerin kendi bağlantılarını da içerir
                sb.AppendLine("Erişim: " + (bypass.Running ? "çalışıyor" : "kapalı") + " · bağlantı " + bypass.Connections +
                              " · etkin " + bypass.Active + " · DNS yanıtı " + bypass.DnsAnswers);
            sb.Append(Wait(controlTask, ControlHost + ": zaman aşımı\r\n"));
            sb.AppendLine(Wait(clockTask, "Saat: denetlenemedi"));
            sb.AppendLine();

            sb.AppendLine("--- ortam");
            sb.Append(Safe(NrptReport));
            sb.Append(Safe(HostsFileReport));
            sb.Append(Wait(proxyTask, "Proxy: okunamadı\r\n"));
            sb.Append(Safe(AdapterReport));
            sb.Append(Wait(avTask, "Antivirüs: okunamadı\r\n"));
            sb.Append(Safe(DpiToolsReport));
            sb.Append(Safe(PortReport));
            sb.Append(Safe(BrowserDohReport));
            sb.AppendLine();

            sb.AppendLine("--- Discord");
            sb.Append(Safe(DiscordReport));
            sb.AppendLine("(testler " + sw.ElapsedMilliseconds + " ms)");
            return sb.ToString();
        }

        static string Wait(Task<string> t, string fallback)
        {
            try { return t.Wait(15000) ? t.Result : fallback; }
            catch (Exception ex) { return fallback + " (" + ex.GetBaseException().Message + ")"; }
        }

        static string Safe(Func<string> f)
        {
            try { return f(); }
            catch (Exception ex) { return "(okunamadı: " + ex.GetBaseException().Message + ")\r\n"; }
        }

        // ---- Ad başına ----

        static string HostReport(string host)
        {
            var sb = new StringBuilder();
            var sysTask = Task.Run(() => SystemResolve(host));
            var udpTask = Task.Run(() => PlainUdp(host));
            var dohTask = DohResolve(host);

            IPAddress[] sys = null; string sysErr = null;
            try { sys = sysTask.Wait(StepTimeout) ? sysTask.Result : null; if (sys == null) sysErr = "zaman aşımı"; }
            catch (Exception ex) { sysErr = Short(ex); }
            var doh = Result(dohTask);
            var udp = Result(udpTask);

            sb.AppendLine(host);
            sb.AppendLine("  sistem: " + (sys != null ? Ips(sys) : sysErr));
            sb.AppendLine("  düz:    " + (udp.error ?? Ips(udp.ips)) + UdpVerdict(udp, doh));
            sb.AppendLine("  doh:    " + (doh.error ?? Ips(doh.ips)));

            // TLS: uygulama yolu (Windows'un verdiği ilk IPv4/IPv6) ve doğrudan (DoH'un verdiği gerçek IPv4).
            var appIp = sys?.FirstOrDefault();
            var realIp = doh.ips?.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            var appTls = appIp != null ? Task.Run(() => Tls(host, appIp)) : Task.FromResult("adres yok");
            var directTls = realIp != null
                ? (appIp != null && appIp.Equals(realIp) ? Task.FromResult("(uygulama yoluyla aynı)") : Task.Run(() => Tls(host, realIp)))
                : Task.FromResult("adres yok");
            sb.AppendLine("  tls uyg.: " + (appIp != null ? appIp + " → " : "") + Wait(appTls, "zaman aşımı"));
            sb.AppendLine("  tls doğ.: " + (realIp != null ? realIp + " → " : "") + Wait(directTls, "zaman aşımı"));
            return sb.ToString();
        }

        static string ControlReport()
        {
            IPAddress ip = null;
            try { ip = SystemResolve(ControlHost).FirstOrDefault(); } catch (Exception ex) { return ControlHost + " (kontrol): çözümlenemedi · " + Short(ex) + "\r\n"; }
            if (ip == null) return ControlHost + " (kontrol): adres yok\r\n";
            return ControlHost + " (kontrol): " + ip + " → " + Tls(ControlHost, ip) + "\r\n";
        }

        static IPAddress[] SystemResolve(string host)
        {
            return Dns.GetHostAddresses(host);
        }

        struct Lookup { public IPAddress[] ips; public string error; }

        static Lookup Result(Task<Lookup> t)
        {
            try { return t.Wait(StepTimeout + 1000) ? t.Result : new Lookup { error = "zaman aşımı" }; }
            catch (Exception ex) { return new Lookup { error = Short(ex) }; }
        }

        static async Task<Lookup> DohResolve(string host)
        {
            try
            {
                using (var cts = new CancellationTokenSource(StepTimeout))
                {
                    var a = Doh.Forward(Doh.BuildQuery(host, 1), cts.Token);
                    var aaaa = Doh.Forward(Doh.BuildQuery(host, 28), cts.Token);
                    var ips = ParseAnswers(await a).Concat(ParseAnswers(await aaaa)).ToArray();
                    return new Lookup { ips = ips, error = (await a) == null ? "yanıt yok" : null };
                }
            }
            catch (Exception ex) { return new Lookup { error = Short(ex) }; }
        }

        // Şifresiz UDP ile 1.1.1.1'e A ve AAAA sorulur. ISS düz DNS'i yolda yakalıyorsa sahte adres burada görünür.
        static Lookup PlainUdp(string host)
        {
            try
            {
                var ips = new List<IPAddress>();
                bool any = false;
                foreach (int type in new[] { 1, 28 })
                {
                    using (var u = new UdpClient(AddressFamily.InterNetwork))
                    {
                        u.Client.ReceiveTimeout = 2500;
                        var q = Doh.BuildQuery(host, type);
                        u.Send(q, q.Length, new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53));
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        try { ips.AddRange(ParseAnswers(u.Receive(ref from))); any = true; }
                        catch (SocketException) { }
                    }
                }
                return any ? new Lookup { ips = ips.ToArray() } : new Lookup { error = "yanıt yok" };
            }
            catch (Exception ex) { return new Lookup { error = Short(ex) }; }
        }

        static string UdpVerdict(Lookup udp, Lookup doh)
        {
            if (udp.ips == null || doh.ips == null) return "";
            var real = new HashSet<string>(doh.ips.Select(a => a.ToString()));
            var fake = udp.ips.Where(a => !real.Contains(a.ToString())).ToList();
            if (fake.Count == 0) return "";
            // CDN'ler her sorguda farklı adres verebilir; aynı /16 (IPv4) ya da /32 (IPv6) ağdaysa sahte sayılmaz.
            var realNets = new HashSet<string>(doh.ips.Select(Net));
            if (fake.All(a => realNets.Contains(Net(a)))) return "";
            return "  ⚠ DoH'tan farklı (düz DNS'e müdahale olabilir)";
        }

        static string Net(IPAddress a)
        {
            var b = a.GetAddressBytes();
            return a.AddressFamily == AddressFamily.InterNetwork ? b[0] + "." + b[1] : BitConverter.ToString(b, 0, 4);
        }

        static IEnumerable<IPAddress> ParseAnswers(byte[] m)
        {
            var list = new List<IPAddress>();
            if (m == null || m.Length < 12) return list;
            try
            {
                int qd = m[4] << 8 | m[5], an = m[6] << 8 | m[7];
                int p = 12;
                for (int i = 0; i < qd; i++) p = SkipName(m, p) + 4;
                for (int i = 0; i < an; i++)
                {
                    p = SkipName(m, p);
                    int type = m[p] << 8 | m[p + 1];
                    int len = m[p + 8] << 8 | m[p + 9];
                    p += 10;
                    if ((type == 1 && len == 4) || (type == 28 && len == 16)) list.Add(new IPAddress(m.AsSpan(p, len)));
                    p += len;
                }
            }
            catch (Exception) { }
            return list;
        }

        static int SkipName(byte[] m, int p)
        {
            while (true)
            {
                int l = m[p];
                if (l == 0) return p + 1;
                if ((l & 0xC0) == 0xC0) return p + 2;
                p += 1 + l;
            }
        }

        // TLS el sıkışması + kısa HTTP isteği. Sertifikayı veren ve doğrulama sonucu kaydedilir.
        static string Tls(string host, IPAddress ip)
        {
            var sw = Stopwatch.StartNew();
            string issuer = null; SslPolicyErrors errors = SslPolicyErrors.None;
            string stage = "bağlantı";
            try
            {
                using (var cts = new CancellationTokenSource(StepTimeout))
                using (var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true })
                {
                    s.ConnectAsync(new IPEndPoint(ip, 443), cts.Token).AsTask().GetAwaiter().GetResult();
                    stage = "TLS";
                    using (var ssl = new SslStream(new NetworkStream(s, false), false))
                    {
                        var opt = new SslClientAuthenticationOptions
                        {
                            TargetHost = host,
                            RemoteCertificateValidationCallback = (o, cert, chain, e) =>
                            {
                                issuer = cert?.Issuer; errors = e; return true;
                            },
                        };
                        ssl.AuthenticateAsClientAsync(opt, cts.Token).GetAwaiter().GetResult();
                        string proto = ssl.SslProtocol == SslProtocols.Tls13 ? "TLS 1.3" : ssl.SslProtocol.ToString();
                        stage = "HTTP";
                        var req = Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: " + host + "\r\nUser-Agent: DNSPilot-tani\r\nConnection: close\r\n\r\n");
                        ssl.WriteAsync(req, cts.Token).AsTask().GetAwaiter().GetResult();
                        var buf = new byte[64];
                        int n = ssl.ReadAsync(buf, cts.Token).AsTask().GetAwaiter().GetResult();
                        string status = n >= 12 ? Encoding.ASCII.GetString(buf, 0, Math.Min(n, 12)).Trim() : "yanıt yok";
                        string cert = "veren " + Cn(issuer) + (errors != SslPolicyErrors.None ? " · ⚠ SERTİFİKA GEÇERSİZ (" + errors + ")" : "");
                        return (errors == SslPolicyErrors.None ? "tamam" : "SAHTE SERTİFİKA") + " · " + proto + " · " + status + " · " + cert + " · " + sw.ElapsedMilliseconds + " ms";
                    }
                }
            }
            catch (OperationCanceledException) { return stage + " zaman aşımı (" + StepTimeout / 1000 + " sn)" + IssuerSuffix(issuer, errors); }
            catch (Exception ex)
            {
                var se = ex as SocketException ?? ex.InnerException as SocketException ?? ex.GetBaseException() as SocketException;
                string why = se != null
                    ? (se.SocketErrorCode == SocketError.ConnectionReset ? "sıfırlandı (RST, DPI olabilir)" : se.SocketErrorCode.ToString())
                    : Short(ex);
                return stage + " başarısız: " + why + IssuerSuffix(issuer, errors) + " · " + sw.ElapsedMilliseconds + " ms";
            }
        }

        static string IssuerSuffix(string issuer, SslPolicyErrors e)
        {
            return issuer == null ? "" : " · veren " + Cn(issuer) + (e != SslPolicyErrors.None ? " (" + e + ")" : "");
        }

        static string Cn(string dn)
        {
            if (string.IsNullOrEmpty(dn)) return "?";
            var cn = Regex.Match(dn, @"CN=([^,]+)");
            var o = Regex.Match(dn, @"O=([^,]+)");
            return (cn.Success ? cn.Groups[1].Value : dn) + (o.Success ? " / " + o.Groups[1].Value.Trim('"') : "");
        }

        static string Ips(IEnumerable<IPAddress> ips)
        {
            var l = ips?.Select(a => a.ToString()).Distinct().ToList() ?? new List<string>();
            if (l.Count == 0) return "kayıt yok";
            string s = string.Join(", ", l.Take(4)) + (l.Count > 4 ? " (+" + (l.Count - 4) + ")" : "");
            if (l.Contains(Bypass.ListenIp.ToString())) s += "  (yerel aktarıcı)";
            return s;
        }

        static string Short(Exception ex)
        {
            var b = ex.GetBaseException();
            if (b is SocketException se) return se.SocketErrorCode.ToString();
            return b.GetType().Name + ": " + b.Message;
        }

        // ---- Saat ----

        // Saat birkaç dakikadan fazla kaymışsa sertifikalar geçersiz görünür. Cloudflare'in Date başlığı ile karşılaştırılır.
        static string ClockReport()
        {
            using (var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(4) }) { Timeout = TimeSpan.FromSeconds(6) })
            {
                var req = new HttpRequestMessage(HttpMethod.Head, "https://1.1.1.1/");
                using (var res = http.Send(req))
                {
                    var server = res.Headers.Date;
                    if (server == null) return "Saat: sunucu saati alınamadı";
                    double diff = (DateTimeOffset.UtcNow - server.Value).TotalSeconds;
                    return "Saat: fark " + diff.ToString("+0;-0") + " sn" + (Math.Abs(diff) > 300 ? "  ⚠ saat yanlış, sertifikalar geçersiz görünebilir" : "");
                }
            }
        }

        // ---- Ortam ----

        static string NrptReport()
        {
            var sb = new StringBuilder();
            int count = 0;
            foreach (var path in new[] { @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig",
                                         @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig" })
            {
                using (var b = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path))
                {
                    if (b == null) continue;
                    foreach (var name in b.GetSubKeyNames())
                        using (var k = b.OpenSubKey(name))
                        {
                            if (k == null) continue;
                            count++;
                            var names = k.GetValue("Name") as string[] ?? new string[0];
                            string server = k.GetValue("GenericDNSServers") as string ?? "";
                            string comment = k.GetValue("Comment") as string ?? "";
                            bool ours = name == "DNSPilot" || comment == Bypass.RuleComment;
                            sb.AppendLine("  " + (ours ? "[DNS Pilot] " : "[başka] ") + names.Length + " ad → " + (server.Length > 0 ? server : "?") +
                                          (ours ? "" : " · " + string.Join(" ", names.Take(5)) + (comment.Length > 0 ? " · " + comment : "")));
                        }
                }
            }
            return "NRPT kuralları: " + (count == 0 ? "yok" : count.ToString()) + "\r\n" + sb;
        }

        static string HostsFileReport()
        {
            string path = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");
            if (!File.Exists(path)) return "hosts: dosya yok\r\n";
            var suffixes = Bypass.CleanHosts(SiteList.Load()).Concat(new[] { "discord" }).ToList();
            var hits = new List<string>();
            int active = 0;
            foreach (var raw in File.ReadAllLines(path))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                active++;
                if (suffixes.Any(s => l.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) hits.Add(l);
            }
            var sb = new StringBuilder("hosts: " + active + " etkin satır" + (hits.Count > 0 ? " · ⚠ listedeki adlarla eşleşen " + hits.Count + " satır:" : "") + "\r\n");
            foreach (var h in hits.Take(15)) sb.AppendLine("  " + h);
            return sb.ToString();
        }

        static string ProxyReport()
        {
            var sb = new StringBuilder();
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                if (k != null)
                {
                    bool on = (k.GetValue("ProxyEnable") as int? ?? 0) == 1;
                    string server = k.GetValue("ProxyServer") as string;
                    string pac = k.GetValue("AutoConfigURL") as string;
                    sb.AppendLine("Proxy (kullanıcı): " + (on ? "açık · " + server : "kapalı") + (string.IsNullOrEmpty(pac) ? "" : " · PAC " + pac));
                }
            }
            var r = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "netsh.exe"), "winhttp show proxy", 8000, true);
            var meaningful = r.Output.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && !x.StartsWith("Current WinHTTP") && !x.StartsWith("Geçerli WinHTTP")).ToList();
            sb.AppendLine("Proxy (WinHTTP): " + (meaningful.Count > 0 ? string.Join(" · ", meaningful) : "?"));
            return sb.ToString();
        }

        static string AdapterReport()
        {
            var sb = new StringBuilder();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var p = n.GetIPProperties();
                    bool v6Global = p.UnicastAddresses.Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 &&
                                                                !u.Address.IsIPv6LinkLocal && !u.Address.IsIPv6SiteLocal &&
                                                                !u.Address.IsIPv6Teredo && (u.Address.GetAddressBytes()[0] & 0xE0) == 0x20);
                    bool gw = p.GatewayAddresses.Count > 0;
                    string dns = string.Join(", ", p.DnsAddresses.Select(a => a.ToString()));
                    sb.AppendLine("Ağ: " + n.Name + " · " + n.Description + " · " + n.NetworkInterfaceType +
                                  (gw ? " · ağ geçidi var" : "") + " · IPv6 " + (v6Global ? "genel adres var" : "yok") +
                                  " · DNS " + (dns.Length > 0 ? dns : "-"));
                }
                catch (Exception) { }
            }
            return sb.ToString();
        }

        static string AntivirusReport()
        {
            var r = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -Command \"Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct | ForEach-Object { $_.displayName }\"",
                10000, true);
            var names = r.Output.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
            return "Antivirüs: " + (names.Count > 0 ? string.Join(", ", names) : (r.TimedOut ? "zaman aşımı" : "bulunamadı")) + "\r\n";
        }

        // Aynı anda çalışan başka bir DPI aracı (zapret, GoodbyeDPI, eski DNS Pilot motoru) ya da WinDivert sürücüsü
        // bağlantıları beklenmedik biçimde değiştirebilir.
        static string DpiToolsReport()
        {
            var found = new List<string>();
            foreach (var name in new[] { "winws", "winws2", "goodbyedpi", "nfqws", "byedpi", "ciadpi", "SpoofDPI", "warp-svc", "warp-cli" })
                foreach (var p in Process.GetProcessesByName(name))
                {
                    string path = "";
                    try { path = p.MainModule?.FileName ?? ""; } catch (Exception) { }
                    found.Add(name + (path.Length > 0 ? " (" + path + ")" : ""));
                    p.Dispose();
                }
            var drivers = new List<string>();
            foreach (var svc in new[] { "windivert", "WinDivert", "WinDivert14", "GoodbyeDPI", "zapret" })
            {
                var r = ProcessRunner.Run("sc.exe", "query " + svc, 5000, true);
                if (r.ExitCode == 0)
                {
                    var st = Regex.Match(r.Output, @"STATE\s*:\s*\d+\s+(\w+)");
                    drivers.Add(svc + (st.Success ? " " + st.Groups[1].Value : ""));
                }
            }
            return "Diğer DPI araçları: " + (found.Count > 0 ? "⚠ " + string.Join(", ", found) : "çalışmıyor") +
                   " · sürücü hizmeti: " + (drivers.Count > 0 ? string.Join(", ", drivers.Distinct(StringComparer.OrdinalIgnoreCase)) : "yok") + "\r\n";
        }

        // Yerel aktarıcının ihtiyaç duyduğu portları (127.88.0.1 üzerinde 53, 80, 443) tutan ya da engelleyen bir şey var mı:
        // tüm adresleri dinleyen başka bir DNS/web sunucusu (Hyper-V/ICS paylaşımı, Docker, yerel web sunucuları) ya da
        // Windows'un ayırdığı port aralıkları. Erişim çalışırken bizim süreç de listede görünür; bu beklenen durumdur.
        static string PortReport()
        {
            var sb = new StringBuilder();
            int[] ports = { 53, 80, 443 };
            var r = ProcessRunner.Run("netstat.exe", "-ano", 10000, true);
            var hits = new List<string>();
            foreach (var raw in r.Output.Split('\n'))
            {
                var f = Regex.Split(raw.Trim(), @"\s+");
                if (f.Length < 4 || (f[0] != "TCP" && f[0] != "UDP")) continue;
                bool tcp = f[0] == "TCP";
                // Durum sözcüğü Windows diline göre değişir; dinleyen TCP soketinin uzak adresi her zaman 0.0.0.0:0 ya da [::]:0'dır.
                if (tcp && (f.Length < 5 || (f[2] != "0.0.0.0:0" && f[2] != "[::]:0"))) continue;
                string local = f[1];
                int colon = local.LastIndexOf(':');
                if (colon < 0 || !int.TryParse(local.Substring(colon + 1), out int port) || !ports.Contains(port)) continue;
                string addr = local.Substring(0, colon).Trim('[', ']');
                // Yalnızca bizimle çakışabilecek bağlar: tüm adresler ya da 127.88.0.1.
                if (addr != "0.0.0.0" && addr != "::" && addr != Bypass.ListenIp.ToString()) continue;
                int.TryParse(f[f.Length - 1], out int pid);
                string name = "?";
                try { using (var p = Process.GetProcessById(pid)) name = p.ProcessName; } catch (Exception) { }
                if (pid == Environment.ProcessId) name += " (bu uygulama)";
                hits.Add(f[0] + " " + local + " → " + name + " (" + pid + ")");
            }
            sb.AppendLine("Port 53/80/443 dinleyenler: " + (hits.Count > 0 ? string.Join(" · ", hits.Distinct()) : "yok"));

            var reserved = new List<string>();
            foreach (var proto in new[] { "tcp", "udp" })
            {
                var x = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "netsh.exe"), "int ipv4 show excludedportrange protocol=" + proto, 8000, true);
                foreach (Match m in Regex.Matches(x.Output, @"^\s*(\d+)\s+(\d+)", RegexOptions.Multiline))
                {
                    int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                    foreach (int p in ports.Concat(new[] { Bypass.UpdateRelayPort }))
                        if (p >= a && p <= b) reserved.Add(proto.ToUpperInvariant() + " " + p + " (" + a + "-" + b + ")");
                }
            }
            if (reserved.Count > 0) sb.AppendLine("⚠ Windows'un ayırdığı port aralığında: " + string.Join(", ", reserved));
            return sb.ToString();
        }

        // Chromium tabanlı tarayıcıların "Güvenli DNS" ayarı (Local State → dns_over_https). Kapalıyken Chromium düz UDP ile sorar.
        static string BrowserDohReport()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var sb = new StringBuilder();
            foreach (var (label, rel) in new[] { ("Chrome", @"Google\Chrome\User Data\Local State"),
                                                 ("Edge", @"Microsoft\Edge\User Data\Local State"),
                                                 ("Brave", @"BraveSoftware\Brave-Browser\User Data\Local State"),
                                                 ("Opera GX", @"..\Roaming\Opera Software\Opera GX Stable\Local State") })
            {
                string path = Path.GetFullPath(Path.Combine(local, rel));
                if (!File.Exists(path)) continue;
                string mode = "varsayılan (otomatik)";
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var root = JsonNode.Parse(fs) as JsonObject;
                        var doh = root?["dns_over_https"] as JsonObject;
                        if (doh != null)
                        {
                            string m = doh["mode"]?.ToString();
                            string tpl = doh["templates"]?.ToString();
                            if (!string.IsNullOrEmpty(m)) mode = m + (string.IsNullOrEmpty(tpl) ? "" : " · " + tpl);
                        }
                    }
                }
                catch (Exception ex) { mode = "okunamadı (" + ex.GetType().Name + ")"; }
                sb.Append((sb.Length == 0 ? "" : " · ") + label + ": " + mode);
            }
            return "Tarayıcı güvenli DNS: " + (sb.Length > 0 ? sb.ToString() : "Chromium tarayıcı bulunamadı") + "\r\n";
        }

        // ---- Discord ----

        static string DiscordReport()
        {
            var sb = new StringBuilder();
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            int procs = 0;
            foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
                foreach (var p in Process.GetProcessesByName(name)) { procs++; p.Dispose(); }
            sb.AppendLine("Çalışan Discord süreçleri: " + procs);

            foreach (var (dir, inst) in new[] { ("discord", "Discord"), ("discordptb", "DiscordPTB"), ("discordcanary", "DiscordCanary") })
            {
                string settings = Path.Combine(roaming, dir, "settings.json");
                string instDir = Path.Combine(local, inst);
                if (!File.Exists(settings) && !Directory.Exists(instDir)) continue;

                var versions = Directory.Exists(instDir)
                    ? Directory.GetDirectories(instDir, "app-*").Select(Path.GetFileName).OrderBy(x => x).ToList()
                    : new List<string>();
                sb.AppendLine(inst + ": kurulu " + (versions.Count > 0 ? string.Join(", ", versions) : "?"));

                if (File.Exists(settings))
                {
                    try
                    {
                        using (var fs = new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            var obj = JsonNode.Parse(fs, documentOptions: new System.Text.Json.JsonDocumentOptions
                                { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip }) as JsonObject;
                            sb.AppendLine("  settings.json: " + DiscordFix.EndpointKey + "=" + (obj?[DiscordFix.EndpointKey]?.ToString() ?? "yok") +
                                          " · " + DiscordFix.Key + "=" + (obj?[DiscordFix.Key]?.ToString() ?? "yok"));
                        }
                    }
                    catch (Exception ex) { sb.AppendLine("  settings.json okunamadı: " + ex.GetType().Name); }
                }

                sb.Append(Tail("  updater", Path.Combine(instDir, "Discord_updater_rCURRENT.log"),
                               l => l.Contains(" WARN ") || l.Contains(" ERROR ") || l.Contains("Starting update") || l.Contains("main thread exiting"), 8));
                sb.Append(Tail("  renderer", Path.Combine(roaming, dir, "logs", "renderer_js.log"),
                               l => l.StartsWith("[") && l.IndexOf("Sentry", StringComparison.OrdinalIgnoreCase) < 0, 12));
            }
            if (sb.Length == 0) sb.AppendLine("Discord kurulu değil");
            return sb.ToString();
        }

        static string Tail(string label, string path, Func<string, bool> keep, int max)
        {
            if (!File.Exists(path)) return label + ": günlük yok\r\n";
            try
            {
                // Günlükler büyüyebilir; yalnızca son 256 KB okunur.
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, fs.Length - 256 * 1024);
                    fs.Seek(start, SeekOrigin.Begin);
                    using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
                }
                var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(keep).ToList();
                var sb = new StringBuilder(label + " (" + File.GetLastWriteTime(path).ToString("MM-dd HH:mm") + "):\r\n");
                foreach (var l in lines.Skip(Math.Max(0, lines.Count - max)))
                    sb.AppendLine("    " + (l.Length > 240 ? l.Substring(0, 240) + "…" : l));
                return sb.ToString();
            }
            catch (Exception ex) { return label + ": okunamadı (" + ex.GetType().Name + ")\r\n"; }
        }
    }
}
