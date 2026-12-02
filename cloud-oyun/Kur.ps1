#requires -Version 5.1
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Yönetici yetkisi gerekli. Kurulumu-Baslat.bat dosyasını kullan.'
}
if (-not (Get-Command winget.exe -ErrorAction SilentlyContinue)) {
    throw 'winget bulunamadı. Microsoft Store üzerinden Uygulama Yükleyici paketini güncelle.'
}

function Install-WingetPackage {
    param([string]$Id, [string]$Name)
    $listed = (winget list --id $Id --exact --accept-source-agreements | Out-String)
    if ($listed -notmatch [regex]::Escape($Id)) {
        Write-Host "$Name kuruluyor..." -ForegroundColor Cyan
        winget install --id $Id --exact --silent --accept-package-agreements --accept-source-agreements
        if ($LASTEXITCODE -ne 0) { throw "$Name kurulamadı (winget kodu: $LASTEXITCODE)." }
    } else {
        Write-Host "$Name zaten kurulu." -ForegroundColor DarkGray
    }
}

Install-WingetPackage -Id 'Tailscale.Tailscale' -Name 'Tailscale'
Install-WingetPackage -Id 'LizardByte.Sunshine' -Name 'Sunshine'

$updater = Join-Path $PSScriptRoot 'Kutuphaneyi-Guncelle.ps1'
& $updater
if (-not $?) { throw 'Oyun kütüphanesi hazırlanamadı.' }

$tailscale = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
if (-not (Test-Path $tailscale)) { $tailscale = (Get-Command tailscale.exe).Source }
Write-Host "`nTailscale girişi başlatılıyor. Giriş bağlantısı görünürse tarayıcıda aç." -ForegroundColor Cyan
& $tailscale up
$hostIp = (& $tailscale ip -4 | Select-Object -First 1).Trim()

Write-Host "`nKURULUM TAMAMLANDI" -ForegroundColor Green
Write-Host "PC Tailscale adresi: $hostIp"
Write-Host '1. Bu PC tarayıcısında https://localhost:47990 adresini aç ve Sunshine yönetici hesabını oluştur.'
Write-Host '2. Android telefona Tailscale ve Moonlight uygulamalarını kur.'
Write-Host '3. Telefonda Tailscale’e aynı tailnet veya paylaşım davetiyle bağlan.'
Write-Host "4. Moonlight’ta + düğmesine dokun ve $hostIp adresini ekle."
Write-Host '5. Moonlight’ın verdiği PIN’i Sunshine web sayfasındaki PIN bölümüne gir.'
Write-Host "`nÖNEMLİ: Yalnızca güvendiğin kişileri eşleştir. Bağlı kullanıcı yayın sırasında PC’yi kontrol edebilir." -ForegroundColor Yellow
