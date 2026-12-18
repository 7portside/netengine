param(
    [string]$Version = '',
    [string]$DistDir = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $Version) {
    [xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Encoding UTF8
    $group = @($props.Project.PropertyGroup) | Select-Object -First 1
    $Version = ([string]$group.Version).Trim()
}
if (-not $Version) { throw 'Could not determine project version from Directory.Build.props.' }

if (-not $DistDir) { $DistDir = Join-Path $root 'dist\NetEngine-win-x64' }
if (-not (Test-Path (Join-Path $DistDir 'NetEngine.exe'))) {
    throw "Published app not found in $DistDir. Run scripts\build.ps1 -Publish (or dotnet publish) first."
}

function Find-Iscc {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    throw 'ISCC.exe (Inno Setup 6) was not found. Install Inno Setup 6 (https://jrsoftware.org/isdl.php) or run: winget install JRSoftware.InnoSetup'
}

$iscc = Find-Iscc
$iss = Join-Path $root 'installer\NetEngine.iss'
$outDir = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Write-Host "==> Building installer with Inno Setup ($Version)" -ForegroundColor Cyan
Write-Host "ISCC:  $iscc"
& $iscc "/DMyAppVersion=$Version" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }

$setup = Join-Path $outDir "NetEngine-Setup-$Version.exe"
if (-not (Test-Path $setup)) { throw "Installer was not created: $setup" }
Write-Host "Installer: $setup" -ForegroundColor Green
