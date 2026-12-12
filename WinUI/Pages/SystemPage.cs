using System.Diagnostics;
using DnsDegistirici;
using Microsoft.UI.Xaml.Controls;

namespace DnsPilot.Pages
{
    public sealed class SystemPage : SettingsPageBase
    {
        public SystemPage() : base("Sistem") { }

        string copied;

        async void CopyDiagnostics()
        {
            try
            {
                copied = "Bağlantı testleri çalışıyor (10-15 sn)…";
                Rebuild();
                string text = await App.DiagnosticsText();
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                copied = "Panoya kopyalandı. Hata bildiriminin \"Ek bilgi\" alanına yapıştırabilirsiniz (Ctrl+V). Dosya olarak da kaydedildi: " +
                         AppController.DiagnosticsFile;
            }
            catch (System.Exception ex)
            {
                DnsDegistirici.Diag.Error("tanılama kopyalama", ex);
                copied = "Kopyalanamadı: " + ex.Message + " · Kayıt dosyası: " + DnsDegistirici.Diag.FilePath;
            }
            Rebuild();
        }

        protected override void Build(StackPanel s)
        {
            s.Children.Add(Card("", "Windows ile başlat",
                DnsDegistirici.Settings.Packaged
                    ? "Oturum açtığınızda uygulama bildirim alanında başlar. Görev Yöneticisi → Başlangıç uygulamaları'ndan da yönetebilirsiniz."
                    : "Oturum açtığınızda uygulama, yönetici onayı istemeden bildirim alanında başlar.",
                Toggle(App.AutostartEnabled == true, App.SetAutostart, App.AutostartEnabled.HasValue)));
            s.Children.Add(Link("", "Uygulama klasörünü aç",
                "DNS profillerinin, ayarların ve site listesinin bulunduğu klasörü Dosya Gezgini'nde açar.",
                () => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Settings.AppDir + "\"") { UseShellExecute = false })));

            Section(s, "Hakkında");
            s.Children.Add(Card("", "DNS Pilot",
                "Sürüm " + AppVersion));

            Section(s, "Destek");
            s.Children.Add(Card("\uEBE8", "Hata bildir",
                "GitHub'da hazır doldurulmuş bir hata bildirimi açar. Uygulama sürümü, Windows sürümü ve erişim durumu eklenir; göndermeden önce her şeyi görüp düzenleyebilirsiniz.",
                Btn("Hata bildir", BugReport.Open, true, true)));
            s.Children.Add(Card("", "Tanılama bilgilerini kopyala",
                copied ?? "DNS ve erişim durumu, Discord adreslerine bağlantı testleri (DNS, sertifika, DPI), ağ ortamı, ayarlar ve son işlem kayıtları panoya kopyalanır. " +
                "Hata bildiriminin \"Ek bilgi\" alanına yapıştırın; " +
                "kullanıcı adınız ve klasör yollarınız çıkarılır.",
                Btn("Kopyala", CopyDiagnostics)));
            s.Children.Add(Link("\uE943", "Kaynak kodu", "DNS Pilot açık kaynaklıdır. Kaynak kodu ve sürüm notları GitHub'da.", BugReport.OpenRepo));
        }
    }
}
