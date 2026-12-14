param(
    [string]$Source = 'native',
    [string]$Dest = 'RIALTO.exe',
    [switch]$NoShortcut
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"

& "$fw\csc.exe" /nologo /target:exe /platform:x64 /codepage:65001 "/lib:$fw\WPF" /r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll /out:BrandBuild.exe BrandBuild.cs "$Source\RialtoBrand.cs"
if ($LASTEXITCODE) { throw 'brand compile failed' }

& .\BrandBuild.exe
if ($LASTEXITCODE) { throw 'brand render failed' }

$files = Get-ChildItem -LiteralPath $Source -Filter *.cs -File | Sort-Object Name | Select-Object -ExpandProperty FullName
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /utf8output /codepage:65001 "/out:$Dest" "/lib:$fw" "/lib:$fw\WPF" /r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Net.Http.dll,System.Numerics.dll,System.Web.Extensions.dll,System.IO.Compression.dll,System.IO.Compression.FileSystem.dll /win32icon:icon.ico $files
if ($LASTEXITCODE) { throw 'compile failed' }

$exePath = (Resolve-Path -LiteralPath $Dest).Path
$workDir = Split-Path -Parent $exePath
Write-Host "Build complete: $exePath"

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
