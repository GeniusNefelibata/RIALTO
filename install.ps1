$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$repo = 'GeniusNefelibata/RIALTO'
$apiUrl = "https://api.github.com/repos/$repo/releases/latest"

# Resolve target install directory
$installDir = $env:RIALTO_DIR
if ([string]::IsNullOrWhiteSpace($installDir)) {
    $dDrive = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='D:'" -ErrorAction SilentlyContinue
    if ($dDrive -and $dDrive.DriveType -eq 3) {
        $installDir = 'D:\RIALTO'
    } else {
        $installDir = Join-Path $env:LOCALAPPDATA 'RIALTO'
    }
}

Write-Host ''
Write-Host '=== RIALTO Installer (Windows x64) ===' -ForegroundColor Cyan
Write-Host "Install directory: $installDir"

# Check if RIALTO.exe is currently running inside the target install directory
$targetExeCheck = Join-Path $installDir 'RIALTO.exe'
$running = Get-Process -Name 'RIALTO' -ErrorAction SilentlyContinue | Where-Object {
    try {
        $p = $_.Path
        [string]::IsNullOrEmpty($p) -or ($p -ieq $targetExeCheck)
    } catch { $true }
}
if ($running) {
    throw "RIALTO.exe is currently running from $installDir. Please close RIALTO first and run the installer again."
}

Write-Host 'Checking latest release on GitHub...'
$rel = Invoke-RestMethod -Uri $apiUrl -Headers @{ 'User-Agent' = 'RIALTO-Installer/1.0' } -TimeoutSec 25
$tag = $rel.tag_name
$asset = $rel.assets | Where-Object { $_.name -match '\.zip$' -and $_.name -match 'win' } | Select-Object -First 1
if (-not $asset) {
    $asset = $rel.assets | Where-Object { $_.name -match '\.zip$' -and $_.name -notmatch 'mac|darwin|linux|android|ios' } | Select-Object -First 1
}
if (-not $asset) {
    throw "No Windows .zip package found in release $tag."
}
$shaAsset = $rel.assets | Where-Object { $_.name -ieq 'SHA256SUMS.txt' } | Select-Object -First 1
if (-not $shaAsset) {
    $shaAsset = $rel.assets | Where-Object { $_.name -match 'sha256' } | Select-Object -First 1
}

$tmpRoot = Join-Path ([IO.Path]::GetTempPath()) ('rialto-install-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$zipPath = Join-Path $tmpRoot $asset.name
$extractDir = Join-Path $tmpRoot 'extract'

try {
    New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
    Write-Host ("Downloading {0} ({1:N1} MB)..." -f $asset.name, ($asset.size / 1MB))

    $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
    if ($curl) {
        & $curl.Source -fL --retry 2 --connect-timeout 20 -o $zipPath $asset.browser_download_url
        if ($LASTEXITCODE -ne 0) { throw "Download failed (curl exit $LASTEXITCODE)." }
    } else {
        $wc = New-Object System.Net.WebClient
        $wc.Headers.Add('User-Agent', 'RIALTO-Installer/1.0')
        $wc.DownloadFile($asset.browser_download_url, $zipPath)
    }

    if ($shaAsset) {
        Write-Host 'Verifying SHA-256 checksum...'
        $sums = Invoke-RestMethod -Uri $shaAsset.browser_download_url -Headers @{ 'User-Agent' = 'RIALTO-Installer/1.0' } -TimeoutSec 20
        $expected = ''
        foreach ($line in ($sums -split "`r?`n")) {
            if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$') {
                $entryLeaf = [System.IO.Path]::GetFileName($Matches[2].Trim())
                if ($entryLeaf -ieq $asset.name) {
                    $expected = $Matches[1].ToLowerInvariant()
                    break
                }
            }
        }
        if ([string]::IsNullOrEmpty($expected)) {
            throw "SHA-256 checksum entry for $($asset.name) was not found in $($shaAsset.name). Aborting."
        }
        $actual = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) {
            throw "SHA-256 mismatch! Expected $expected, got $actual."
        }
        Write-Host 'SHA-256 verified OK.' -ForegroundColor Green
    }

    Write-Host 'Extracting files...'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $extractDir)

    $exeFound = Get-ChildItem -LiteralPath $extractDir -Filter 'RIALTO.exe' -Recurse -File | Select-Object -First 1
    if (-not $exeFound) {
        throw 'RIALTO.exe not found inside the downloaded archive.'
    }
    $payloadDir = $exeFound.DirectoryName

    New-Item -ItemType Directory -Path $installDir -Force | Out-Null
    $resolvedDir = (Resolve-Path -LiteralPath $installDir).Path

    # Copy all payload files while preserving any existing userdata folder
    Get-ChildItem -LiteralPath $payloadDir -Force | ForEach-Object {
        if ($_.Name -ieq 'userdata') { return }
        Copy-Item -LiteralPath $_.FullName -Destination $resolvedDir -Recurse -Force
    }

    $exePath = Join-Path $resolvedDir 'RIALTO.exe'

    if ($env:RIALTO_NO_SHORTCUT -ne '1') {
        $desktop = [Environment]::GetFolderPath('Desktop')
        if (-not [string]::IsNullOrWhiteSpace($desktop) -and (Test-Path -LiteralPath $desktop)) {
            $lnkPath = Join-Path $desktop 'RIALTO.lnk'
            $ws = New-Object -ComObject WScript.Shell
            $sc = $ws.CreateShortcut($lnkPath)
            $sc.TargetPath = $exePath
            $sc.WorkingDirectory = $resolvedDir
            $sc.IconLocation = "$exePath,0"
            $sc.Description = 'RIALTO Private Cinema'
            $sc.Save()
            Write-Host "Desktop shortcut created: $lnkPath" -ForegroundColor Green
        }
    }

    Write-Host ''
    Write-Host "RIALTO $tag installed successfully!" -ForegroundColor Green
    Write-Host "Location: $exePath"
    Write-Host 'You can now double-click RIALTO on your Desktop to launch.'
} finally {
    if (Test-Path -LiteralPath $tmpRoot) {
        Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
