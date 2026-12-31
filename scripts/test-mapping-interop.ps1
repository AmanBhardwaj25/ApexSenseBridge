# Runs the Tray's mapping client against the engine's pipe server, with a
# scripted controller and printed (never sent) keyboard and mouse output.
param(
    # CMake build folder; configured when empty.
    [string]$BuildDir = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("ApexSenseBridge-Interop-" + [Guid]::NewGuid().ToString("N"))
if (-not $BuildDir) { $BuildDir = Join-Path ([IO.Path]::GetTempPath()) "ApexSenseBridge-InteropBuild" }

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$visualStudio = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
if ($LASTEXITCODE -ne 0 -or -not $visualStudio) { throw "Visual Studio was not found." }
$msbuild = Join-Path $visualStudio "MSBuild\Current\Bin\MSBuild.exe"

if (-not (Test-Path -LiteralPath (Join-Path $BuildDir "CMakeCache.txt"))) {
    & cmake -S $root -B $BuildDir
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
& cmake --build $BuildDir --config Release --target ApexSenseBridgeMappingInteropHost
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$hostExe = Join-Path $BuildDir "Release\ApexSenseBridgeMappingInteropHost.exe"
if ([IO.File]::ReadAllText($hostExe, [Text.Encoding]::ASCII).Contains("SendInput")) {
    throw "The interop host can send real input."
}

& $msbuild (Join-Path $root "tests\interop\ApexSenseBridgeTray.InteropTests.csproj") /t:Rebuild /nologo /v:minimal `
    /p:Configuration=Release "/p:OutputPath=$work\bin\" "/p:IntermediateOutputPath=$work\obj\"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Real engines from before menus and before the switcher, built once from
# history, to check what the Tray sends them.
$olderHosts = @()
foreach ($commit in "e2861c8", "94a1956") {
    $old = "$BuildDir-$commit"
    $oldExe = Join-Path $old "build\Release\ApexSenseBridgeMappingInteropHost.exe"
    if (-not (Test-Path -LiteralPath $oldExe)) {
        & git -C $root cat-file -e "$commit^{commit}"
        if ($LASTEXITCODE -ne 0) { $olderHosts = @(); break }
        [void](New-Item -ItemType Directory -Force -Path (Join-Path $old "source"))
        $archive = Join-Path $old "source.zip"
        & git -C $root archive --format=zip -o $archive $commit
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Expand-Archive -LiteralPath $archive -DestinationPath (Join-Path $old "source") -Force
        & cmake -S (Join-Path $old "source") -B (Join-Path $old "build")
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & cmake --build (Join-Path $old "build") --config Release --target ApexSenseBridgeMappingInteropHost
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    if ([IO.File]::ReadAllText($oldExe, [Text.Encoding]::ASCII).Contains("SendInput")) {
        throw "The interop host can send real input."
    }
    $olderHosts += $oldExe
}

. (Join-Path $PSScriptRoot "tray-test-isolation.ps1")
& (Join-Path $work "bin\ApexSenseBridgeTray.InteropTests.exe") $hostExe @olderHosts
exit $LASTEXITCODE
