# MSIX paketini Microsoft Store'a gönderir (Partner Center gönderim API'si).
# CI (.github\workflows\release.yml) her sürümde çağırır. PowerShell 7 (pwsh) gerekir.
#
# Gerekli ortam değişkenleri (GitHub → Settings → Secrets and variables → Actions):
#   STORE_TENANT_ID      Partner Center'a bağlı Microsoft Entra kiracısının kimliği
#   STORE_CLIENT_ID      Partner Center'a "Manager" rolüyle eklenmiş Entra uygulamasının istemci kimliği
#   STORE_CLIENT_SECRET  Bu uygulama için Partner Center'da oluşturulan anahtar
#
# Akış: canlı gönderimden yeni bir gönderim açılır (mağaza açıklaması, fiyat, kısıtlı yetki gerekçesi aynen kopyalanır),
# eski paketler kaldırılıp yenisi eklenir, gönderim sertifikasyona yollanır. Bitmemiş bir taslak varsa yenisi açılmaz,
# o taslak kullanılır (önceki çalıştırma yarıda kaldıysa "Re-run" kaldığı yerden devam eder).
#
# Store aynı anda tek gönderim kabul eder. Başka bir sürüm sertifikasyondaysa iş hata vermez, "ertelendi" der
# (store_deferred=true); .github\workflows\store-sync.yml birkaç saatte bir bakar ve sıra gelince gönderir.
# Bu sürüm zaten Store'daysa (yayında ya da sertifikasyonda) hiçbir şey yapılmaz. Sertifikasyonda reddedilmiş
# bir gönderim silinip yerine yenisi açılır.
#
#   -Status : yalnızca giriş yapar ve Store'daki sürümleri yazar (GitHub'da çıktı olarak da: live, pending,
#             pending_status, busy); hiçbir şey değiştirmez. -DryRun aynı anlamdadır.
param(
    [string]$PackagePath,
    [string]$AppId = '9PL0M0W0MP7L',
    [string]$ReleaseNotes,         # isteğe bağlı: mağaza sayfasındaki "Bu sürümdeki yenilikler"
    [Alias('DryRun')][switch]$Status,
    [int]$CommitTimeoutMinutes = 30
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw "PowerShell 7 (pwsh) gerekir: Windows PowerShell 5.1 yanıtlardaki Türkçe karakterleri bozabilir." }
if (-not $Status -and -not $PackagePath) { throw "-PackagePath gerekli" }
if ($PackagePath -and -not (Test-Path $PackagePath)) { throw "Paket yok: $PackagePath" }

function Set-Output([string]$name, [string]$value) {
    if ($env:GITHUB_OUTPUT) { "$name=$value" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
}

# Gönderilecek paketin sürümü, paketin içindeki AppxManifest.xml'den okunur.
$pkgVersion = $null
if ($PackagePath) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipFile = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $PackagePath).Path)
    try {
        $entry = $zipFile.GetEntry('AppxManifest.xml')
        if (-not $entry) { throw "Pakette AppxManifest.xml yok: $PackagePath" }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $manifest = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    finally { $zipFile.Dispose() }
    $pkgVersion = [version]$manifest.Package.Identity.Version
    Write-Host "Paket: $($manifest.Package.Identity.Name) $pkgVersion"
}

$missing = 'STORE_TENANT_ID', 'STORE_CLIENT_ID', 'STORE_CLIENT_SECRET' | Where-Object { -not [Environment]::GetEnvironmentVariable($_) }
if ($missing) {
    throw ("Store kimlik bilgileri eksik: $($missing -join ', '). GitHub → Settings → Secrets and variables → Actions " +
           "altına ekleyin (docs\otomatik-yayin.md). Sonra başarısız işi 'Re-run failed jobs' ile yeniden çalıştırın.")
}

$api = "https://manage.devcenter.microsoft.com/v1.0/my/applications/$AppId"
$token = (Invoke-RestMethod -Method Post "https://login.microsoftonline.com/$($env:STORE_TENANT_ID)/oauth2/token" -Body @{
        grant_type    = 'client_credentials'
        client_id     = $env:STORE_CLIENT_ID
        client_secret = $env:STORE_CLIENT_SECRET
        resource      = 'https://manage.devcenter.microsoft.com'
    }).access_token
$headers = @{ Authorization = "Bearer $token" }

