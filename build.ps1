param(
    [string]$Source = 'native',
    [string]$Dest = 'RIALTO.exe',
    [string]$InstallDir = '',
    [switch]$NoShortcut,
    [switch]$SkipMpv
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"

if (-not [string]::IsNullOrWhiteSpace($InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    $resolvedInstall = (Resolve-Path -LiteralPath $InstallDir).Path
    $Dest = Join-Path $resolvedInstall 'RIALTO.exe'
}

& "$fw\csc.exe" /nologo /target:exe /platform:x64 /codepage:65001 "/lib:$fw\WPF" /r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll /out:BrandBuild.exe BrandBuild.cs "$Source\RialtoBrand.cs"
if ($LASTEXITCODE) { throw 'brand compile failed' }

& .\BrandBuild.exe
if ($LASTEXITCODE) { throw 'brand render failed' }

$files = Get-ChildItem -LiteralPath $Source -Filter *.cs -File | Sort-Object Name | Select-Object -ExpandProperty FullName
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /utf8output /codepage:65001 "/out:$Dest" "/lib:$fw" "/lib:$fw\WPF" /r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Net.Http.dll,System.Numerics.dll,System.Web.Extensions.dll,System.IO.Compression.dll,System.IO.Compression.FileSystem.dll /win32icon:icon.ico $files
if ($LASTEXITCODE) { throw 'compile failed' }

Remove-Item -LiteralPath 'BrandBuild.exe','icon24.png' -Force -ErrorAction SilentlyContinue

$exePath = (Resolve-Path -LiteralPath $Dest).Path
$workDir = Split-Path -Parent $exePath
Write-Host "Build complete: $exePath"

# Auto-fetch libmpv-2.dll into target directory if missing
$mpvDll = Join-Path $workDir 'libmpv-2.dll'
$localMpv = Join-Path $PSScriptRoot 'libmpv-2.dll'
if (-not (Test-Path -LiteralPath $mpvDll) -and (Test-Path -LiteralPath $localMpv) -and ($localMpv -ne $mpvDll)) {
    Copy-Item -LiteralPath $localMpv -Destination $mpvDll -Force
}

if (-not $SkipMpv -and -not (Test-Path -LiteralPath $mpvDll)) {
    Write-Host 'libmpv-2.dll not found. Downloading latest Windows x64 libmpv from GitHub...'
    $tmpRoot = Join-Path ([IO.Path]::GetTempPath()) ("rialto-mpv-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $rel = Invoke-RestMethod -Uri 'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest' -Headers @{ 'User-Agent' = 'RIALTO-Build/1.0' } -TimeoutSec 25
        $asset = $rel.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-(?!v3-).*\.7z$' } | Select-Object -First 1
        if (-not $asset) {
            $asset = $rel.assets | Where-Object { $_.name -match '^mpv-dev-x86_64.*\.7z$' } | Select-Object -First 1
        }
        if (-not $asset) { throw 'Could not find mpv-dev-x86_64 archive in latest release.' }

        New-Item -ItemType Directory -Path $tmpRoot -Force | Out-Null
        $archivePath = Join-Path $tmpRoot $asset.name
        $extractDir = Join-Path $tmpRoot 'extract'
        New-Item -ItemType Directory -Path $extractDir -Force | Out-Null

        Write-Host ("Downloading {0} ({1:N1} MB)..." -f $asset.name, ($asset.size / 1MB))
        $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
        if ($curl) {
            & $curl.Source -fL --retry 2 --connect-timeout 20 -o $archivePath $asset.browser_download_url
            if ($LASTEXITCODE -ne 0) { throw "curl download failed (exit $LASTEXITCODE)" }
        } else {
            $wc = New-Object System.Net.WebClient
            $wc.Headers.Add('User-Agent', 'RIALTO-Build/1.0')
            $wc.DownloadFile($asset.browser_download_url, $archivePath)
        }

        Write-Host 'Extracting libmpv-2.dll...'
        $extracted = $false
        $tar = Get-Command tar.exe -ErrorAction SilentlyContinue
        if ($tar) {
            & $tar.Source -xf $archivePath -C $extractDir libmpv-2.dll 2>$null
            if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath (Join-Path $extractDir 'libmpv-2.dll'))) {
                $extracted = $true
            }
        }
        if (-not $extracted) {
            $sevenZip = @(
                (Get-Command 7z.exe -ErrorAction SilentlyContinue | ForEach-Object { $_.Source }),
                "$env:ProgramFiles\7-Zip\7z.exe",
                "${env:ProgramFiles(x86)}\7-Zip\7z.exe"
            ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
            if ($sevenZip) {
                & $sevenZip e -y "-o$extractDir" $archivePath 'libmpv-2.dll' | Out-Null
                if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath (Join-Path $extractDir 'libmpv-2.dll'))) {
                    $extracted = $true
                }
            }
        }

        $foundDll = Get-ChildItem -LiteralPath $extractDir -Filter 'libmpv-2.dll' -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($foundDll) {
            Copy-Item -LiteralPath $foundDll.FullName -Destination $mpvDll -Force
            Write-Host ("libmpv-2.dll ready ({0:N1} MB): {1}" -f ((Get-Item -LiteralPath $mpvDll).Length / 1MB), $mpvDll)
        } else {
            Write-Warning 'Failed to auto-extract libmpv-2.dll (requires Windows 11 tar or 7-Zip). Please manually download mpv-dev-x86_64-*.7z from https://github.com/shinchiro/mpv-winbuild-cmake/releases and place libmpv-2.dll next to RIALTO.exe.'
        }
    } catch {
        Write-Warning "Auto-download of libmpv-2.dll failed: $_"
        Write-Warning 'You can manually download mpv-dev-x86_64-*.7z from https://github.com/shinchiro/mpv-winbuild-cmake/releases and place libmpv-2.dll next to RIALTO.exe.'
    } finally {
        if (Test-Path -LiteralPath $tmpRoot) {
            Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
} elseif (Test-Path -LiteralPath $mpvDll) {
    Write-Host "libmpv-2.dll ready: $mpvDll"
}

if (-not $NoShortcut) {
    try {
        $desktop = [Environment]::GetFolderPath('Desktop')
        if (-not [string]::IsNullOrWhiteSpace($desktop) -and (Test-Path -LiteralPath $desktop)) {
            $lnkPath = Join-Path $desktop 'RIALTO.lnk'
            $ws = New-Object -ComObject WScript.Shell
            $sc = $ws.CreateShortcut($lnkPath)
            $sc.TargetPath = $exePath
            $sc.WorkingDirectory = $workDir
            $sc.IconLocation = "$exePath,0"
            $sc.Description = 'RIALTO · 私人影院'
            $sc.Save()
            Write-Host "Desktop shortcut created: $lnkPath"
        }
    } catch {
        Write-Warning "Failed to create desktop shortcut: $_"
    }
}
