param(
    [switch]$SkipNative,
    [switch]$SkipTests,
    [switch]$Publish,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $root 'src\NetEngine.App\NetEngine.App.csproj'
$testProject = Join-Path $root 'tests\NetEngine.Core.Tests\NetEngine.Core.Tests.csproj'

function Invoke-DotNet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

# 1. Native x64/x86 shim + injector (Winsock hooks are compiled separately for each bitness).
if (-not $SkipNative) {
    & (Join-Path $PSScriptRoot 'build-native.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }
}

# 2. Managed app (Core is referenced by the app project).
Write-Host "==> Building NetEngine ($Configuration)" -ForegroundColor Cyan
Invoke-DotNet @('build', $appProject, '-c', $Configuration, '-nologo')

# 3. Unit tests.
if (-not $SkipTests) {
    Write-Host '==> Running unit tests' -ForegroundColor Cyan
    Invoke-DotNet @('test', $testProject, '-c', $Configuration, '-nologo')
}

# 4. Optional self-contained publish into dist\NetEngine-win-x64 (+ zip).
if ($Publish) {
    Write-Host '==> Publishing self-contained win-x64 build' -ForegroundColor Cyan
    $distRoot = Join-Path $root 'dist'
    $dist = Join-Path $distRoot 'NetEngine-win-x64'
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $distRoot | Out-Null
    # Drop artifacts from previous versions so dist contains only the current release files.
    Get-ChildItem $distRoot -File | Where-Object { $_.Name -like 'NetEngine-Setup-*' -or $_.Name -like 'NetEngine-win-x64.zip*' } | Remove-Item -Force
    Invoke-DotNet @('publish', $appProject, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=false', '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $dist, '-nologo')

    foreach ($file in @('README.md', 'README.ru.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md')) {
        $src = Join-Path $root $file
        if (Test-Path $src) { Copy-Item $src (Join-Path $dist $file) -Force }
    }

    # Include docs so screenshots and links in README work inside the unpacked archive.
    $docsSrc = Join-Path $root 'docs'
    if (Test-Path $docsSrc) {
        Copy-Item $docsSrc (Join-Path $dist 'docs') -Recurse -Force
    }

    $zip = Join-Path $distRoot 'NetEngine-win-x64.zip'
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $dist '*') -DestinationPath $zip -CompressionLevel Optimal
    Write-Host "Published: $dist" -ForegroundColor Green
    Write-Host "Archive:   $zip" -ForegroundColor Green

    # Read version from Directory.Build.props (for installer file names).
    [xml]$buildProps = Get-Content (Join-Path $root 'Directory.Build.props') -Encoding UTF8
    $version = ([string]@($buildProps.Project.PropertyGroup)[0].Version).Trim()

    # Installer (Inno Setup 6). GitHub windows-latest ships with ISCC; locally install it with
    # `winget install JRSoftware.InnoSetup` if it is missing.
    & (Join-Path $PSScriptRoot 'build-installer.ps1') -Version $version -DistDir $dist
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
    $setup = Join-Path $distRoot "NetEngine-Setup-$version.exe"
    if (-not (Test-Path $setup)) { throw "Installer not found: $setup" }
    Write-Host "Installer: $setup" -ForegroundColor Green

    # SHA-256 checksums next to the release assets.
    foreach ($artifact in @($zip, $setup)) {
        $hash = (Get-FileHash $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
        $line = "$hash  $([System.IO.Path]::GetFileName($artifact))"
        [System.IO.File]::WriteAllText("$artifact.sha256", $line + "`n", [System.Text.UTF8Encoding]::new($false))
        Write-Host "SHA-256:   $line"
    }
}

Write-Host 'Build complete.' -ForegroundColor Green