# JSON metin olarak alınır ve tarihler metin olarak bırakılır: gönderim olduğu gibi geri yazılacak.
$dateKind = (Get-Command ConvertFrom-Json).Parameters.ContainsKey('DateKind')
function Invoke-StoreApi([string]$method, [string]$url, $body) {
    # Gövdesiz POST (gönderim aç, commit): API JSON içerik türü ister ("Only JSON content is accepted") ama gövde boş
    # olmalıdır; "{}" gönderilirse onu boş bir gönderim sanıyor ("The size of Listings must be 1 or more").
    # Invoke-WebRequest boş gövdeye içerik türü koymadığı için bu istekler HttpClient ile gönderilir.
    if ($method -ne 'Get' -and $null -eq $body) {
        $client = [Net.Http.HttpClient]::new()
        try {
            $client.Timeout = [TimeSpan]::FromMinutes(5)
            $client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $token)
            $req = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method.ToUpper()), [Uri]$url)
            $req.Content = [Net.Http.StringContent]::new('', [Text.Encoding]::UTF8, 'application/json')
            $resp = $client.SendAsync($req).GetAwaiter().GetResult()
            $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if (-not $resp.IsSuccessStatusCode) { throw "Store API $method $url başarısız: $([int]$resp.StatusCode) $($resp.ReasonPhrase) $text" }
        }
        finally { $client.Dispose() }
    }
    else {
        $p = @{ Method = $method; Uri = $url; Headers = $headers; UseBasicParsing = $true }
        if ($null -ne $body) {
            $p.ContentType = 'application/json; charset=utf-8'
            $p.Body = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 100))
        }
        try { $r = Invoke-WebRequest @p }
        catch {
            $detail = $_.ErrorDetails.Message
            throw "Store API $method $url başarısız: $($_.Exception.Message) $detail"
        }
        $text = [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
    }
    if (-not $text) { return $null }
    if ($dateKind) { return $text | ConvertFrom-Json -DateKind String }
    return $text | ConvertFrom-Json
}

# Bir gönderimdeki paketin sürümü (silinmek üzere işaretlenmiş eski paketler sayılmaz).
function Get-SubmissionVersion($s) {
    $v = @($s.applicationPackages) | Where-Object { $_ -and $_.fileStatus -ne 'PendingDelete' -and $_.version } |
         ForEach-Object { [version]$_.version } | Sort-Object | Select-Object -Last 1
    if ($v) { return $v }
    return $null
}

$app = Invoke-StoreApi Get $api $null
Write-Host "Uygulama: $($app.primaryName) ($AppId)"
$liveVersion = $null
if ($app.lastPublishedApplicationSubmission) {
    $live = Invoke-StoreApi Get "$api/submissions/$($app.lastPublishedApplicationSubmission.id)" $null
    $liveVersion = Get-SubmissionVersion $live
    Write-Host "Yayındaki gönderim: $($live.id) · sürüm $liveVersion"
}

$draftStates = 'PendingCommit', 'CommitFailed'
$failedStates = 'PreProcessingFailed', 'CertificationFailed', 'ReleaseFailed', 'PublishFailed', 'Canceled'
$pending = $null; $pendingVersion = $null; $busy = $false
if ($app.pendingApplicationSubmission) {
    $pending = Invoke-StoreApi Get "$api/submissions/$($app.pendingApplicationSubmission.id)" $null
    $pendingVersion = Get-SubmissionVersion $pending
    Write-Host "Bekleyen gönderim: $($pending.id) · sürüm $pendingVersion · durum $($pending.status)"
    $busy = $pending.status -notin $draftStates -and $pending.status -notin $failedStates
}
Set-Output live "$liveVersion"
Set-Output pending "$pendingVersion"
Set-Output pending_status "$($pending.status)"
Set-Output busy ($busy.ToString().ToLower())
if ($Status) { Write-Host "Yalnızca durum: hiçbir şey değiştirilmedi."; return }

Set-Output store_deferred 'false'
if ($liveVersion -and $liveVersion -ge $pkgVersion) {
    Write-Host "Store'da zaten $liveVersion yayında; $pkgVersion gönderilmedi."
    return
}
if ($busy) {
    if ($pendingVersion -eq $pkgVersion) { Write-Host "$pkgVersion zaten Store sertifikasyonunda ($($pending.status)); yapılacak bir şey yok."; return }
    Set-Output store_deferred 'true'
    Write-Host ("::warning::Store'da $pendingVersion sertifikasyonda ($($pending.status)); Store aynı anda tek gönderim kabul eder. " +
                "$pkgVersion o bitince 'Store eşitle' iş akışıyla otomatik gönderilecek.")
    return
}

