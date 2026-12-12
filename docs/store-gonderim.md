# Microsoft Store yeniden gönderim (3.0.0)

Sertifikasyon raporu (16.11.2026) üç madde içeriyordu. 3.0.0 hepsini ele alır. 3.0.0'da Zapret tümüyle kaldırıldı: uygulamada Zapret kodu, motoru ya da sürücüsü yoktur; erişim yalnızca uygulamanın kendi sürücüsüz motoruyla (`srcBypass.cs`) yapılır.

| Madde | Sorun | 3.0.0'daki çözüm |
|---|---|---|
| 10.2.4.2 Security – Software Dependencies | Pakette Microsoft'un sağlamadığı sürücü vardı (zapret motoruyla gelen `WinDivert64.sys`). | Zapret uygulamadan tümüyle kaldırıldı; erişim sürücü kullanmaz (`src\Bypass.cs`). `msix\build-msix.ps1` pakette `.sys`, WinDivert ya da winws dosyası bulursa paketlemeyi durdurur. Paket içeriği doğrulandı: `WinDivert`, `winws`, `.sys` dosyası yok. |
| 10.1.2.10 Functionality (3000x2000, %250) | Ekran görüntüsünde içerik yarım çizilmişti. | Pencere boyutu çalışma alanıyla sınırlandı (önceden yüksek ölçekte ekrandan taşıyordu). İlk sayfa açılış animasyonu olmadan açılır (görüntü animasyonun ortasında alınmış gibiydi). 1920x1080 %175'te (en yüksek ölçek) hem canlı ölçek değişiminde hem sıfırdan açılışta denetlendi. |
| 10.6.3 Capabilities | `allowElevation` talebi diğer sorunlar yüzünden incelenmemişti. | Aşağıdaki gerekçe metni Submission options → "Restricted capabilities" alanına yazılmalı. |

## Gönderim adımları

1. Partner Center → DNS Pilot → mevcut taslak (Submission 1) → **Packages**: eski paketi kaldırın, `dist\DNSPilot-3.0.0.msix`'i yükleyin.
2. **Submission options** → restricted capability gerekçesi (aşağıda) ve "Notes for certification".
3. **Store listings**: açıklamada Zapret/WinDivert geçiyorsa "sürücüsüz erişim" olarak güncelleyin (öneri aşağıda).
4. **Resubmit for certification**.

## 10.6.3 yeniden gönderim (09.12.2026 reddi)

09.12.2026 raporu tek madde içeriyordu: `allowElevation` talebi **incelendi ve gerekçe yetersiz bulunduğu için reddedildi**. Microsoft yeni gönderimde şunları istiyor: neden bu şekilde çalıştığı ve denenen alternatifler; izni gerektiren özellik ve daha az yetkinin neden yetmediği; en az yetki önlemleri; kötüye kullanıma karşı güvenceler; **GitHub olmayan** destek adresi; yalnızca belirtilen amaç ve yollar için kullanılacağına dair taahhüt. Yeni bilgi içermeyen gönderim büyük ihtimalle yine reddedilir.

Partner Center sınırları: Submission options'taki gerekçe alanı **500 karakter**; Additional Testing Information alanı **6000 karakter**. Bu yüzden ayrıntılı gerekçe ikinci alana yazılır, birinci alan oraya yönlendirir.

### Adımlar

1. **Properties → Support info**: "Website" ve "Support contact info" şu an GitHub. GitHub olmayan bir destek adresi (e-posta ya da web sitesi) girin. Aynı adresi aşağıdaki metinde `<destek adresi>` yerine yazın.
2. **Submission options → "Why do you need the allowElevation capability"** (500 karakter): aşağıdaki kısa metin. Eski metindeki GitHub linki kaldırıldı.
3. **Additional Testing Information** (6000 karakter): aşağıdaki uzun metin. Mevcut "Notes for certification" metninin yerine geçer; o metin "HOW TO TEST" bölümü olarak içinde duruyor.
4. Paket değişmedi; **Resubmit for certification**.

### allowElevation gerekçesi (Submission options, 468 karakter)

```
Core feature: set adapter DNS/DoH (netsh, HKLM Dnscache\InterfaceSpecificParameters) and a volatile NRPT key (HKLM ...\Dnscache\Parameters\DnsPolicyConfig\DNSPilot). Windows has no per-user API for these. The app writes only there; no drivers, services or firewall changes. The rule is removed when turned off, on exit and on reboot. We assure it is used only for these purposes and paths. Alternatives, least privilege, safeguards: see Additional Testing Information.
```

