# Otomatik yayın (GitHub Actions → GitHub + Microsoft Store)

Yeni sürüm çıkarmak için:

1. Sürüm notunu yazın: `docs/surum-notlari/<sürüm>.md` (ör. `docs/surum-notlari/3.0.3.md`).
2. Sürüm numarasını dosyalara yazın, commit'leyip main'e gönderin:
   ```powershell
   scripts\set-version.ps1 -Version 3.0.3
   git commit -am "3.0.3" ; git push
   ```

Bu kadar. main'e gelen commit'te sürüm numarası değiştiyse (`v3.0.3` etiketi henüz yoksa) yayın kendiliğinden başlar, etiket de iş akışı tarafından açılır. Etiket göndermek (`git push origin v3.0.3`) ya da GitHub → **Actions → Sürüm yayımla → Run workflow** ile elle başlatmak da hâlâ çalışır.

İş akışı (`.github/workflows/release.yml`) şunları yapar:

| İş | Ne yapar |
|---|---|
| Derle ve paketle | Sürümü etiketten dosyalara yazar, uygulamayı yayımlar, imzasız MSIX'i (Store imzalar) ve klasik kurucuyu üretir, paket kimliğini (`Aegyip.DNSPilot`, sürüm) denetler. |
| GitHub sürümü | `v<sürüm>` sürümünü açar, kurucuyu ve SHA-256'sını ekler. Not metni `docs/surum-notlari/<sürüm>.md`'den gelir. |
| Microsoft Store'a gönder | `scripts/store-submit.ps1`: canlı gönderimden yeni gönderim açar (açıklama, ekran görüntüleri, fiyat, runFullTrust gerekçesi aynen kalır), eski paketi kaldırıp yenisini yükler ve sertifikasyona yollar. |

Store sertifikasyonu genellikle 1-3 gün sürer. Onaylanınca Store kullanıcılarına güncelleme otomatik gelir.

Store aynı anda tek gönderim kabul eder. Yeni sürüm çıktığında önceki sürüm hâlâ sertifikasyondaysa Store işi hata vermez, gönderimi erteler (iş özetinde uyarı görünür). `.github/workflows/store-sync.yml` ("Store eşitle") 6 saatte bir GitHub'daki son sürümü Store'dakiyle karşılaştırır ve sıra gelince o sürümü gönderir. Aradaki sürümler atlanır; Store'a her zaman en yeni sürüm gider. Store son sürümü reddederse "Store eşitle" hata verir ve GitHub e-postayla bildirir.

Not: GitHub, 60 gün hiç commit almayan depolarda zamanlanmış iş akışlarını durdurur. Yeni sürüm zaten bir commit olduğu için pratikte sorun olmaz; durdurulursa Actions sekmesinden yeniden etkinleştirilir.

Her push ve pull request'te ayrıca `.github/workflows/ci.yml` çalışır: uygulamanın derlendiğini ve MSIX'in Store kurallarına uyduğunu (sürücü yok, `allowElevation` yok, exe `asInvoker`) denetler.

Depo herkese açık olduğu için GitHub'ın Windows makineleri ücretsizdir; kendi sunucunuz gerekmez.

## Store kimlik bilgileri (bir kez)

Store gönderim API'si, Partner Center hesabına bağlı bir Microsoft Entra uygulamasıyla çalışır.

1. **Partner Center → Account settings → Tenants**: hesap bir Entra kiracısına bağlı değilse **Create** ile ücretsiz yeni bir kiracı oluşturun (ya da var olanı **Associate** ile bağlayın). Kişisel Microsoft hesabıyla açılmış hesaplarda bu adım gerekir.
2. **Account settings → User management → Microsoft Entra applications → Create Microsoft Entra application** (ya da var olanı ekleyin). Rol: **Manager**.
3. Uygulamanın sayfasında **Add new key** ile bir anahtar oluşturun. Anahtar yalnızca bir kez gösterilir.
4. GitHub → depo → **Settings → Secrets and variables → Actions → New repository secret** ile üç gizli değer ekleyin:

   | Ad | Değer |
   |---|---|
   | `STORE_TENANT_ID` | Uygulama sayfasındaki **Tenant ID** |
   | `STORE_CLIENT_ID` | Uygulama sayfasındaki **Client ID** |
   | `STORE_CLIENT_SECRET` | 3. adımdaki anahtar |

Anahtarın bir bitiş tarihi vardır (Partner Center'da gösterilir). Süresi dolmadan yenisini oluşturup `STORE_CLIENT_SECRET`'ı güncelleyin.

## Sorun giderme

- **"Store kimlik bilgileri eksik"**: yukarıdaki gizli değerler eklenmemiş. Ekledikten sonra başarısız çalıştırmada **Re-run failed jobs**.
- **"… sertifikasyonda; … o bitince otomatik gönderilecek" uyarısı**: hata değil. "Store eşitle" sıra gelince gönderir; beklemek istemezseniz Actions → **Store eşitle → Run workflow**.
- **CommitFailed**: Store paketi reddetti; hata ayrıntısı iş günlüğündedir. Partner Center'daki taslak gönderim de aynı hatayı gösterir. Düzeltip yeni sürüm etiketleyin ya da işi yeniden çalıştırın (bitmemiş taslak yeniden kullanılır, yeni taslak açılmaz).
- Yalnızca bağlantıyı denemek için: `pwsh scripts/store-submit.ps1 -Status` (ortam değişkenleri tanımlıyken). Store'daki sürümleri yazar, hiçbir şeyi değiştirmez.
