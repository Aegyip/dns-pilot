using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DnsDegistirici;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;

namespace DnsPilot
{
    // Arayüzün gösterdiği durum. Arka planda tek seferde hesaplanır; sayfalar ve tepsi yalnızca bunu okur,
    // arayüz iş parçacığında dosya, kayıt defteri, süreç ya da ağ taraması yapılmaz.
    public sealed class Snapshot
    {
        public List<DnsProfile> Profiles = new List<DnsProfile>();
        public DnsState Dns = new DnsState { Summary = "Durum okunuyor…" };
        public bool AccessOn;
        public bool? Autostart; // null: henüz okunmadı
    }

    // Uygulamanın işleri. Sistemi değiştiren her iş (DNS, erişim, başlangıç görevi) tek bir iş parçacığında sırayla çalışır:
    //  - Meşgulken yapılan tıklamalar artık yok sayılmaz, sıraya girer. Aynı türden bekleyen iş varsa en son istenen
    //    geçerli olur (ör. erişimi art arda aç/kapat → yalnızca son istek).
    //  - Sayfalar ve tepsi, çalışan işi ve adımını ("Şifreli DNS sunucusu aranıyor…") gösterir.
    //  - Dış komutlar ve ağ denemeleri zaman sınırlıdır; bir iş takılıp tüm uygulamayı kilitleyemez.
    public sealed class AppController
    {
        public static AppController Instance { get; } = new AppController();

        DispatcherQueue ui;

        public event Action StateChanged;
        public Action<string, string, bool> Notify = (t, m, w) => { }; // başlık, metin, uyarı mı

        // Son erişim hatası. Tepsi bildirimi kolayca kaçırılır (bildirimler kapalı, odak modu); sayfalarda da gösterilir.
        public string AccessError { get; private set; }

        public void ClearAccessError()
        {
            AccessError = null;
            RaiseUi();
        }

        void SetAccessError(string error)
        {
            AccessError = error;
            if (error != null) Diag.Log("erişim: " + error.Replace("\n", " | "));
        }

        public void Init(DispatcherQueue queue)
        {
            ui = queue;
            refreshTimer = new Timer(RefreshCallback, null, Timeout.Infinite, Timeout.Infinite);
            // İlk görüntü hemen (başlangıç görevi sorgusu hariç; o arka planda gelir).
            snapshot = Compute(snapshot, false);
            // Ağ değişiklikleri seri gelir (VPN, Hyper-V, Wi-Fi geçişi, DNS değişikliğinin kendisi): tek yenilemede toplanır.
            NetworkChange.NetworkAddressChanged += (s, e) => RequestRefresh(600);
            NetworkChange.NetworkAvailabilityChanged += (s, e) => RequestRefresh(600);
            RequestRefresh(0);
        }

        // ---- Durum ----

        volatile Snapshot snapshot = new Snapshot();
        public Snapshot State { get { return snapshot; } }

        Timer refreshTimer;
        int refreshRunning;
        volatile bool refreshDirty;

        public void RequestRefresh(int delayMs = 200)
        {
            if (refreshTimer != null) refreshTimer.Change(Math.Max(0, delayMs), Timeout.Infinite);
        }

        void RefreshCallback(object _)
        {
            if (Interlocked.Exchange(ref refreshRunning, 1) == 1) { refreshDirty = true; return; }
            try
            {
                do
                {
                    refreshDirty = false;
                    var sw = Stopwatch.StartNew();
                    snapshot = Compute(snapshot, true);
                    if (sw.ElapsedMilliseconds > 2000) Diag.Log("durum okuması yavaş: " + sw.ElapsedMilliseconds + " ms");
                    RaiseUi();
                } while (refreshDirty);
            }
            catch (Exception ex) { Diag.Error("durum yenileme", ex); }
            finally { Interlocked.Exchange(ref refreshRunning, 0); }
        }

        // Her parça ayrı korunur: biri okunamazsa önceki değeri kalır, görüntünün geri kalanı güncellenir.
        static Snapshot Compute(Snapshot prev, bool withAutostart)
        {
            var s = new Snapshot();
            try { s.Profiles = ProfileStore.Load(); } catch (Exception ex) { s.Profiles = prev.Profiles; Diag.Error("profiller", ex); }
            try { s.Dns = DnsManager.GetState(s.Profiles); } catch (Exception ex) { s.Dns = prev.Dns; Diag.Error("DNS durumu", ex); }
            s.AccessOn = Instance.Bypass.Running;
            // Discord kapanırken ayarlarını yeniden yazar; erişim açıkken Discord uyumluluk ayarı korunur.
            if (s.AccessOn && DiscordCompat) try { DiscordFix.Ensure(m => Diag.Log("erişim: " + m)); } catch (Exception) { }
            s.Autostart = prev.Autostart;
            if (withAutostart)
                try { s.Autostart = Autostart.IsEnabled(); } catch (Exception) { }
            return s;
        }

        // Abonelerin her biri ayrı korunur: tepsideki bir hata (ör. Explorer meşgul) sayfaların güncellenmesini engellemez,
        // uygulamayı da çökertmez.
        void RaiseUi()
        {
            if (ui == null) return;
            ui.TryEnqueue(() =>
            {
                var handlers = StateChanged;
                if (handlers == null) return;
                foreach (Action h in handlers.GetInvocationList())
                {
                    try { h(); }
                    catch (Exception ex) { Diag.Error("arayüz güncelleme (" + h.Method.DeclaringType?.Name + ")", ex); }
                }
            });
        }

