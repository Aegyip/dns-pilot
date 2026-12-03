<p align="center">
  <img src="docs/img/banner.png" alt="DNS Pilot — Windows için şifreli DNS ve erişim aracı" width="100%">
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows11&logoColor=white" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/.NET%208-WinUI%203-512BD4?logo=dotnet&logoColor=white" alt=".NET 8 · WinUI 3">
  <img src="https://img.shields.io/badge/DNS%20over%20HTTPS-destekli-16A34A" alt="DNS over HTTPS">
  <img src="https://img.shields.io/badge/Microsoft%20Store-incelemede-F59E0B?logo=microsoftstore&logoColor=white" alt="Microsoft Store: incelemede">
  <img src="https://img.shields.io/badge/fiyat-%C3%BCcretsiz-2155F2" alt="Ücretsiz">
</p>

<p align="center">
  <b>Tek tıkla şifreli DNS'e geçin; Discord gibi kısıtlanan hizmetlere sürücü kurmadan erişin.</b><br>
  Bildirim alanında sessizce çalışan, Windows 11 tasarımında hafif bir ağ aracı.
</p>

<p align="center">
  <a href="#-öne-çıkanlar">Öne çıkanlar</a> ·
  <a href="#-ekran-görüntüleri">Ekran görüntüleri</a> ·
  <a href="#-kurulum">Kurulum</a> ·
  <a href="#-nasıl-kullanılır">Kullanım</a> ·
  <a href="#-yönetici-izni-ve-sistemde-yapılan-değişiklikler">Yönetici izni</a> ·
  <a href="#-english-summary">English</a> ·
  <a href="https://github.com/Aegyip/dns-pilot/issues/new?template=hata-bildirimi.yml">Hata bildir</a>
</p>

---

<p align="center">
  <img src="docs/img/tepsi-menusu.gif" alt="Tepsi menüsünden tek tıkla şifreli DNS'e geçiş" width="80%">
  <br><sub>Tepsi menüsünden AdGuard'a geçiş: simgedeki nokta yeşile döner, Windows bildirimi onaylar.</sub>
</p>

## ✨ Öne çıkanlar

<p align="center">
  <img src="docs/img/ozellikler.png" alt="Şifreli DNS, sürücüsüz erişim, anlık durum, hız testi, Windows 11 tasarımı, Windows ile başlat, gizlilik" width="100%">
</p>

## 🖼️ Ekran görüntüleri

<p align="center">
  <img src="docs/img/uygulama-turu.gif" alt="DNS Pilot uygulama turu" width="100%">
</p>

<p align="center">
  <img src="docs/img/ekranlar.png" alt="Giriş, Erişim, DNS ve hız testi sayfaları ile tepsi menüsü" width="100%">
</p>

## 📦 Kurulum

<p align="center">
  <img src="docs/img/kurulum.png" alt="1. Microsoft Store'dan edinin, 2. yönetici iznine Evet deyin, 3. DNS Pilot bildirim alanında hazır" width="100%">
</p>

<p align="center">
  <a href="https://apps.microsoft.com/detail/9PL0M0W0MP7L"><img src="https://img.shields.io/badge/Microsoft%20Store'dan%20edinin-0078D4?style=for-the-badge&logo=microsoftstore&logoColor=white" alt="Microsoft Store'dan edinin"></a>
  <br><sub>Store incelemesi sürüyor; yayımlandığında bu bağlantı etkinleşir. Güncellemeler Store üzerinden otomatik gelir.</sub>
</p>

<details>
<summary><b>Kaynaktan derleme</b></summary>

Uygulama WinUI 3 (Windows App SDK) ile yazılmıştır. Derlemek için **.NET 8 SDK** gerekir (`winget install Microsoft.DotNet.SDK.8`); Visual Studio gerekmez, NuGet paketleri ilk derlemede indirilir.

```powershell
dotnet build WinUI\DnsPilot.WinUI.csproj -c Debug -p:Platform=x64
```