$sub = $null
if ($pending -and $pending.status -in $failedStates) {
    Write-Host "::warning::Önceki gönderim $($pending.id) ($pendingVersion) Store'da tamamlanamadı ($($pending.status)); silinip yerine yenisi açılıyor."
    Invoke-StoreApi Delete "$api/submissions/$($pending.id)" $null | Out-Null
}
elseif ($pending) { $sub = $pending }

if (-not $sub) {
    $sub = Invoke-StoreApi Post "$api/submissions" $null
    Write-Host "Yeni gönderim açıldı: $($sub.id)"
}
else { Write-Host "Bitmemiş taslak kullanılıyor: $($sub.id)" }

# Paketler: eskileri kaldır, yenisini ekle.
$fileName = Split-Path $PackagePath -Leaf
$packages = @()
foreach ($p in @($sub.applicationPackages)) {
    if ($null -eq $p) { continue }
    if ($p.fileStatus -eq 'PendingUpload') { continue }  # yarıda kalmış önceki deneme
    $p.fileStatus = 'PendingDelete'
    $packages += $p
}
$packages += [pscustomobject]@{
    fileName              = $fileName
    fileStatus            = 'PendingUpload'
    minimumDirectXVersion = 'None'
    minimumSystemRam      = 'None'
}
$sub.applicationPackages = $packages

if ($ReleaseNotes) {
    foreach ($lang in $sub.listings.PSObject.Properties) {
        if ($lang.Value.baseListing) { $lang.Value.baseListing | Add-Member -NotePropertyName releaseNotes -NotePropertyValue $ReleaseNotes -Force }
    }
}

Invoke-StoreApi Put "$api/submissions/$($sub.id)" $sub | Out-Null
Write-Host "Gönderim güncellendi (paket: $fileName)"

# Paket zip içinde, gönderimin dosya yükleme adresine (Azure blob) yüklenir.
$zip = Join-Path ([IO.Path]::GetTempPath()) ("store-" + [guid]::NewGuid().ToString('N') + ".zip")
Compress-Archive -Path $PackagePath -DestinationPath $zip
try {
    Invoke-WebRequest -Method Put -Uri $sub.fileUploadUrl -InFile $zip -UseBasicParsing -ContentType 'application/octet-stream' `
        -Headers @{ 'x-ms-blob-type' = 'BlockBlob'; 'x-ms-version' = '2020-04-08' } | Out-Null
}
finally { Remove-Item $zip -Force -ErrorAction SilentlyContinue }
Write-Host ("Paket yüklendi ({0:N1} MB)" -f ((Get-Item $PackagePath).Length / 1MB))

Invoke-StoreApi Post "$api/submissions/$($sub.id)/commit" $null | Out-Null
Write-Host "Gönderim sertifikasyona yollandı; Store paketi denetliyor…"

$deadline = (Get-Date).AddMinutes($CommitTimeoutMinutes)
do {
    Start-Sleep -Seconds 30
    $st = Invoke-StoreApi Get "$api/submissions/$($sub.id)/status" $null
    Write-Host "  durum: $($st.status)"
} while ($st.status -eq 'CommitStarted' -and (Get-Date) -lt $deadline)

if ($st.status -eq 'CommitFailed') {
    $errs = @($st.statusDetails.errors) + @($st.statusDetails.certificationReports) | Where-Object { $_ } | ConvertTo-Json -Depth 10
    throw "Store gönderimi reddetti (CommitFailed):`n$errs"
}
if ($st.status -eq 'CommitStarted') { throw "Store $CommitTimeoutMinutes dakikada yanıt vermedi; Partner Center'dan durumu kontrol edin." }
foreach ($w in @($st.statusDetails.warnings)) { if ($w) { Write-Warning ("{0}: {1}" -f $w.code, $w.details) } }
Write-Host "Tamam: gönderim $($sub.id) · $($st.status). Sertifikasyon genellikle 1-3 gün sürer; onaylanınca güncelleme kullanıcılara otomatik gelir."
"https://partner.microsoft.com/dashboard/products/$AppId/submissions/$($sub.id)"