        void OnUi(Action action)
        {
            if (ui == null) return;
            ui.TryEnqueue(() =>
            {
                try { action(); } catch (Exception ex) { Diag.Error("arayüz", ex); }
            });
        }

        // ---- İş kuyruğu ----

        sealed class Job
        {
            public string Kind;             // aynı türden bekleyen iş yenisiyle değiştirilir (null: değiştirilmez)
            public string Title;            // "Erişim başlatılıyor"
            public Func<string> Work;       // hata yoksa null, varsa hata metni
            public Func<string> Success;    // başarı bildirimi (null: bildirim yok)
            public string NotifyTitle = "DNS Pilot";
            public bool? AccessTarget;      // iş bitince erişim açık mı olacak
            public string DnsTarget;        // iş bitince seçili olacak DNS profili ("" = Otomatik)
            public Action<string> Done;     // arayüz iş parçacığında, hata metniyle
        }

        readonly object qlock = new object();
        readonly List<Job> queue = new List<Job>();
        Job current;
        string step;
        Thread worker;

        void Enqueue(Job job)
        {
            lock (qlock)
            {
                if (job.Kind != null)
                {
                    int removed = queue.RemoveAll(j => j.Kind == job.Kind);
                    if (removed > 0) Diag.Log("sıradaki iş yenisiyle değişti: " + job.Title);
                }
                queue.Add(job);
                if (worker == null)
                {
                    worker = new Thread(WorkLoop) { IsBackground = true, Name = "DNS Pilot işleri" };
                    worker.Start();
                }
            }
            RaiseUi();
        }

        void WorkLoop()
        {
            while (true)
            {
                Job job;
                lock (qlock)
                {
                    if (queue.Count == 0) { worker = null; current = null; step = null; break; }
                    job = queue[0];
                    queue.RemoveAt(0);
                    current = job;
                    step = null;
                }
                RaiseUi();

                var sw = Stopwatch.StartNew();
                string error;
                try { error = job.Work(); }
                catch (Exception ex)
                {
                    Diag.Error(job.Title, ex);
                    error = ex.Message;
                }
                Diag.Log("iş: " + job.Title + " · " + sw.ElapsedMilliseconds + " ms" +
                         (error != null ? " · hata: " + error.Replace("\n", " | ") : ""));

                string success = null;
                if (error == null && job.Success != null)
                    try { success = job.Success(); } catch (Exception) { }
                lock (qlock) current = null;
                snapshot = Compute(snapshot, false); // sonuç hemen görünsün
                OnUi(() =>
                {
                    if (job.Done != null) job.Done(error);
                    if (error != null) Notify(job.NotifyTitle, Clip(error, 250), true);
                    else if (success != null) Notify(job.NotifyTitle, success, false);
                });
            }
            RaiseUi();
            RequestRefresh(300);
        }

        void Step(string text)
        {
            lock (qlock) step = text;
            RaiseUi();
        }

        public bool Busy
        {
            get { lock (qlock) return current != null || queue.Count > 0; }
        }

        // "Erişim başlatılıyor: ad çözümleme kuralı ekleniyor… · sırada 1 iş"; boşta null.
        public string Activity
        {
            get
            {
                lock (qlock)
                {
                    if (current == null && queue.Count == 0) return null;
                    string text = current != null ? current.Title + (step != null ? ": " + step : "…") : "Başlıyor…";
                    if (queue.Count > 0) text += " · sırada " + queue.Count + " iş";
                    return text;
                }
            }
        }

        // Sırada ya da çalışmakta olan erişim aç/kapat isteğinin hedefi (anahtar bunu gösterir, geri sıçramaz).
        public bool? PendingAccess
        {
            get
            {
                lock (qlock)
                {
                    for (int i = queue.Count - 1; i >= 0; i--) if (queue[i].AccessTarget.HasValue) return queue[i].AccessTarget;
                    return current != null ? current.AccessTarget : null;
                }
            }
        }

        public string PendingDns
        {
            get
            {
                lock (qlock)
                {
                    for (int i = queue.Count - 1; i >= 0; i--) if (queue[i].DnsTarget != null) return queue[i].DnsTarget;
                    return current != null ? current.DnsTarget : null;
                }
            }
        }