Çıktı: `bin\winui\DnsPilot.exe`. DNS ayarlarını değiştirebilmek için uygulama yönetici izniyle açılır.
</details>

## 🧭 Nasıl kullanılır

### Simgedeki nokta ne anlatır?

<p align="center">
  <img src="docs/img/durum.png" alt="Yeşil: şifreli DNS, mor: özel şifresiz DNS, gri: modem/ISS, turuncu: erişim etkin, kırmızı: bağlantı yok" width="100%">
</p>

### Sürücüsüz erişim

3.0'dan itibaren DNS Pilot kendi erişim motorunu kullanır; önceki sürümlerdeki üçüncü taraf motor ve sürücüsü kaldırıldı. Hiçbir sürücü ya da hizmet kurulmaz. 2.x klasik kurulumdan yükseltirken eski motor ve sürücü hizmeti ilk açılışta temizlenir, site listesi `siteler.txt`'ye taşınır.

- Windows'un ad çözümleme ilkesine (NRPT) geçici bir kural eklenir: yalnızca site listesindeki adlar (discord.com …) uygulamanın yerel DNS'ine (`127.88.0.1`) sorulur, diğer her şey eskisi gibi çözülür. Kural yeniden başlatınca kendiliğinden silinir.
- Bu adlara açılan bağlantılar `127.88.0.1:443`'e gelir; uygulama site adını okuyup gerçek sunucuya doğrudan bağlanır ve yalnızca ilk paketi (TLS ClientHello) iki TLS kaydına bölerek gönderir. Şifre çözülmez, trafik uzak bir sunucudan dolaşmaz, **ping değişmez**. Discord sesi (UDP) bu yola hiç uğramaz.
- Discord masaüstü güncelleyicisi yalnızca TLS 1.2 konuşur; TLS 1.2'de sunucu sertifikası şifresiz gittiği için DPI onu tanıyıp keser. **Discord uyumluluğu** seçeneği Discord'un güncelleme adresini bu bilgisayardaki aktarıcıya (`http://127.88.0.1:33080/`) çevirir; aktarıcı isteği `updates.discord.com`'a TLS 1.3 ile iletir, güncellemeler normal şekilde iner. Aktarıcıya ulaşılamazsa Discord'un "güncelleme denetimi başarısızsa yine de aç" ayarı sayesinde Discord birkaç saniye sonra yüklü sürümle açılır.

### Sorun olursa
- İnternet kesilirse menüden **Otomatik (modem / ISS)** seçin.
- Bir site bozulursa **erişimi durdurun** ya da **Erişim → Bölme biçimi** altından başka bir biçim deneyin.
- Uygulamadan çıkıldığında erişim de kapanır; ad çözümleme kuralı ve Discord'un güncelleme adresi geri alınır. Seçtiğiniz DNS sunucusu ise siz değiştirene kadar kalır.
- Sorunu bildirirken **Ayarlar → Sistem → Tanılama bilgilerini kopyala** ile alınan metni bildirime ekleyin. Kayıt dosyası: `%TEMP%\DnsPilot-kayit.txt`.

## 🔐 Yönetici izni ve sistemde yapılan değişiklikler

DNS sunucusunu değiştirmek ve ad çözümleme kuralı eklemek Windows'ta yalnızca yöneticiye açıktır; kullanıcı başına bir yolu yoktur. Bu yüzden DNS Pilot açılırken standart Windows izin penceresiyle (UAC) bir kez yönetici izni ister. Sürücü, hizmet ya da VPN kurmaz.

