# Tests the on-screen keyboard with a fake output: no key is ever sent. Also builds
# KeyboardCheck.exe, a window to type into by hand; it is not run here.
param(
    [string]$CheckOutput = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("ApexSenseBridge-Keyboard-" + [Guid]::NewGuid().ToString("N"))
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$visualStudio = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
if ($LASTEXITCODE -ne 0 -or -not $visualStudio) { throw "Visual Studio was not found." }
$msbuild = Join-Path $visualStudio "MSBuild\Current\Bin\MSBuild.exe"

. (Join-Path $PSScriptRoot "tray-test-isolation.ps1")
try {
    & $msbuild (Join-Path $root "tests\keyboard\ApexSenseBridgeTray.KeyboardTests.csproj") /t:Rebuild /nologo /v:quiet `
        /p:Configuration=Release "/p:OutputPath=$work\bin\" "/p:IntermediateOutputPath=$work\obj\"
    if ($LASTEXITCODE -ne 0) { throw "The keyboard tests did not build." }

    if (-not $CheckOutput) { $CheckOutput = Join-Path $root "dist\keyboard-check" }
    [void](New-Item -ItemType Directory -Force $CheckOutput)
    $compiler = Join-Path $visualStudio "MSBuild\Current\Bin\Roslyn\csc.exe"
    & $compiler /nologo /target:winexe "/out:$(Join-Path $CheckOutput 'KeyboardCheck.exe')" `
        /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll (Join-Path $root "tests\keyboard\KeyboardCheck.cs")
    if ($LASTEXITCODE -ne 0) { throw "KeyboardCheck did not build." }

    & (Join-Path $work "bin\ApexSenseBridgeTray.KeyboardTests.exe") $root
    $result = $LASTEXITCODE
    Write-Output "Check window: $(Join-Path $CheckOutput 'KeyboardCheck.exe')"
} finally {
    Remove-Item -Recurse -Force $work, $script:TestTrayData -ErrorAction SilentlyContinue
}
exit $result
