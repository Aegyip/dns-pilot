# Sürüm numarasını tüm dosyalara yazar: uygulama (csproj), MSIX bildirimi, kurucu ve kurucu betiği.
# Kullanım: scripts\set-version.ps1 -Version 3.0.2
# CI (.github\workflows\release.yml) bunu etiketten (v3.0.2) çağırır; elle de çalıştırılabilir.
param([Parameter(Mandatory = $true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

function Update-VersionInFile([string]$rel, [object[]]$rules) {
    $path = Join-Path $root $rel
    $bytes = [IO.File]::ReadAllBytes($path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text = [IO.File]::ReadAllText($path)
    foreach ($r in $rules) {
        if (-not [regex]::IsMatch($text, $r[0])) { throw "$rel içinde sürüm alanı bulunamadı: $($r[0])" }
        $text = [regex]::Replace($text, $r[0], $r[1])
    }
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding $bom))
    Write-Host "  $rel"
}

Write-Host "Sürüm $Version yazılıyor:"
Update-VersionInFile 'WinUI\DnsPilot.WinUI.csproj' @(, @('<Version>[^<]+</Version>', "<Version>$Version</Version>"))
Update-VersionInFile 'msix\AppxManifest.xml' @(, @('(<Identity [^>]*?Version=")[\d.]+(")', ('${1}' + "$Version.0" + '${2}')))
Update-VersionInFile 'installer\build-setup.ps1' @(, @("\`$version = '[^']+'", "`$version = '$Version'"))
Update-VersionInFile 'installer\Setup.cs' @(
    @('AssemblyVersion\("[^"]+"\)', "AssemblyVersion(""$Version.0"")"),
    @('AssemblyFileVersion\("[^"]+"\)', "AssemblyFileVersion(""$Version.0"")"),
    @('const string Version = "[^"]+";', "const string Version = ""$Version"";"))
