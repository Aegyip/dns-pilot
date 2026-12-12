using System;
using System.Linq;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DnsPilot
{
    public static class Program
    {
        // WinForms sürümüyle aynı adlar: ikisi aynı anda çalışıp ayarları birbirinden değiştirmesin.
        public const string MutexName = "DnsDegistirici_TekKopya";
        public const string ShowEventName = "DnsDegistirici_Goster";

        // Görev zamanlayıcıdan (oturum açılışı) başlatıldığında pencere açılmaz, yalnızca tepsi simgesi.
        public static bool StartInTray;

        [STAThread]
        static int Main(string[] args)
        {
            // netsh/schtasks çıktısı OEM kod sayfasıyla (Türkçe: 857) okunur. .NET Framework bunu hazır tanır;
            // .NET 8'de sağlayıcı kaydedilmezse Encoding.GetEncoding NotSupportedException fırlatıp uygulamayı çökertiyordu.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

            // Kaldırıcı çağırır: DNS Pilot'un yaptığı DNS ayarını geri al, arayüz açmadan çık.
            if (args.Any(a => string.Equals(a, "--dns-sifirla", StringComparison.OrdinalIgnoreCase)))
                return ResetDnsForUninstall();

            bool restarted = args.Any(a => string.Equals(a, "--yeniden", StringComparison.OrdinalIgnoreCase));

            // Klasik kurulum eskisi gibi açılışta yönetici izni ister (exe bildirimi "asInvoker": Store paketi kendiliğinden
            // yönetici olmaz). Kullanıcı "Hayır" derse uygulama izinsiz açılır; izin gereken işlerde yeniden sorulur.
            if (!DnsDegistirici.Settings.Packaged && !DnsDegistirici.Settings.IsElevated && !restarted)
            {
                try
                {
                    string forward = string.Join(" ", args.Select(a => "\"" + a.Replace("\"", "") + "\""));
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath, "--yeniden " + forward)
                    { UseShellExecute = true, Verb = "runas" });
                    return 0;
                }
                catch (Exception) { } // reddedildi: izinsiz devam
            }

            foreach (var a in args)
                if (a.StartsWith("--islem=", StringComparison.OrdinalIgnoreCase))
                    AppController.Intent = Uri.UnescapeDataString(a.Substring(8));

            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                // "Yönetici olarak yeniden başlat": eski kopya kapanırken yenisi birkaç saniye bekler.
                if (!created && restarted)
                {
                    try { created = mutex.WaitOne(15000); }
                    catch (AbandonedMutexException) { created = true; }
                }
                if (!created)
                {
                    // Zaten çalışıyor: çalışan kopyanın penceresini öne getir.
                    try { using (var show = EventWaitHandle.OpenExisting(ShowEventName)) show.Set(); }
                    catch (Exception) { }
                    return 0;
                }

                StartInTray = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
                NormalizePriority();
                WinRT.ComWrappersSupport.InitializeComWrappers();
                // Store sürümü oturum açılışında paketin başlangıç göreviyle başlar (komut satırı argümanı yoktur).
                if (DnsDegistirici.Settings.Packaged && !StartInTray)
                {
                    try
                    {
                        var activation = Windows.ApplicationModel.AppInstance.GetActivatedEventArgs();
                        if (activation != null && activation.Kind == Windows.ApplicationModel.Activation.ActivationKind.StartupTask)
                            StartInTray = true;
                    }
                    catch (Exception ex) { DnsDegistirici.Diag.Log("açılış türü okunamadı: " + ex.Message); }
                }
                Application.Start(p =>
                {
                    var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    new App();
                });
            }
            return 0;
        }

        // Görev Zamanlayıcı'dan başlayan süreç görevin önceliğini alır (eski görevlerde 7: düşük CPU, düşük G/Ç, bellek
        // önceliği 2). Yerel DNS ve bağlantı aktarıcısı Discord trafiğinin yolunda olduğundan süreç her zaman normal
        // öncelikle çalışır; görev henüz güncellenmemiş olsa da.
        static void NormalizePriority()
        {
            try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal; }
            catch (Exception ex) { DnsDegistirici.Diag.Log("süreç önceliği ayarlanamadı: " + ex.Message); }
            try
            {
                uint memPriority = 5; // MEMORY_PRIORITY_NORMAL
                SetProcessInformation(GetCurrentProcess(), 0 /* ProcessMemoryPriority */, ref memPriority, sizeof(uint));
                int ioPriority = 2; // IoPriorityNormal
                NtSetInformationProcess(GetCurrentProcess(), 33 /* ProcessIoPriority */, ref ioPriority, sizeof(int));
            }
            catch (Exception ex) { DnsDegistirici.Diag.Log("bellek/G/Ç önceliği ayarlanamadı: " + ex.Message); }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref uint info, int size);
        [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtSetInformationProcess(IntPtr h, int cls, ref int info, int size);

        // 2.x'te Zapret'in kaydettiği önceki DNS varsa ona, yoksa DNS bu uygulamanın bir profilindeyse otomatik (DHCP) ayara döner.
        // Kullanıcının kendi girdiği, profillerde olmayan bir DNS'e dokunulmaz.
        static int ResetDnsForUninstall()
        {
            try
            {
                string saved = DnsDegistirici.Settings.Get("zapret.onceki_dns", null);
                string error;
                if (saved != null) error = DnsDegistirici.DnsManager.Restore(saved);
                else
                {
                    var state = DnsDegistirici.DnsManager.GetState(DnsDegistirici.ProfileStore.Load());
                    error = state.IsStatic && state.Matched != null ? DnsDegistirici.DnsManager.ResetToDhcp() : null;
                }
                DnsDegistirici.Diag.Log("kaldırma: DNS geri alındı" + (error != null ? " · " + error : ""));
                return error == null ? 0 : 1;
            }
            catch (Exception ex)
            {
                DnsDegistirici.Diag.Error("kaldırma: DNS geri alma", ex);
                return 1;
            }
        }
    }
}
