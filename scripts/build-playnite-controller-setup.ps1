param(
    [string]$PlayniteSdkPath = "",
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$projectDir = Join-Path $root "playnite\ControllerSetup"
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root "dist\controller-setup" }
if (-not $PlayniteSdkPath) { $PlayniteSdkPath = Join-Path $env:LOCALAPPDATA "Playnite\Playnite.SDK.dll" }
if (-not (Test-Path -LiteralPath $PlayniteSdkPath)) { throw "Playnite.SDK.dll was not found. Pass -PlayniteSdkPath." }

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$visualStudio = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
if (-not $visualStudio) { throw "No Visual Studio installation containing MSBuild was found." }
$msbuild = Join-Path $visualStudio "MSBuild\Current\Bin\MSBuild.exe"

$manifest = Get-Content -LiteralPath (Join-Path $projectDir "extension.yaml") -Raw
$id = [regex]::Match($manifest, '(?m)^Id:\s*(.+)$').Groups[1].Value.Trim()
$version = [regex]::Match($manifest, '(?m)^Version:\s*(.+)$').Groups[1].Value.Trim()
if (-not $id -or -not $version) { throw "extension.yaml does not contain a valid Id and Version." }

# The folder to copy into Playnite's Extensions folder.
$folder = Join-Path $OutputDirectory $id
if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }

& $msbuild (Join-Path $projectDir "ControllerSetup.csproj") /t:Rebuild /nologo /v:minimal `
    /p:Configuration=Release "/p:OutputPath=$folder\" "/p:PlayniteSdkPath=$PlayniteSdkPath"
if ($LASTEXITCODE -ne 0) { throw "The add-on did not build." }

# A .pext is a ZIP with extension.yaml at its root. Playnite's Toolbox is not used:
# it writes into Playnite's own data folder.
$package = Join-Path $OutputDirectory ("{0}_{1}.pext" -f $id, ($version -replace '\.', '_'))
$zip = "$package.zip"
Remove-Item -LiteralPath $package, $zip -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $folder "*") -DestinationPath $zip -CompressionLevel Optimal
Move-Item -LiteralPath $zip -Destination $package

Write-Host "Folder:  $folder"
Write-Host "Package: $package"