| Değişiklik | Ne zaman | Nasıl geri alınır |
|---|---|---|
| Ağ bağdaştırıcısının DNS sunucuları ve DNS over HTTPS ayarı (`netsh`, Windows DNS istemcisi) | Bir DNS profili seçtiğinizde | **Otomatik (modem / ISS)** seçince. Uygulama kapanınca seçiminiz kalır. |
| Ad çözümleme ilkesi (NRPT) kuralı, `HKLM` altında geçici anahtar | Erişim açıldığında | Erişim kapanınca ya da uygulamadan çıkınca silinir; bilgisayar yeniden başlatılınca da kendiliğinden silinir. |
| Discord'un `settings.json` dosyasında güncelleme adresi ve güncelleme denetimi süresi | Erişim ve **Discord uyumluluğu** açıkken | Erişim kapatılınca ikisi de silinir; uygulamadan çıkınca güncelleme adresi geri alınır. |
| Görev Zamanlayıcı'da `DNSPilot` görevi (oturum açılınca en yüksek yetkiyle başlar, izin penceresi çıkmaz) | Yalnızca **Sistem → Windows ile başlat** açılırsa; varsayılan olarak kapalıdır | Ayar kapatılınca silinir. Store sürümünde görev 14 gün sonra kendiliğinden sona erip silinir; uygulama her açılışta bu süreyi uzatır. |

### Kaldırma

- **Microsoft Store sürümü:** Ayarlar → Uygulamalar → Yüklü uygulamalar → DNS Pilot → Kaldır. Windows, Store uygulamasını kaldırırken uygulamanın kodunu çalıştırmaz. Bu yüzden kaldırmadan önce DNS'i **Otomatik (modem / ISS)** yapın ve **Windows ile başlat**'ı kapatın. Kapatmayı unutursanız başlangıç görevi en geç 14 gün içinde kendiliğinden silinir. Ayar dosyaları Windows tarafından silinir.
- **Klasik kurulum:** Ayarlar → Uygulamalar'dan ya da `uninstall.exe /uninstall` ile kaldırılır. Kaldırıcı başlangıç görevini siler ve DNS'i uygulamanın profillerinden birindeyse otomatik ayara döndürür.

<details>
<summary><b>🛠️ Geliştirme</b></summary>

