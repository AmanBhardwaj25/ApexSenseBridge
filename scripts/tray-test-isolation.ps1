# Dot-sourced by every Tray test before any Tray type is loaded: the tests run
# against a fresh temporary data folder, never the user's real one.
$script:RealTrayData = [IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath("LocalApplicationData")) "ApexSenseBridge"))
$script:TestTrayData = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) ("ApexSenseBridge-TrayTest-" + [Guid]::NewGuid().ToString("N"))))
if ($script:TestTrayData -eq $script:RealTrayData) { throw "The test data folder is the real one." }
[void](New-Item -ItemType Directory -Path $script:TestTrayData)
$env:APEXSENSEBRIDGE_DATA_DIR = $script:TestTrayData

# Fails on a Tray build that does not know the override, or that resolved elsewhere.
function Assert-TrayDataFolderIsolated([Reflection.Assembly]$assembly) {
    $type = $assembly.GetType("ApexSenseBridgeTray.Common.DataFolder")
    if (-not $type) { throw "This Tray build cannot be isolated from the real data folder. Build it again." }
    $root = $type.GetProperty("Root").GetValue($null, $null)
    if ($root -ne $script:TestTrayData -or $root -eq $script:RealTrayData) {
        throw "The Tray test is not isolated: $root"
    }
}
