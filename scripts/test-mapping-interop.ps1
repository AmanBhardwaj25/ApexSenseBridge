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

. (Join-Path $PSScriptRoot "tray-test-isolation.ps1")
& (Join-Path $work "bin\ApexSenseBridgeTray.InteropTests.exe") $hostExe
exit $LASTEXITCODE