| Komut | Çıktı |
|---|---|
| `dotnet build WinUI\DnsPilot.WinUI.csproj -c Debug -p:Platform=x64` | `bin\winui\DnsPilot.exe` (geliştirme; veri dosyaları üstteki `bin\`'de aranır) |
| `powershell -ExecutionPolicy Bypass -File WinUI\publish.ps1` | `dist\winui-publish\` (.NET ve Windows App SDK gömülü dağıtım klasörü) |
| `powershell -ExecutionPolicy Bypass -File installer\build-setup.ps1` | `dist\DNSPilot-Setup-<sürüm>.exe` (sessiz kurulum `/S`, kaldırma `/uninstall /S`) |
| `powershell -ExecutionPolicy Bypass -File msix\build-msix.ps1 -Tools <SDK x64>` | `dist\DNSPilot.msix` (Microsoft Store paketi, sürücü içermez; `-Out` ile ad verilebilir) |

Kurucu ve MSIX, yayın klasörünü (`dist\winui-publish\`) kullanır; yoksa önce `WinUI\publish.ps1` çalıştırılır. `<SDK x64>`: `%USERPROFILE%\.nuget\packages\microsoft.windows.sdk.buildtools\<sürüm>\bin\<sürüm>\x64`.
</details>

<details>
<summary><b>Proje yapısı</b></summary>

```
WinUI/          Uygulama arayüzü (WinUI 3, .NET 8): pencere, sayfalar, tepsi menüsü, bildirimler
  AppController.cs İşler: DNS, erişim, otomatik başlatma
  Pages/          Giriş, DNS, Erişim, Sistem, Güncellemeler (Windows Ayarlar kartları)
  TrayMenuHost.cs Windows 11 tarzı tepsi menüsü (akrilik)
src/            Paylaşılan mantık (DNS, erişim, ayarlar, tanılama)
  Dns.cs          DNS ve DoH ayarları, hız testi
  Bypass.cs       Sürücüsüz erişim: NRPT kuralı, yerel DNS, ClientHello bölen yerel dinleyici, DoH
  DiscordFix.cs   Discord masaüstü uyumluluk ayarı
  Settings.cs     Ayar dosyası (ayarlar.txt), veri klasörü
  SiteList.cs     Erişimin uygulanacağı site listesi (siteler.txt)
  LegacyCleanup.cs 2.x'ten kalan eski erişim motorunun temizliği (yalnızca klasik kurulum)
  ProcessRunner.cs Zaman sınırlı dış komutlar (netsh, schtasks, sc)
  Diag.cs         Tanılama kaydı
  icon/           Logo kaynakları ve app.ico üretimi
installer/      Klasik kurulum (setup.exe)
msix/           Microsoft Store paketi (AppxManifest, paketleme betiği)
store/          Store görselleri
docs/img/       README görselleri
```
</details>

<details>
<summary><b>Veri klasörleri</b></summary>

| Dosya | Açıklama |
|---|---|
| `profiles.txt` | DNS profilleri |
| `ayarlar.txt` | Uygulama ayarları |
| `siteler.txt` | Erişimin uygulanacağı alan adları |

Klasik kurulumda bu dosyalar exe'nin yanında, Microsoft Store sürümünde uygulamanın kendi veri klasöründe (`%LOCALAPPDATA%\Packages\Aegyip.DNSPilot_…\LocalCache\Local\DNS Pilot`) durur.
</details>

## 🌐 English summary

DNS Pilot is a free, open-source Windows tray utility (WinUI 3, .NET 8).

- **Encrypted DNS:** switches the active network adapters to Cloudflare, Google, Quad9 or AdGuard with DNS over HTTPS, or back to the ISP's automatic DNS.
- **Driverless access:** for user-listed domains only (e.g. discord.com), a temporary Name Resolution Policy Table rule sends lookups to the app's local resolver on `127.88.0.1`. Connections to those domains go to a local listener that connects directly to the original server and splits only the first TLS record. Nothing is decrypted, no VPN or remote server is used, and no driver or service is installed.

**Why administrator rights are needed:** changing adapter DNS servers and adding an NRPT rule are machine-wide settings that Windows allows only for administrators; there is no per-user API. The app asks once through the standard UAC prompt when it starts.

**System changes and how they are undone:**

- Adapter DNS / DoH settings change only when the user picks a profile. They stay as the user set them until the user picks *Automatic (modem / ISP)*.
- The NRPT rule is a volatile registry key: it is removed when access is turned off or the app exits, and Windows drops it on reboot.
- With *Discord compatibility* on, Discord's `settings.json` gets a local update endpoint and an update-check deadline. Both are removed when access is turned off; the endpoint is also removed on exit.
- *Start with Windows* is off by default. When the user turns it on, the app creates a visible Task Scheduler entry (`DNSPilot`) that starts the app elevated at logon. Turning the option off deletes the task. In the Store build the task expires and deletes itself after 14 days unless the app extends it, so it does not outlive an uninstall.

**Uninstall:** Settings → Apps → Installed apps → DNS Pilot → Uninstall. Windows runs no app code during a Store uninstall, so set DNS back to *Automatic* first if you changed it.

**Privacy:** no account, ads, telemetry or analytics. The app sends no personal data anywhere. Its only network traffic is DNS queries to the DNS server you choose, the connection test to that server, and your own connections to the listed domains.

**Support:** [open an issue](https://github.com/Aegyip/dns-pilot/issues).

<p align="center">
  <img src="docs/img/gizlilik.png" alt="Gizlilik: Kişisel veri toplanmaz; test sonuçları cihazınızdan çıkmaz." width="100%">
</p>

<p align="center">
  <img src="docs/img/sorumluluk.png" alt="Sorumluluk: Yasalara ve ISS koşullarına uygun kullanım sizin sorumluluğunuzdadır. © 2026 Aegyip · DNS Pilot" width="100%">
</p>
