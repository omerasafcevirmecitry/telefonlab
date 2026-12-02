#requires -Version 5.1
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$sunshineRoot = Join-Path $env:ProgramFiles 'Sunshine'
$configDir = Join-Path $sunshineRoot 'config'
$appsPath = Join-Path $configDir 'apps.json'
$statePath = Join-Path $configDir 'cloud-oyun-managed.json'

if (-not (Test-Path (Join-Path $sunshineRoot 'sunshine.exe'))) {
    throw 'Sunshine bulunamadı. Önce Kur.ps1 betiğini çalıştır.'
}
New-Item -ItemType Directory -Path $configDir -Force | Out-Null

$managedNames = @()
if (Test-Path $statePath) {
    $managedNames = @(Get-Content $statePath -Raw | ConvertFrom-Json)
}

$existing = $null
$existingApps = @()
$envBlock = [pscustomobject]@{}
if (Test-Path $appsPath) {
    $existing = Get-Content $appsPath -Raw | ConvertFrom-Json
    if ($null -ne $existing.apps) { $existingApps = @($existing.apps) }
    if ($null -ne $existing.env) { $envBlock = $existing.env }
    Copy-Item $appsPath "$appsPath.cloud-oyun-backup" -Force
}

# Kullanıcının eklediği uygulamalar korunur; önceki otomatik kayıtlar yenilenir.
# Masaüstü ve Steam Big Picture, oyun listesi dışında doğrudan kabuk erişimini azaltmak için eklenmez.
$apps = @($existingApps | Where-Object {
    $managedNames -notcontains $_.name -and $_.name -notin @('Desktop', 'Steam Big Picture')
})
$newNames = New-Object 'System.Collections.Generic.List[string]'

function Add-LibraryGame {
    param(
        [string]$Name,
        [string]$Command,
        [string]$ImagePath
    )
    $entry = [ordered]@{
        name = $Name
        cmd = $Command
        'auto-detach' = 'true'
        elevated = 'false'
    }
    if ($ImagePath -and (Test-Path $ImagePath)) {
        $entry['image-path'] = $ImagePath
    }
    $script:apps += [pscustomobject]$entry
    $script:newNames.Add($Name)
}

$steamPath = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
$steamCount = 0
if ($steamPath -and (Test-Path $steamPath)) {
    $libraryPaths = New-Object 'System.Collections.Generic.List[string]'
    $libraryPaths.Add($steamPath)
    $libraryFile = Join-Path $steamPath 'steamapps\libraryfolders.vdf'
    if (Test-Path $libraryFile) {
        $vdf = Get-Content $libraryFile -Raw
        foreach ($match in [regex]::Matches($vdf, '"path"\s+"([^"]+)"')) {
            $path = $match.Groups[1].Value -replace '\\\\', '\'
            if ((Test-Path $path) -and -not $libraryPaths.Contains($path)) {
                $libraryPaths.Add($path)
            }
        }
    }

    $seenAppIds = @{}
    foreach ($library in $libraryPaths) {
        $manifestDir = Join-Path $library 'steamapps'
        if (-not (Test-Path $manifestDir)) { continue }
        foreach ($manifest in Get-ChildItem $manifestDir -Filter 'appmanifest_*.acf' -File) {
            $content = Get-Content $manifest.FullName -Raw
            $appIdMatch = [regex]::Match($content, '"appid"\s+"(\d+)"')
            $nameMatch = [regex]::Match($content, '"name"\s+"([^"]+)"')
            if (-not $appIdMatch.Success -or -not $nameMatch.Success) { continue }
            $appId = $appIdMatch.Groups[1].Value
            $name = $nameMatch.Groups[1].Value
            if ($seenAppIds.ContainsKey($appId) -or $appId -eq '228980' -or
                $name -match '^(Proton|Steam Linux Runtime)') { continue }
            $seenAppIds[$appId] = $true
            $image = Join-Path $steamPath "appcache\librarycache\$appId\library_600x900.jpg"
            Add-LibraryGame -Name "Steam: $name" -Command "steam://rungameid/$appId" -ImagePath $image
            $steamCount++
        }
    }
}

$epicCount = 0
$epicManifestDir = Join-Path $env:ProgramData 'Epic\EpicGamesLauncher\Data\Manifests'
if (Test-Path $epicManifestDir) {
    foreach ($manifest in Get-ChildItem $epicManifestDir -Filter '*.item' -File) {
        try {
            $game = Get-Content $manifest.FullName -Raw | ConvertFrom-Json
            if (-not $game.AppName -or -not $game.DisplayName -or $game.bIsIncompleteInstall) { continue }
            $uri = "com.epicgames.launcher://apps/$($game.AppName)?action=launch&silent=true"
            $command = "cmd.exe /c start `"`" `"$uri`""
            Add-LibraryGame -Name "Epic: $($game.DisplayName)" -Command $command
            $epicCount++
        } catch {
            Write-Warning "Epic manifesti okunamadı: $($manifest.Name)"
        }
    }
}

$output = [ordered]@{ env = $envBlock; apps = $apps }
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($appsPath, ($output | ConvertTo-Json -Depth 12), $utf8)
[System.IO.File]::WriteAllText($statePath, ($newNames | ConvertTo-Json), $utf8)

$confPath = Join-Path $configDir 'sunshine.conf'
$conf = @()
if (Test-Path $confPath) { $conf = @(Get-Content $confPath) }
foreach ($setting in @(@('locale', 'tr'), @('sunshine_name', $env:COMPUTERNAME))) {
    $key = $setting[0]
    $line = "$key = $($setting[1])"
    if ($conf -match "^\s*$key\s*=") {
        $conf = $conf -replace "^\s*$key\s*=.*$", $line
    } else {
        $conf += $line
    }
}
[System.IO.File]::WriteAllLines($confPath, $conf, $utf8)

Get-Service -Name 'Sunshine' -ErrorAction SilentlyContinue | Restart-Service -Force
Write-Host "`nKütüphane hazır: $steamCount Steam, $epicCount Epic oyunu." -ForegroundColor Green
Write-Host 'Moonlight istemcisini yenileyince oyunlar görünür.'