### Additional Testing Information (yaklaşık 4547 karakter)

```
HOW TO TEST: Runs in the notification area; open it from the tray icon or Start menu and accept the UAC prompt. DNS page: pick a profile (e.g. Cloudflare) to change the adapter's DNS; "Otomatik" restores DHCP. Erişim (Access) page: the toggle enables driverless access to services blocked by deep packet inspection (e.g. Discord in Turkey). No VPN, remote server or driver: listed domains go to a local listener (127.88.0.1, loopback only) that connects directly to the original server and only splits the first TLS record. No sign-in.

ALLOWELEVATION - FULL JUSTIFICATION
1) Why the app needs it: Its whole purpose is to change how Windows resolves names. Windows stores DNS client settings per machine, not per user, so every way to change them needs administrator rights: netsh, WMI SetDNSServerSearchOrder, SetInterfaceDnsSettings, the Settings app (which also shows a UAC prompt) and NRPT (HKLM, or the admin-only DnsClient cmdlets).
2) Features that need it, and the only things written with it:
- Adapter DNS servers: netsh interface ipv4/ipv6 set|add dnsservers on active adapters. "Otomatik" sets them back to DHCP.
- Encrypted DNS: DohFlags under HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\{adapter GUID}\DohInterfaceSettings. Removed when DHCP is restored.
- Access: one VOLATILE key HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig\DNSPilot that sends only the user-listed domains to the app's loopback resolver. If Windows does not load it at once, a dummy rule for ".dnspilot-reload.invalid" is added and removed straight away to make it reload.
- Optional "Start with Windows" (off by default): one Task Scheduler task "DNSPilot" that starts the app at the current user's logon with highest privileges, so there is no UAC prompt on every logon. It is created only after the user turns the option on. It expires after 14 days unless the app renews it, and it is deleted when the option is turned off.
- Flushing the DNS cache.
Nothing else is changed with administrator rights.
3) Alternatives we tried or rejected and why they are not enough:
- Only opening Windows Settings: works for DNS servers per adapter, but must be redone for each adapter and network, cannot set NRPT, and loses the app's main features.
- A packaged Windows service running as LocalSystem: needs other restricted capabilities and runs all the time with more privilege. Rejected.
- A kernel or packet filter driver (used by versions before 3.0): removed in 3.0 under policy 10.2.4.2.
- A system proxy or VPN: would send all of the user's traffic through the app. NRPT limits the scope to the listed domains.
- The hosts file: also needs admin, stays after uninstall and cannot point to a resolver.
4) Least privilege:
- Elevation is requested only through the standard Windows UAC prompt when the app starts. If the user declines, the app does not start and nothing is changed.
- No drivers, services, firewall rules, proxy settings or certificates. No files are changed outside the package data folder, except two keys in Discord's own settings.json (user profile, no admin needed) that point its updater at the local relay while Access is on. They are removed when Access is turned off or the app exits.
- The NRPT key is volatile, so Windows deletes it on reboot even if the app crashes or is uninstalled. It is also removed when Access is turned off and when the app exits.
- The app only deletes rules it created (key name "DNSPilot" or comment "DNSPilot"). Other NRPT rules are never touched.
- DNS servers come only from the built-in profile list or from addresses the user types. Each one is parsed as an IP address before use.
5) Safeguards against misuse or harm:
- System tools are started by their full System32 path with fixed arguments. Only adapter indexes and parsed IP addresses are added. Each call has a timeout. No user text is ever run as a command.
- The local resolver and listener bind only to 127.88.0.1 and cannot be reached from the network.
- No remote commands, no telemetry, no code download or self-update (updates come only from the Store). No account.
- Every change is visible in the app and can be undone with one click ("Otomatik" restores DHCP, the Access toggle removes the rule).
- Diagnostic logs stay on the device (temp folder). Nothing is sent anywhere.
6) Support contact: <destek adresi>
Statement of assurance: Aegyip confirms that allowElevation is used only for the purposes above and that the app writes only to the paths and settings listed above.
```
## Mağaza açıklaması için öneri (Türkçe)

