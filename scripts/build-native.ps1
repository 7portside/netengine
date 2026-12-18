param(
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root 'native'
$buildRoot = Join-Path $root 'build\native-ninja'

if ($Clean -and (Test-Path $buildRoot)) {
    Remove-Item $buildRoot -Recurse -Force
}

function Find-CMake {
    $cmd = Get-Command cmake -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        'C:\Program Files\CMake\bin\cmake.exe',
        'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
    )
    foreach ($c in $candidates) { if (Test-Path $c) { return $c } }
    throw 'cmake.exe was not found. Install CMake or Visual Studio Build Tools.'
}

function Find-Ninja {
    $cmd = Get-Command ninja -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Links\ninja.exe'),
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe',
        'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe',
        'C:\Program Files\CMake\bin\ninja.exe'
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    throw 'ninja.exe was not found. Install Ninja (it ships with Visual Studio and CMake tools).'
}

function Find-VcVarsAll {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $paths = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null
        foreach ($p in @($paths)) {
            if ($p) {
                $bat = Join-Path $p 'VC\Auxiliary\Build\vcvarsall.bat'
                if (Test-Path $bat) { return $bat }
            }
        }
    }

    $candidates = @(
        'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvarsall.bat',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvarsall.bat',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvarsall.bat',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvarsall.bat'
    )
    foreach ($c in $candidates) { if (Test-Path $c) { return $c } }
    throw 'vcvarsall.bat was not found. Install Visual Studio 2022 or Build Tools with the C++ workload.'
}

$cmake = Find-CMake
$ninja = Find-Ninja
$vcvars = Find-VcVarsAll
Write-Host "CMake:  $cmake"
Write-Host "Ninja:  $ninja"
Write-Host "MSVC:   $vcvars"

foreach ($arch in @('x64', 'x86')) {
    $buildDir = Join-Path $buildRoot $arch
    if (Test-Path $buildDir) {
        Remove-Item $buildDir -Recurse -Force
    }

    $vcvarsArch = if ($arch -eq 'x64') { 'x64' } else { 'x64_x86' }
    $ninjaForCMake = $ninja -replace '\\', '/'

    Write-Host "==> Native $arch" -ForegroundColor Cyan
    $cmdFile = Join-Path $env:TEMP "netengine-build-native-$arch.cmd"
    $lines = @(
        '@echo off',
        "call `"$vcvars`" $vcvarsArch",
        'if errorlevel 1 exit /b 1',
        "`"$cmake`" -S `"$native`" -B `"$buildDir`" -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_MAKE_PROGRAM:FILEPATH=`"$ninjaForCMake`"",
        'if errorlevel 1 exit /b 1',
        "`"$cmake`" --build `"$buildDir`" --parallel",
        'exit /b %ERRORLEVEL%'
    )
    Set-Content -Path $cmdFile -Value $lines -Encoding Ascii

    # vcvarsall.bat is fragile when the inherited PATH contains malformed or unusual entries
    # (quotes, parentheses, "cloudflared" etc. on some machines): cmd misparses them. Run it
    # with a minimal Windows PATH; vcvarsall adds all Visual Studio paths itself and absolute
    # paths to CMake/Ninja are used in the generated command file.
    $originalPath = $env:PATH
    try {
        $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot;$env:SystemRoot\System32\Wbem;$env:SystemRoot\System32\WindowsPowerShell\v1.0"
        & cmd.exe /d /c $cmdFile
        if ($LASTEXITCODE -ne 0) { throw "Native build failed for $arch (exit code $LASTEXITCODE)." }
    }
    finally {
        $env:PATH = $originalPath
        Remove-Item $cmdFile -ErrorAction SilentlyContinue
    }
}

$out = Join-Path $root 'artifacts\native'
Get-ChildItem $out -Recurse -File | Select-Object FullName, Length | Format-Table -AutoSize
Write-Host 'Native runtime built.' -ForegroundColor Green
