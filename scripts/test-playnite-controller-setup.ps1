# Tests the Playnite add-on without Playnite: a fake IPlayniteAPI and a fake Tray.
param(
    [string]$PlayniteSdkPath = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("ApexSense-AddonTests-" + [Guid]::NewGuid().ToString("N"))
if (-not $PlayniteSdkPath) { $PlayniteSdkPath = Join-Path $env:LOCALAPPDATA "Playnite\Playnite.SDK.dll" }
if (-not (Test-Path -LiteralPath $PlayniteSdkPath)) { throw "Playnite.SDK.dll was not found. Pass -PlayniteSdkPath." }

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$visualStudio = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
if (-not $visualStudio) { throw "Visual Studio was not found." }
$msbuild = Join-Path $visualStudio "MSBuild\Current\Bin\MSBuild.exe"
$csc = Join-Path $visualStudio "MSBuild\Current\Bin\Roslyn\csc.exe"

$bin = Join-Path $work "bin"
& $msbuild (Join-Path $root "playnite\ControllerSetup\ControllerSetup.csproj") /t:Rebuild /nologo /v:minimal `
    /p:Configuration=Release "/p:OutputPath=$bin\" "/p:PlayniteSdkPath=$PlayniteSdkPath"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item -LiteralPath $PlayniteSdkPath -Destination $bin

$framework = Join-Path ${env:ProgramFiles(x86)} "Reference Assemblies\Microsoft\Framework\.NETFramework\v4.6.2"
$references = @("System.dll", "System.Core.dll", "System.Web.Extensions.dll", "System.Xaml.dll",
    "PresentationCore.dll", "PresentationFramework.dll", "WindowsBase.dll") |
    ForEach-Object { "/r:" + (Join-Path $framework $_) }
$test = Join-Path $bin "ControllerSetupTests.exe"
& $csc /nologo /noconfig /out:$test /target:exe /codepage:65001 $references "/r:$framework\mscorlib.dll" /nostdlib+ `
    "/r:$bin\Playnite.SDK.dll" "/r:$bin\ApexSenseControllerSetup.dll" `
    (Join-Path $root "tests\playnite\Fakes.cs") (Join-Path $root "tests\playnite\Program.cs")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$data = Join-Path $work "data"
New-Item -ItemType Directory -Force -Path $data | Out-Null
# Nothing here may reach the real data folder.
$env:APEXSENSEBRIDGE_DATA_DIR = $data
& $test $data (Join-Path $root "playnite\ControllerSetup")
$result = $LASTEXITCODE
Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
exit $result
