param(
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root 'native'
$buildRoot = Join-Path $root 'build\native'

if ($Clean -and (Test-Path $buildRoot)) {
    Remove-Item $buildRoot -Recurse -Force
}

function Find-CMake {
    $cmd = Get-Command cmake -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        'C:\Program Files\CMake\bin\cmake.exe',
        'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
    )
    foreach ($c in $candidates) { if (Test-Path $c) { return $c } }
    throw 'cmake.exe was not found. Install CMake or Visual Studio Build Tools.'
}

$cmake = Find-CMake

foreach ($arch in @('x64', 'x86')) {
    $buildDir = Join-Path $buildRoot $arch
    $cmakeArch = if ($arch -eq 'x64') { 'x64' } else { 'Win32' }
    Write-Host "==> Native $arch" -ForegroundColor Cyan
    & $cmake -S $native -B $buildDir -G 'Visual Studio 17 2022' -A $cmakeArch
    if ($LASTEXITCODE -ne 0) { throw "CMake configure failed for $arch" }
    & $cmake --build $buildDir --config Release --parallel
    if ($LASTEXITCODE -ne 0) { throw "CMake build failed for $arch" }
}

$out = Join-Path $root 'artifacts\native'
Get-ChildItem $out -Recurse -File | Select-Object FullName, Length | Format-Table -AutoSize
Write-Host 'Native runtime built.' -ForegroundColor Green