> **Erişim:** Discord gibi yalnızca DNS değişikliğiyle açılamayan hizmetlere sürücü kurmadan erişim. Trafik uzak bir sunucudan geçmez; bağlantınız doğrudan hedefe gider, ping değişmez.

## Yerel test notları

- Test paketi: `msix\build-msix.ps1 -TestName DNSPilot.Test -TestPublisher "CN=DNSPilotTest" -CertThumbprint <parmak izi> -TestRevision <n>` (aynı sürümü yeniden kurabilmek için `-TestRevision` son haneyi artırır).
- 26.11.2026'da Türk Telekom bağlantısında, sürücüsüz erişimle doğrulandı: discord.com, gateway (WebSocket), cdn, media, updates; Discord masaüstü açıldı ve oturum kurdu (`[GatewaySocket] [READY]`); 119 MB indirmede doğrudan bağlantıyla aynı hız.
- Sesli kanal: ses sunucusunun kontrol bağlantısı 2083 portundan açılır (dinleyici Cloudflare HTTPS portlarını da kabul eder); kanal `RTC_CONNECTED` oldu. Ses verisi UDP ile doğrudan gider.
- Discord güncellemeleri: güncelleme adresi yerel aktarıcıya (`127.88.0.1:33080`) çevrilir; 26.11.2026'da manifest alındı, `discord_media` ve `discord_clips` modülleri kuruldu.
- Kıyaslama (aynı hat, Zapret "Vodafone" ile, iç içe 2+2 tur; değerler sürücüsüz / Zapret): bağlantı başarısı %100 / %79, Discord API ilk bayt 77 / 95 ms, ses yolu UDP gecikmesi 52,2 / 52,3 ms, indirme (doğrudan bağlantıya oranla) 1,18 / 1,09, Discord açılışı (READY) 9,4 / 9,7 sn, özel bellek 33 / 35 MB, erişimin açılması 0,8 / 2,5 sn, soğuk DNS 2–4 / 35–51 ms.
- Ayrıntılı bağlantı kaydı için uygulamanın `ayarlar.txt` dosyasına `erisim.kayit=1` ekleyin; kayıt `%TEMP%\DnsPilot-kayit.txt`.
- 3.0.0 test paketi (26.11.2026): 2.2 test kurulumunun üzerine kuruldu; site listesi `zapret\hostlist.txt`'ten `siteler.txt`'ye taşındı, erişim 1,8 sn'de başladı, discord.com `127.88.0.1`'e çözüldü, `discord.com/api/v9/gateway` 200 döndü (120 ms).

## 3.0.1: allowElevation kaldırıldı (13.12.2026'da yeniden gönderildi)

09.12.2026 raporunun önerisi uygulandı: `allowElevation` paketten çıkarıldı. Pakette kısıtlı yetki olarak yalnızca `runFullTrust` var.

- `WinUI\app.manifest` → `asInvoker`. Uygulama yönetici izni olmadan açılır. DNS değiştirme ya da erişimi açma/kapatma istenince standart UAC sorulur; onaylanırsa uygulama kendini `--yeniden --islem=<iş>` ile yönetici olarak yeniden açar ve işi yapar (`AppController.NeedsElevation`). 12.12.2026'da `allowElevation` olmayan bir test paketinde doğrulandı: yeniden açılan kopya yönetici olur, paket kimliğini ve ayar klasörünü korur.
- "Windows ile başlat" Store sürümünde yönetici yetkili zamanlanmış görev yerine paketin `windows.startupTask` uzantısını kullanır. Eski "DNSPilot" görevi yönetici izniyle açılışta silinir.
- Store sürümü erişimi kendiliğinden başlatmaz (UAC gerekirdi). Erişim açık bırakıldıysa oturum açılışında hatırlatır. "Uygulama açıldığında başlat" ayarı yalnızca klasik kurulumda görünür.
- `msix\build-msix.ps1`, manifest `allowElevation` içerirse ya da exe yönetici izni isterse paketlemeyi durdurur.
- WACK (12.12.2026): genel sonuç PASS. 3 uyarı daha önce de vardı ve onay sürecini engellemiyor: resources.pri harita adı, Windows App SDK meta verisi, Process.Start referansları.
- Partner Center: Additional Testing Information ve runFullTrust gerekçesi yeni duruma göre yazıldı. Mağaza açıklamasında "açılışta yönetici izni ister" ve "erişimi otomatik başlatma" ifadeleri düzeltildi.