        public static string Clip(string s, int max)
        {
            if (s == null) return "";
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        // ---- Yönetici izni ----
        // Uygulama yönetici izni olmadan açılır (Store paketi kısıtlı "allowElevation" yetkisini kullanmaz; uygulama
        // kendiliğinden yönetici olmaz). Yönetici izni gereken bir iş (DNS değiştirme, erişimi açma/kapatma) istendiğinde
        // Windows'un standart UAC penceresi gösterilir; kullanıcı onaylarsa yönetici izinli yeni bir kopya açılır, istenen
        // işi yapar ve bu kopya kapanır. Kullanıcı "Hayır" derse hiçbir şey değişmez.

        public static readonly bool Elevated = Settings.IsElevated;

        // Yönetici izniyle açılan kopyanın yapacağı iş (Program: --islem=...). Biçim: "dns=<profil>", "dns-oto",
        // "erisim-ac", "erisim-kapat", "baslangic=1|0".
        public static string Intent;

        public const string AccessElevationMessage =
            "Erişim yönetici izni gerektirir. Windows izin istediğinde \"Evet\"i seçin.";

        const string DnsElevationMessage =
            "DNS ayarlarını değiştirmek yönetici izni gerektirir. Windows izin istediğinde \"Evet\"i seçin.";

        const string DeclinedMessage = "Yönetici izni verilmedi; hiçbir ayar değiştirilmedi.";

        const string LeftoverRuleMessage =
            "Önceki oturumdan kalan bir ad çözümleme kuralı var; listedeki sitelere (Discord) ulaşılamayabilir. " +
            "Erişimi açın ya da kapatın (Windows yönetici izni ister). Kural, bilgisayar yeniden başlatılınca da silinir.";

        public void RestartElevated() { RequestElevation(null); }

        // Yönetici izni yoksa işi yönetici izinli kopyaya devreder ve true döner; izin varsa false (iş burada yapılır).
        bool NeedsElevation(string intent)
        {
            if (Elevated) return false;
            if (ui != null && ui.HasThreadAccess) RequestElevation(intent);
            else OnUi(() => RequestElevation(intent));
            return true;
        }

        void RequestElevation(string intent)
        {
            string args = "--yeniden" + (App.Instance != null && App.Instance.WindowOpen ? "" : " --tray") +
                          (intent != null ? " --islem=" + Uri.EscapeDataString(intent) : "");
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath, args) { UseShellExecute = true, Verb = "runas" });
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) // kullanıcı "Hayır" dedi
            {
                Diag.Log("yönetici izni verilmedi" + (intent != null ? " (" + intent + ")" : ""));
                Notify("DNS Pilot", DeclinedMessage, true);
                return;
            }
            catch (Exception ex)
            {
                Diag.Error("yönetici olarak yeniden başlatma", ex);
                Notify("DNS Pilot", "Yönetici izni istenemedi: " + ex.Message, true);
                return;
            }
            Diag.Log("yönetici olarak yeniden başlatılıyor" + (intent != null ? " (" + intent + ")" : ""));
            // Çıkış, isteği başlatan tıklama olayı (anahtar, düğme, tepsi menüsü) bittikten sonra yapılır. Olayın içinden
            // pencereyi kapatıp uygulamadan çıkmak Microsoft.UI.Xaml içinde erişim ihlaliyle çökmeye yol açıyordu.
            if (ui == null || !ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                try { App.Instance.ExitApp(); } catch (Exception ex) { Diag.Error("çıkış", ex); }
            }))
                App.Instance.ExitApp();
        }

        // Yönetici izniyle açılan kopya, izni isteyen işi yapar.
        void RunIntent(string intent)
        {
            Diag.Log("yönetici izniyle istenen iş: " + intent);
            if (intent == "erisim-ac") StartAccess();
            else if (intent == "erisim-kapat") StopAccess();
            else if (intent == "dns-oto") ResetDns();
            else if (intent.StartsWith("dns=", StringComparison.Ordinal))
            {
                string name = intent.Substring(4);
                var profile = ProfileStore.Load().FirstOrDefault(p => p.Name == name);
                if (profile != null) ApplyProfile(profile);
            }
            else if (intent == "baslangic=1") SetAutostart(true);
            else if (intent == "baslangic=0") SetAutostart(false);
        }

        // ---- Açılış ve kapanış ----

        public void StartBackgroundWork()
        {
            // Ayar anahtarı 2.x'ten kalma adıyla korunur (kullanıcının seçimi yükseltmede kaybolmasın).
            // Store sürümü erişimi kendiliğinden başlatmaz (bunun için yönetici izni, yani UAC gerekir); erişim yalnızca
            // kullanıcı açınca başlar. Son oturumda açıktıysa oturum açılışında hatırlatılır.
            bool autoAccess = !Settings.Packaged && Settings.Get("zapret.otomatik", "1") == "1";
            bool accessWasOn = Settings.Get(AccessWasOnKey, "0") == "1";

            if (!Elevated)
            {
                // İzinsiz kopya sistem ayarlarına dokunmaz. Erişim yönetici izni ister: oturum açılışında UAC sorulmaz,
                // kullanıcıya erişimi tek tıkla açabileceği söylenir.
                Diag.Log("yönetici izni yok: sistem ayarı gerektiren arka plan işleri atlandı");
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { Autostart.RepairIfStale(); } catch (Exception ex) { Diag.Error("başlangıç görevi onarımı", ex); }
                    bool leftover = false;
                    try { leftover = Nrpt.Present(); } catch (Exception) { }
                    // Store sürümü: kullanıcı "oturum açılışında başlat"ı seçtiyse yönetici izni (UAC) istenir; izinli kopya
                    // erişimi başlatır (kalan kural da o sırada silinir). Reddedilirse uygulama izinsiz devam eder.
                    if (Settings.Packaged && Program.StartInTray && Settings.Get(PackagedAutoAccessKey, "0") == "1")
                    {
                        Diag.Log("oturum açılışı: erişim için yönetici izni isteniyor");
                        StartAccess();
                    }
                    else if (leftover) { SetAccessError(LeftoverRuleMessage); RaiseUi(); }
                    else if ((autoAccess || accessWasOn) && Program.StartInTray)
                        OnUi(() => Notify("Erişim", "Erişim kapalı. Açmak için bildirim alanındaki DNS Pilot simgesinden \"Erişimi başlat\"ı seçin.", false));
                    RequestRefresh(0);
                });
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Autostart.RepairIfStale(); } catch (Exception ex) { Diag.Error("başlangıç görevi onarımı", ex); }
                LegacyCleanup.RunOnce(); // 2.x klasik kurulumdan kalan Zapret motoru ve sürücü hizmeti
                RequestRefresh(0);
            });

            // 2.x'te Zapret açılırken şifreli DNS'e geçildiyse önceki ayar saklanmıştı; geri yüklenir.
            if (SavedDns != null)
                Enqueue(new Job { Title = "Önceki DNS ayarına dönülüyor", Work = RestoreSavedDns });

            // Yönetici izni bir iş için istendiyse o iş yapılır. Erişimi açma/kapatma isteği "açılışta başlat" ayarından önce gelir.
            // Erişim işi istendiyse kalan kural temizliği de o işin içinde yapılır (Start ve Stop eski kuralı siler).
            string intent = Intent;
            if (intent != null)
            {
                RunIntent(intent);
                if (intent == "erisim-ac" || intent == "erisim-kapat") return;
            }

            if (autoAccess)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    // Açılışta ağ birkaç saniye geç gelebilir.
                    for (int i = 0; i < 60 && !NetworkInterface.GetIsNetworkAvailable(); i++) Thread.Sleep(1000);
                    if (!Bypass.Running) StartAccess();
                });
            }
            else
            {
                // Uygulama erişim açıkken kapanmış/çökmüş olabilir: kalan ad çözümleme kuralı silinir.
                // Kural kalırsa listedeki sitelere (Discord) uygulama açılana kadar ulaşılamaz.
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { if (Nrpt.Present()) { Nrpt.RemoveAll(); DnsManager.FlushCache(); Diag.Log("kalan ad çözümleme kuralı silindi"); } }
                    catch (Exception ex) { Diag.Error("NRPT temizliği", ex); }
                });
            }
        }

        // Çıkışta erişim durur. Sınırlı süre beklenir; takılırsa çıkış yine olur.
        public void Shutdown()
        {
            var t = Task.Run(() =>
            {
                try
                {
                    if (Bypass.Running) { Bypass.Stop(); DiscordFix.StopWatching(); DiscordFix.Remove(m => Diag.Log("erişim: " + m), keepDeadline: true); }
                    RestoreSavedDns();
                }
                catch (Exception ex) { Diag.Error("kapanış", ex); }
            });
            if (!t.Wait(15000)) Diag.Log("kapanış işleri 15 sn içinde bitmedi");
        }

        // ---- DNS ----

        public void ApplyProfile(DnsProfile profile)
        {
            if (NeedsElevation("dns=" + profile.Name)) return;
            Enqueue(new Job
            {
                Kind = "dns",
                Title = profile.Name + " uygulanıyor",
                DnsTarget = profile.Name,
                Work = () =>
                {
                    Step("sunucu deneniyor");
                    if (!Elevated) return DnsElevationMessage;
                    ForgetSavedDns(); // kullanıcı DNS'i kendisi seçti; 2.x'ten kalan kayıt artık geri yüklenmesin
                    return DnsManager.Apply(profile);
                },
                Success = () => profile.Name + " etkinleştirildi.",
            });
        }

        public void ResetDns()
        {
            if (NeedsElevation("dns-oto")) return;
            Enqueue(new Job
            {
                Kind = "dns",
                Title = "Otomatik DNS ayarına dönülüyor",
                DnsTarget = "",
                Work = () => { if (!Elevated) return DnsElevationMessage; ForgetSavedDns(); return DnsManager.ResetToDhcp(); },
                Success = () => "Otomatik DNS ayarına dönüldü.",
            });
        }

        public void FlushCache()
        {
            Enqueue(new Job
            {
                Kind = "flush",
                Title = "DNS önbelleği temizleniyor",
                Work = () => { DnsManager.FlushCache(); return null; },
                Success = () => "DNS önbelleği temizlendi.",
            });
        }

        public void SetUdpFallback(bool on)
        {
            Settings.Set("dns.udp_yedek", on ? "1" : "0");
            // Şifreli bir profil kullanılıyorsa yeni ayar hemen uygulansın.
            var s = snapshot;
            var active = s.Dns.DohOn ? s.Profiles.FirstOrDefault(p => p.Name == s.Dns.Matched && p.Doh != null) : null;
            if (active != null)
            {
                if (NeedsElevation("dns=" + active.Name)) return;
                Enqueue(new Job
                {
                    Kind = "dns",
                    Title = active.Name + " yeniden uygulanıyor",
                    DnsTarget = active.Name,
                    Work = () => Elevated ? DnsManager.Apply(active) : DnsElevationMessage,
                });
            }
            else RaiseUi();
        }

        public Task<List<SpeedResult>> MeasureSpeed()
        {
            return Task.Run(() =>
            {
                var s = snapshot;
                // Sunucular paralel ölçülür (sırayla ölçüm, yanıt vermeyen sunucularda 20 sn'yi buluyordu).
                var tasks = s.Profiles.Select(p => Task.Run(() =>
                {
                    int ms;
                    try { ms = DnsManager.Ping(p.V4[0]); } catch (Exception) { ms = -1; }
                    return new SpeedResult { Name = p.Name, Ms = ms, Current = s.Dns.IsStatic && s.Dns.Matched == p.Name };
                })).ToArray();
                Task.WaitAll(tasks, 15000);
                return tasks.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result)
                            .OrderBy(r => r.Ms < 0 ? int.MaxValue : r.Ms).ToList();
            });
        }

        // ---- 2.x'ten kalan DNS kaydını geri alma ----
        // 2.x'te Zapret açılırken şifreli DNS'e geçildiyse önceki ayar "zapret.onceki_dns" anahtarında saklanıyordu.
        // 3.0 DNS'i kendiliğinden değiştirmez; yükseltmeden sonra kayıt kaldıysa bir kez geri yüklenir.

        const string SavedDnsKey = "zapret.onceki_dns";

        static string SavedDns { get { return Settings.Get(SavedDnsKey, null); } }

        static void ForgetSavedDns() { Settings.Set(SavedDnsKey, null); }

        static string RestoreSavedDns()
        {
            string saved = SavedDns;
            if (saved == null) return null;
            if (!Elevated) return DnsElevationMessage; // kayıt silinmez; yönetici izniyle açılınca geri alınır
            ForgetSavedDns();
            if (Settings.Get("dns.geri_al", "1") != "1") return null;
            Diag.Log("önceki DNS geri yükleniyor: " + saved);
            return DnsManager.Restore(saved);
        }

        // ---- Erişim (sürücüsüz, src\Bypass.cs) ----

        public readonly Bypass Bypass = new Bypass();

        // Kullanıcı erişimi açık bıraktı mı (kapatmadan çıktı ya da oturumu kapattı)? Oturum açılışındaki hatırlatma için.
        const string AccessWasOnKey = "erisim.acik";
        // Store sürümü: oturum açılışında yönetici izni isteyip erişimi başlat (Erişim sayfasındaki seçenek).
        public const string PackagedAutoAccessKey = "erisim.oturum";

        // Discord masaüstü uygulamasının güncelleme kontrolü sürücüsüz yolla geçemez (TLS 1.2, bkz. DiscordFix);
        // bu seçenek Discord'un güncelleme adresini yerel aktarıcıya yönlendirir ve "başarısızsa yine de aç" ayarını yazar.
        public static bool DiscordCompat { get { return Settings.Get("erisim.discord", "1") == "1"; } }

        public void SetDiscordCompat(bool on)
        {
            Settings.Set("erisim.discord", on ? "1" : "0");
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (on && Bypass.Running) { DiscordFix.Ensure(m => Diag.Log("erişim: " + m)); DiscordFix.StartWatching(m => Diag.Log("erişim: " + m)); }
                    else if (!on) { DiscordFix.StopWatching(); DiscordFix.Remove(m => Diag.Log("erişim: " + m)); }
                }
                catch (Exception ex) { Diag.Error("Discord ayarı", ex); }
            });
        }

        // Bölme biçimi ya da site listesi değişti: erişim açıksa (veya açılmak üzereyse) yeniden başlatılır.
        public void AccessSettingsChanged()
        {
            bool on = PendingAccess ?? snapshot.AccessOn;
            if (on) StartAccess(); else RequestRefresh(0);
        }

        public void StartAccess()
        {
            if (NeedsElevation("erisim-ac")) return;
            Enqueue(new Job
            {
                Kind = "access",
                Title = "Erişim başlatılıyor",
                NotifyTitle = "Erişim",
                AccessTarget = true,
                Work = () =>
                {
                    if (!Elevated) { SetAccessError(AccessElevationMessage); return AccessElevationMessage; }
                    Bypass.Log = m => Diag.Log("erişim: " + m);
                    Bypass.Verbose = Settings.Get("erisim.kayit", "0") == "1";
                    Bypass.Hosts = SiteList.Load;
                    Bypass.SplitMode mode;
                    Bypass.Mode = Enum.TryParse(Settings.Get("erisim.bolme", "TlsRecord"), out mode) ? mode : Bypass.SplitMode.TlsRecord;
                    if (Bypass.Running) Bypass.Stop();
                    Step("ad çözümleme kuralı ekleniyor");
                    string error = Bypass.Start();
                    if (error == null && DiscordCompat) { DiscordFix.Ensure(m => Diag.Log("erişim: " + m)); DiscordFix.StartWatching(m => Diag.Log("erişim: " + m)); }
                    if (error == null) Settings.Set(AccessWasOnKey, "1");
                    SetAccessError(error);
                    return error;
                },
                Success = () => "Erişim etkin. Discord'u yeniden başlatmanız gerekebilir.",
            });
        }

        public void StopAccess()
        {
            AccessError = null;
            // İzinsiz kopyada erişim çalışmaz; yalnızca önceki oturumdan kalan kural varsa silmek için yönetici izni gerekir.
            bool leftover = false;
            if (!Elevated) try { leftover = Nrpt.Present(); } catch (Exception) { }
            if (leftover && NeedsElevation("erisim-kapat")) return;
            Enqueue(new Job
            {
                Kind = "access",
                Title = "Erişim durduruluyor",
                NotifyTitle = "Erişim",
                AccessTarget = false,
                Work = () =>
                {
                    if (Bypass.Running) Bypass.Stop();
                    else if (Nrpt.Present()) Nrpt.RemoveAll(); // önceki oturumdan (çökme) kalan kural
                    DiscordFix.StopWatching();
                    DiscordFix.Remove(m => Diag.Log("erişim: " + m));
                    Settings.Set(AccessWasOnKey, null);
                    return null;
                },
                Success = () => "Erişim durduruldu.",
            });
        }

        // ---- Windows ile başlat ----

        public bool? AutostartEnabled { get { return snapshot.Autostart; } }

        public void SetAutostart(bool on)
        {
            // Store sürümü Windows'un paket başlangıç görevini kullanır (yönetici izni gerekmez). Klasik kurulumun görevi
            // yönetici izniyle başladığından oluşturulması da yönetici izni ister.
            if (!Settings.Packaged && NeedsElevation(on ? "baslangic=1" : "baslangic=0")) return;
            Enqueue(new Job
            {
                Kind = "autostart",
                Title = on ? "Başlangıç görevi oluşturuluyor" : "Başlangıç görevi kaldırılıyor",
                NotifyTitle = "Başlangıç ayarı",
                Work = () =>
                {
                    string error = on ? Autostart.Enable() : Autostart.Disable();
                    snapshot.Autostart = Autostart.IsEnabled();
                    return error;
                },
            });
        }

        // ---- Tanılama ----

        // Hata bildirimine eklenmek üzere: sürüm, ağ ve DNS durumu, ayarlar, son kayıt satırları. Kişisel veri içermez
        // (kullanıcı adı ve klasör yolları temizlenir); kullanıcı yapıştırmadan önce görebilir.
        public static readonly string DiagnosticsFile = Path.Combine(Path.GetTempPath(), "DnsPilot-tanilama.txt");

        public Task<string> DiagnosticsText()
        {
            return Task.Run(() =>
            {
                var sb = new StringBuilder();
                var s = snapshot;
                sb.AppendLine("### DNS Pilot tanılama");
                sb.AppendLine("Sürüm: " + typeof(AppController).Assembly.GetName().Version + (Settings.Packaged ? " (Store)" : " (klasik kurulum)"));
                sb.AppendLine("Windows: " + BugReport.WindowsVersion());
                sb.AppendLine("Zaman: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("İş: " + (Activity ?? "boşta"));
                sb.AppendLine();
                sb.AppendLine("DNS: " + s.Dns.Summary);
                sb.AppendLine("Sunucular: " + string.Join(", ", s.Dns.Servers));
                sb.AppendLine("Şifresiz DNS'e geri dönüş: " + (DnsManager.UdpFallback ? "açık" : "kapalı") +
                              " · 2.x'ten saklanan DNS: " + (SavedDns ?? "yok"));
                sb.AppendLine("Erişim: " + (s.AccessOn ? "etkin · " + Bypass.Connections + " bağlantı" : "kapalı") +
                              " · bölme " + Settings.Get("erisim.bolme", "TlsRecord") + " · Discord uyumluluğu " + (DiscordCompat ? "açık" : "kapalı"));
                try
                {
                    foreach (var n in DnsManager.ActiveAdapters())
                        sb.AppendLine("Bağdaştırıcı: " + n.Name + " · " + n.Description + " · " + n.NetworkInterfaceType);
                }
                catch (Exception) { }
                sb.AppendLine();
                sb.AppendLine("--- ayarlar.txt");
                try
                {
                    string path = Path.Combine(Settings.AppDir, "ayarlar.txt");
                    if (File.Exists(path)) sb.AppendLine(File.ReadAllText(path).Trim());
                }
                catch (Exception) { }
                sb.AppendLine();
                sb.AppendLine("--- netsh dns show encryption (özet)");
                var r = ProcessRunner.Run(Path.Combine(Environment.SystemDirectory, "netsh.exe"), "dns show encryption", 10000);
                foreach (var line in r.Output.Split('\n'))
                {
                    string t = line.Trim();
                    if (t.Length > 0 && t.IndexOf(':') > 0) sb.AppendLine(t);
                }
                sb.AppendLine();
                try { sb.Append(NetCheck.Run(Bypass)); }
                catch (Exception ex) { sb.AppendLine("bağlantı testleri çalışmadı: " + ex.GetBaseException().Message); }
                sb.AppendLine();
                sb.AppendLine("--- son kayıtlar");
                sb.Append(Diag.Recent(150));
                string text = Scrub(sb.ToString());
                // Pano boyut sınırına takılırsa ya da yapıştırılamazsa diye dosyaya da yazılır.
                try { File.WriteAllText(DiagnosticsFile, text, new UTF8Encoding(false)); } catch (Exception) { }
                return text;
            });
        }

        static string Scrub(string text)
        {
            string user = Environment.UserName;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile)) text = text.Replace(profile, "%USERPROFILE%");
            if (!string.IsNullOrEmpty(user) && user.Length > 2) text = text.Replace(user, "<kullanıcı>");
            return text;
        }
    }

    public class SpeedResult
    {
        public string Name;
        public int Ms;
        public bool Current;
    }

    // Windows ile başlat.
    //  - Store sürümü: paketin kendi başlangıç görevi (AppxManifest: windows.startupTask). Uygulama oturum açılışında
    //    yönetici izni olmadan bildirim alanında başlar; Görev Yöneticisi → Başlangıç uygulamaları'nda görünür ve
    //    paket kaldırılınca Windows tarafından silinir.
    //  - Klasik kurulum: yönetici yetkisiyle sessizce başlamak için görev zamanlayıcı (Run anahtarı her açılışta UAC sorar).
    static class Autostart
    {
        const string StartupTaskId = "DNSPilotStartup";

        static Windows.ApplicationModel.StartupTask PackageTask()
        {
            return Windows.ApplicationModel.StartupTask.GetAsync(StartupTaskId).AsTask().GetAwaiter().GetResult();
        }

        static bool PackageTaskEnabled()
        {
            var state = PackageTask().State;
            return state == Windows.ApplicationModel.StartupTaskState.Enabled ||
                   state == Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
        }

        static string EnablePackageTask()
        {
            var state = PackageTask().RequestEnableAsync().AsTask().GetAwaiter().GetResult();
            switch (state)
            {
                case Windows.ApplicationModel.StartupTaskState.Enabled:
                case Windows.ApplicationModel.StartupTaskState.EnabledByPolicy:
                    return null;
                case Windows.ApplicationModel.StartupTaskState.DisabledByUser:
                    return "Windows ile başlatma Görev Yöneticisi'nde kapatılmış. Görev Yöneticisi → Başlangıç uygulamaları'ndan DNS Pilot'u etkinleştirin.";
                case Windows.ApplicationModel.StartupTaskState.DisabledByPolicy:
                    return "Windows ile başlatma bu bilgisayarda yönetici ilkesiyle kapatılmış.";
                default:
                    return "Windows ile başlatma etkinleştirilemedi (" + state + ").";
            }
        }

        // 3.0.0 test paketleri yönetici yetkili "DNSPilot" görevini kuruyordu. Store sürümü artık kullanmaz: görev silinir
        // (yönetici izni varsa), kullanıcı açmışsa paket başlangıç görevine taşınır.
        static void MigratePackagedTask()
        {
            if (Settings.Get(WantKey, "0") == "1")
            {
                try { if (!PackageTaskEnabled()) EnablePackageTask(); } catch (Exception ex) { Diag.Error("başlangıç görevi taşıma", ex); }
                if (!Settings.IsElevated) return; // eski görev yönetici izniyle açılınca silinir
                Settings.Set(WantKey, null);
            }
            if (Settings.IsElevated && DnsManager.Run("schtasks.exe", "/query /tn \"DNSPilot\"", null) == 0)
            {
                DnsManager.Run("schtasks.exe", "/delete /tn \"DNSPilot\" /f", null);
                Diag.Log("eski yönetici yetkili başlangıç görevi silindi");
            }
        }
        // Görev Zamanlayıcı'da görünen ad. Store sürümü ayrı ad kullanır; klasik kurulumla çakışmaz.
        static readonly string TaskName = Settings.Packaged ? "DNSPilot" : "DNS Pilot";
        static string TaskArg { get { return "\"" + TaskName + "\""; } }
        // 1.x (WinForms) sürümünün görev adı; ilk açılışta yeni ada taşınır.
        const string LegacyTaskName = "DnsDegistirici";

        // Store sürümü: MSIX kaldırılırken uygulama kodu çalışmaz, görevi silecek bir kanca yoktur. Görev bu yüzden
        // süreli kurulur (tetikleyicinin bitiş tarihi + "süresi dolunca sil") ve her açılışta uzatılır. Uygulama
        // kaldırılınca uzatan kalmaz; görev en geç bu süre sonunda Windows tarafından silinir.
        const int LifetimeDays = 14;
        // Kullanıcı "Windows ile başlat"ı açtı. Uzun süre oturum açılmazsa görevin süresi dolabilir; bu anahtar
        // sayesinde bir sonraki açılışta yeniden kurulur. Paket kaldırılınca ayar dosyası da silinir.
        const string WantKey = "baslangic.gorev";

        public static bool IsEnabled()
        {
            if (Settings.Packaged) return PackageTaskEnabled();
            return DnsManager.Run("schtasks.exe", "/query /tn " + TaskArg, null) == 0;
        }

        // Görev başka bir exe'yi (eski WinForms sürümü, taşınmış/yeniden kurulmuş kopya) çalıştırıyorsa
        // bu exe'ye sessizce yeniden yönlendirilir. Açılışta çağrılır.
        public static void RepairIfStale()
        {
            if (Settings.Packaged)
            {
                MigratePackagedTask();
                return;
            }
            if (!Settings.IsElevated) return; // klasik görev yönetici izniyle onarılır
            try
            {
                if (!Settings.Packaged && DnsManager.Run("schtasks.exe", "/query /tn " + LegacyTaskName, null) == 0)
                {
                    // Eski adlı görev: aynı ayarla yeni adla oluştur, eskisini sil.
                    if (Enable() == null) DnsManager.Run("schtasks.exe", "/delete /tn " + LegacyTaskName + " /f", null);
                    return;
                }
                if (!IsEnabled())
                {
                    if (Settings.Packaged && Settings.Get(WantKey, "0") == "1")
                    {
                        Diag.Log("süresi dolan başlangıç görevi yeniden oluşturuldu");
                        Enable();
                    }
                    return;
                }
                string text = ProcessRunner.Run("schtasks.exe", "/query /tn " + TaskArg + " /xml").Output;
                if (text.IndexOf(SecurityElement.Escape(LaunchPath()), StringComparison.OrdinalIgnoreCase) >= 0 &&
                    text.IndexOf("--tray", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // 3.0.0 ve öncesi görevi öncelik 7 ile kuruyordu: süreç düşük CPU, düşük G/Ç ve bellek önceliği 2 ile
                    // başlıyordu. Bellek baskısında (oyun + yayın) Windows önce bu sürecin sayfalarını atıyor, geri yüklerken
                    // de düşük G/Ç önceliğiyle bekletiyordu; yerel DNS ve aktarılan bağlantılar dakikalarca yanıtsız kalıyordu.
                    if (text.IndexOf("<Priority>7</Priority>", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Diag.Log("başlangıç görevi normal öncelikle yeniden oluşturuldu");
                        Enable();
                    }
                    else if (Settings.Packaged && NeedsExtension(text))
                    {
                        string error = Enable();
                        Diag.Log("başlangıç görevinin süresi uzatıldı" + (error != null ? " · " + error.Trim() : ""));
                    }
                    return;
                }

                // Görev başka bir exe'yi gösteriyor. Yalnızca o exe artık yoksa (taşınmış, silinmiş, eski sürüm) bu kopyaya
                // yönlendirilir. Var olan başka bir kurulumun görevi ele geçirilmez: önceden ikinci bir kopyayı (geliştirme,
                // taşınabilir, test) bir kez açmak, Windows açılışında hep o kopyanın başlamasına yol açıyordu.
                var m = System.Text.RegularExpressions.Regex.Match(text, "<Command>(.*?)</Command>");
                string target = m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim().Trim('"')) : null;
                if (!string.IsNullOrEmpty(target) && File.Exists(target) &&
                    text.IndexOf("--tray", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Diag.Log("başlangıç görevi başka bir kopyayı gösteriyor, dokunulmadı: " + target);
                    return;
                }
                Diag.Log("başlangıç görevi bu kopyaya yönlendirildi (önceki hedef: " + (target ?? "?") + ")");
                Enable();
            }
            catch (Exception ex) { Diag.Error("başlangıç görevi onarımı", ex); }
        }

        // Bitiş tarihi yoksa (3.0.0 ve öncesinin süresiz görevi) ya da en az bir gün önce uzatıldıysa yeniden kurulur.
        static bool NeedsExtension(string xml)
        {
            var m = System.Text.RegularExpressions.Regex.Match(xml, "<EndBoundary>(.*?)</EndBoundary>");
            DateTime end;
            if (!m.Success || !DateTime.TryParse(m.Groups[1].Value.Trim(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal, out end))
                return true;
            return end < DateTime.Now.AddDays(LifetimeDays - 1);
        }

        static string LaunchPath()
        {
            if (!Settings.Packaged) return Environment.ProcessPath;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "Microsoft", "WindowsApps", "dnspilot.exe");
        }

        public static string Enable()
        {
            if (Settings.Packaged) return EnablePackageTask();
            string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
            string exe = SecurityElement.Escape(LaunchPath());
            var now = DateTime.Now;
            string bounds = Settings.Packaged
                ? "<StartBoundary>" + now.ToString("s") + "</StartBoundary><EndBoundary>" + now.AddDays(LifetimeDays).ToString("s") + "</EndBoundary>"
                : "";
            string expire = Settings.Packaged ? "<DeleteExpiredTaskAfter>PT0S</DeleteExpiredTaskAfter>" : "";
            string xml =
@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers><LogonTrigger>" + bounds + @"<Enabled>true</Enabled><UserId>" + user + @"</UserId></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>" + user + @"</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    " + expire + @"
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context=""Author""><Exec><Command>" + exe + @"</Command><Arguments>--tray</Arguments></Exec></Actions>
</Task>";
            string file = Path.Combine(Path.GetTempPath(), "DnsPilot-task.xml");
            File.WriteAllText(file, xml, Encoding.Unicode);
            var log = new StringBuilder();
            DnsManager.Run("schtasks.exe", "/create /tn " + TaskArg + " /xml \"" + file + "\" /f", log);
            File.Delete(file);
            if (log.Length == 0 && Settings.Packaged) Settings.Set(WantKey, "1");
            return log.Length == 0 ? null : log.ToString();
        }

        public static string Disable()
        {
            if (Settings.Packaged)
            {
                PackageTask().Disable();
                Settings.Set(WantKey, null);
                return null;
            }
            var log = new StringBuilder();
            DnsManager.Run("schtasks.exe", "/delete /tn " + TaskArg + " /f", log);
            if (Settings.Packaged) Settings.Set(WantKey, null);
            return log.Length == 0 ? null : log.ToString();
        }
    }

    // Bildirim kimliği: paketlenmemiş uygulamada başlıktaki ad/simge, bu AppUserModelID'yi taşıyan
    // Başlat menüsü kısayolundan okunur (WinForms sürümündeki Notifications.RegisterIdentity ile aynı).
    static class Identity
    {
        public const string AppId = "DnsPilot.Desktop";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        public static void Register()
        {
            if (Settings.Packaged) return;
            try
            {
                string logo = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId))
                {
                    key.SetValue("DisplayName", "DNS Pilot");
                    key.SetValue("IconUri", logo);
                }
                SetCurrentProcessExplicitAppUserModelID(AppId);

                string exe = Environment.ProcessPath;
                string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "DNS Pilot.lnk");
                string user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DNS Pilot.lnk");
                if (File.Exists(common))
                {
                    Shortcut.Write(common, null, AppId);
                    if (File.Exists(user)) File.Delete(user);
                }
                else Shortcut.Write(user, exe, AppId);
            }
            catch (Exception) { }
        }
    }
}
