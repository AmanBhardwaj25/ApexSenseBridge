param(
    [string]$TrayAssembly = (Join-Path (Split-Path -Parent $PSScriptRoot) "build-win\Release\ApexSenseBridgeTray.exe"),
    # A folder for screenshots of the tab, a game's page and the quick panel.
    [string]$Shots = "",
    [string]$Language = "en"
)

# The Installed tab, a game's settings and the quick panel's content. Nothing is
# shown on screen and nothing is started.
$ErrorActionPreference = "Stop"
if ([Threading.Thread]::CurrentThread.ApartmentState -ne "STA") {
    throw "Run this WPF regression test with Windows PowerShell -STA."
}
$TrayAssembly = (Resolve-Path -LiteralPath $TrayAssembly).Path
if ($Shots) { $Shots = (New-Item -ItemType Directory -Force $Shots).FullName }
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
. (Join-Path $PSScriptRoot "tray-test-isolation.ps1")
$assembly = [Reflection.Assembly]::LoadFrom($TrayAssembly)
Assert-TrayDataFolderIsolated $assembly
[System.Windows.Application]::ResourceAssembly = $assembly

# The Application constructor queues App.OnStartup, which starts the whole Tray or
# signals a running one as soon as anything pumps the dispatcher. Abort it.
$dispatcher = [Windows.Threading.Dispatcher]::CurrentDispatcher
$script:operations = New-Object Collections.ArrayList
$hook = [Windows.Threading.DispatcherHookEventHandler]{ param($s, $e) [void]$script:operations.Add($e.Operation) }
$dispatcher.Hooks.add_OperationPosted($hook)
$app = New-Object ApexSenseBridgeTray.App
$dispatcher.Hooks.remove_OperationPosted($hook)
if ($script:operations.Count -eq 0) { throw "App startup was not captured" }
foreach ($operation in $script:operations) { if (-not $operation.Abort()) { throw "App startup could not be aborted" } }
$app.InitializeComponent()
$dispatcher.Invoke([Action] { }, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
foreach ($name in "settings", "singleInstanceMutex", "notifyIcon") {
    if ($null -ne $app.GetType().GetField($name, [Reflection.BindingFlags]"Instance,NonPublic").GetValue($app)) {
        throw "App.OnStartup ran"
    }
}
[ApexSenseBridgeTray.Common.LocalizationManager]::Initialize($Language)
[ApexSenseBridgeTray.Common.ThemeManager]::Initialize()

$all = [Reflection.BindingFlags]"Instance,Static,Public,NonPublic"
function Get-TrayType([string]$name) { $assembly.GetType("ApexSenseBridgeTray.$name", $true) }
function Unwrap([object[]]$values) {
    $result = New-Object object[] $values.Length
    for ($i = 0; $i -lt $values.Length; $i++) { if ($null -ne $values[$i]) { $result[$i] = $values[$i].psobject.BaseObject } }
    , $result
}
function New-Internal([string]$name, [object[]]$arguments = @()) {
    $constructor = (Get-TrayType $name).GetConstructors($all) |
        Where-Object { $_.GetParameters().Count -eq $arguments.Count } | Select-Object -First 1
    $constructor.Invoke((Unwrap $arguments))
}
function Get-Member2($object, [string]$name) {
    $type = $object.GetType()
    $property = $type.GetProperty($name, $all)
    if ($property) { return , $property.GetValue($object, $null) }
    , $type.GetField($name, $all).GetValue($object)
}
function Set-Member2($object, [string]$name, $value) {
    if ($null -ne $value) { $value = $value.psobject.BaseObject }
    $property = $object.GetType().GetProperty($name, $all)
    if ($property) { $property.SetValue($object, $value, $null) }
    else { $object.GetType().GetField($name, $all).SetValue($object, $value) }
}
function Call($object, [string]$name, [object[]]$arguments = @()) {
    $method = $object.GetType().GetMethods($all) |
        Where-Object { $_.Name -eq $name -and $_.GetParameters().Count -eq $arguments.Count } | Select-Object -First 1
    , $method.Invoke($object, (Unwrap $arguments))
}
function Pad($object, [string]$command) {
    [void](Call $object "Handle" @([Enum]::Parse((Get-TrayType "ControllerSetup.PadCommand"), $command)))
}
function Wait-Dispatcher { $dispatcher.Invoke([Action] { }, [Windows.Threading.DispatcherPriority]::ApplicationIdle) }
function Set-Layout($element, [double]$width, [double]$height) {
    $size = New-Object Windows.Size $width, $height
    1..3 | ForEach-Object {
        $element.Measure($size)
        $element.Arrange((New-Object Windows.Rect $size))
        $element.UpdateLayout()
        Wait-Dispatcher
    }
}
function Check($condition, [string]$message) { if (-not $condition) { throw $message } }
function Text([string]$key) { [ApexSenseBridgeTray.Common.LocalizationManager]::Get($key) }

function Write-Cover([string]$path, [string]$colour) {
    $visual = New-Object Windows.Media.DrawingVisual
    $context = $visual.RenderOpen()
    $brush = (New-Object Windows.Media.BrushConverter).ConvertFromString($colour)
    $context.DrawRectangle($brush, $null, (New-Object Windows.Rect 0, 0, 300, 400))
    $context.DrawEllipse([Windows.Media.Brushes]::White, $null, (New-Object Windows.Point 150, 160), 70, 70)
    $context.Close()
    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap 300, 400, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create($path)
    $encoder.Save($stream)
    $stream.Close()
}

function Write-Snapshot([string]$folder, [int]$count, [string[]]$covers) {
    $stores = "Steam", "GOG", "Epic", $null
    $names = "Alpha Game", "Beta Quest", "Gamma Frontier", "Delta Drive", "Epsilon Tactics", "Zeta Garden"
    $games = @(for ($i = 0; $i -lt $count; $i++) {
        $name = if ($i -lt $names.Count) { $names[$i] } else { "Sample Game {0:0000}" -f $i }
        @{ id = "{0:x8}-0000-4000-8000-000000000001" -f ($i + 1); name = $name; source = $stores[$i % 4]
           installDirectory = "D:\Library\$name"; cover = $(if ($covers -and ($i % 7) -ne 6) { $covers[$i % $covers.Count] }) }
    })
    [void](New-Item -ItemType Directory -Force $folder)
    $json = @{ version = 1; games = @($games) } | ConvertTo-Json -Depth 5 -Compress
    [IO.File]::WriteAllText((Join-Path $folder "playnite-library.json"), $json)
}

$count = 0
$window = $null
$manager = $null
try {
    $covers = @()
    $i = 0
    foreach ($colour in "#2E5AAC", "#7A3E9D", "#1F7A5C", "#A8572F", "#8A2F45") {
        $covers += Join-Path $script:TestTrayData "cover$i.png"
        Write-Cover $covers[-1] $colour
        $i++
    }

    $settings = New-Object ApexSenseBridgeTray.Models.TraySettings
    $settings.Language = $Language
    $catalogue = New-Object ApexSenseBridgeTray.Services.CloudGameListService
    [string]$json = '{"games":[{"title":"Alpha Game","normalized":"alphagame","profile":"standard","adaptiveTriggers":true},' +
        '{"title":"Beta Quest","normalized":"betaquest","profile":"standard","adaptiveTriggers":true}]}'
    Check (Call $catalogue "ParseAndLoadJson" @($json)) "Catalogue rejected"
    $manager = New-Object ApexSenseBridgeTray.Services.EngineSessionManager
    $window = New-Object ApexSenseBridgeTray.GameListWindow -ArgumentList @(
        $catalogue, $settings, $null, $manager, $null, $null, "settings")
    (Get-Member2 $window "controllerDetection").Dispose()
    (Get-Member2 $window "gamepadNav").Stop()
    $toolset = New-Internal "Services.ProfileToolset" @($settings, $null, $null)
    Set-Member2 $window "Profiles" $toolset

    function New-Library([string]$folder) {
        $library = New-Internal "Services.PlayniteLibrary" @($folder, $settings, $catalogue)
        [void](Call $library "Reload")
        , $library
    }
    function New-View($library) {
        $model = New-Internal "ControllerSetup.GameSettingsModel" @($settings, $toolset, $library, $catalogue)
        , (New-Internal "ControllerSetup.InstalledGamesView" @($model))
    }

    # Empty states.
    $empty = New-View (New-Library (Join-Path $script:TestTrayData "no-addon"))
    Set-Layout $empty 1000 600
    Check ((Get-Member2 $empty "EmptyText") -eq (Text "Loc_Lib_NoAddonTitle")) "No add-on state"
    Write-Snapshot (Join-Path $script:TestTrayData "nothing") 0 $null
    $nothing = New-View (New-Library (Join-Path $script:TestTrayData "nothing"))
    Set-Layout $nothing 1000 600
    Check ((Get-Member2 $nothing "EmptyText") -eq (Text "Loc_Lib_NothingInstalled")) "Nothing installed state"
    $count++

    # 2,000 games: only what is on screen is made.
    Write-Snapshot (Join-Path $script:TestTrayData "large") 2000 $covers
    $largeLibrary = New-Library (Join-Path $script:TestTrayData "large")
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $large = New-View $largeLibrary
    Set-Layout $large 1400 800
    Write-Output "2,000 games listed and laid out in $($watch.ElapsedMilliseconds) ms"
    Check ((Get-Member2 $large "Shown").Count -eq 2000) "2,000 games were not listed"
    $realized = Get-Member2 $large "RealizedTiles"
    Check ($realized -gt 0 -and $realized -lt 80) "Tiles made for 2,000 games: $realized"
    foreach ($step in 1..60) { Pad $large "Down" }
    Set-Layout $large 1400 800
    $columns = Get-Member2 $large "Columns"
    $selected = Get-Member2 (Get-Member2 $large "Selected") "Library"
    $expected = Get-Member2 (Get-Member2 $large "Shown")[60 * $columns] "Library"
    Check ((Get-Member2 $selected "Id") -eq (Get-Member2 $expected "Id")) "The cursor did not move down"
    $count++

    Set-Member2 $large "Search" "no such game anywhere"
    Set-Layout $large 1400 800
    Check ((Get-Member2 $large "EmptyText") -eq (Text "Loc_Lib_NoResult")) "No result state"
    Set-Member2 $large "Search" "Gamma"
    Set-Layout $large 1400 800
    Check ((Get-Member2 $large "Shown").Count -eq 1) "Search"
    Set-Member2 $large "Search" ""
    $count++

    # The window's tab, and "Turn on for all" asking first with Cancel selected.
    Write-Snapshot (Join-Path $script:TestTrayData "window") 14 $covers
    $library = New-Library (Join-Path $script:TestTrayData "window")
    Set-Member2 $window "Playnite" $library
    [void](Call $window "SetCurrentTab" @([int]5))
    $view = Get-Member2 $window "InstalledView"
    Check ((Get-Member2 $window "PanelInstalled").Visibility -eq "Visible") "The Installed tab is not shown"
    $order = $window.GetType().GetField("TabOrder", $all).GetValue($null)
    Check (($order -join ",") -eq "0,1,5,4,3") "Tab order: $($order -join ',')"
    $items = Call $window "GetSettingsCol0Items" @($false)
    Check (@($items | ForEach-Object { $_.Name }) -contains "TileSettingLearned") "Learned executables is not in Settings"
    Set-Layout $window.Content 1400 900
    Pad $view "Up"
    Pad $view "Up"
    Check ((Get-Member2 $view "CurrentZone").ToString() -eq "Toolbar") "Up did not reach the toolbar"
    [void](Call $view "AskTurnOn")
    Check ((Get-Member2 $view "CurrentZone").ToString() -eq "Confirm") "No confirmation"
    $off = (Get-Member2 $view "Pending").Count
    Pad $view "Select"
    Check ((Get-Member2 $view "CurrentZone").ToString() -eq "Grid") "The confirmation stayed"
    [void](Call $view "AskTurnOn")
    Check ($off -gt 0 -and (Get-Member2 $view "Pending").Count -eq $off) "Cancel was not the default"
    [void](Call $view "FinishTurnOn" @($false))
    $count++

    # A game's page: rows, browsing a choice, cancelling and keeping it.
    $gamma = (Get-Member2 $view "Shown") | Where-Object { (Get-Member2 $_ "Title") -eq "Gamma Frontier" }
    [void](Call $view "OpenPage" @($gamma))
    $page = Get-Member2 $view "Page"
    $rows = Get-Member2 $page "RowIds"
    foreach ($id in "bridge", "type", "button:M1", "button:M4", "strength", "full") {
        Check ($rows -contains $id) "Missing row $id in $($rows -join ',')"
    }
    Check ((Call $settings "GetCustomGames").Count -eq 0) "Looking at a game made an entry"
    Check (Call $page "MoveTo" @("button:M1")) "No M1 row"
    $value = Call $page "ValueOf" @("button:M1")
    Pad $view "Right"
    Check (Get-Member2 $page "IsChoosing") "Right did not browse"
    Pad $view "Back"
    Check (-not (Get-Member2 $page "IsChoosing") -and (Call $page "ValueOf" @("button:M1")) -eq $value) "B did not cancel"
    Pad $view "Right"
    Pad $view "Right"
    Pad $view "Select"
    Check ((Call $page "ValueOf" @("button:M1")) -ne $value) "A did not keep the choice"
    Check ((Get-Member2 $page "RowIds") -contains "reset:map:M1") "The change is not listed with a reset"
    Check (Call $page "MoveTo" @("strength")) "No strength row"
    Pad $view "Select"
    Check ((Get-Member2 $page "RowIds") -contains "trigger") "Own strength has no sliders"
    Check (Call $page "MoveTo" @("bridge")) "No bridge row"
    Pad $view "Select"
    Check ((Call $settings "GetCustomGames").Count -eq 1) "The change made no linked entry"
    Pad $view "Back"
    Check ((Get-Member2 $view "CurrentZone").ToString() -eq "Grid") "B did not close the page"
    $count++

    # The mode button's row reads like the controller picture and follows the setting.
    $gamma = (Get-Member2 $view "Shown") | Where-Object { (Get-Member2 $_ "Title") -eq "Gamma Frontier" }
    [void](Call $view "OpenPage" @($gamma))
    $mode = Text "Loc_Setup_ModeButton"
    $inherited = Text "Loc_Game_Global"
    $switcher = Text "Loc_Setup_Switcher"
    function Get-Row([string]$button) { Call $page "ValueOf" @("button:$button") }
    function Get-Offered([string]$button) {
        Check (Call $page "MoveTo" @("button:$button")) "No $button row"
        foreach ($step in 1..40) { Pad $page "Right"; Get-Row $button }
        Pad $page "Back"
    }
    Check ((Get-Row "M3") -eq ($inherited -f $mode)) "Mode button row: $(Get-Row 'M3')"
    $offered = @(Get-Offered "M3" | Select-Object -Unique)
    Check ($offered.Count -gt 3) "The mode button offers nothing"
    foreach ($value in $offered) {
        Check ($value -eq ($inherited -f $mode) -or $value -eq $mode -or $value.StartsWith("${mode}: ")) "Offered: $value"
        Check (-not $value.Contains($switcher)) "The mode button offers the switcher"
    }
    Check (Call $page "MoveTo" @("button:M3")) "No M3 row"
    foreach ($step in 1..2) { Pad $view "Right" }
    Pad $view "Select"
    Check ((Get-Row "M3").StartsWith("${mode}: ")) "Tap action not shown: $(Get-Row 'M3')"

    # M2 holds the global window switcher, which the mode button cannot take.
    Set-Member2 $settings "ModeButton" "M2"
    [void](Call $view "Reload")
    Check ((Get-Row "M2") -eq ($inherited -f $mode)) "Moved mode button row: $(Get-Row 'M2')"
    Check ((Get-Row "M3") -ne $mode -and -not (Get-Row "M3").StartsWith("${mode}: ")) "The old button still reads as one"
    foreach ($value in @(Get-Offered "M2")) { Check (-not $value.Contains($switcher)) "Offered: $value" }
    Set-Member2 $settings "ModeButton" "Off"
    [void](Call $view "Reload")
    Check ((Get-Row "M2") -eq ($inherited -f $switcher)) "Without a mode button: $(Get-Row 'M2')"
    Set-Member2 $settings "ModeButton" "M3"
    [void](Call $view "Reload")
    Pad $view "Back"
    $count++

    if ($Shots) {
        $suffix = if ($Language -eq "en") { "" } else { "-$Language" }
        $sizes = @(@{ Name = "1000"; W = 1000; H = 650 }, @{ Name = "1400"; W = 1400; H = 900 },
                   @{ Name = "1920"; W = 1920; H = 1080 })
        function Save-Shot($element, $background, $size, [string]$name) {
            Set-Layout $element $size.W $size.H
            # Covers are decoded on worker threads.
            Start-Sleep -Milliseconds 600
            Set-Layout $element $size.W $size.H
            $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size.W, $size.H, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
            $fill = New-Object Windows.Media.DrawingVisual
            $context = $fill.RenderOpen()
            $context.DrawRectangle($background, $null, (New-Object Windows.Rect 0, 0, $size.W, $size.H))
            $context.Close()
            $bitmap.Render($fill)
            $bitmap.Render($element)
            $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
            $stream = [IO.File]::Create((Join-Path $Shots "$name-$($size.Name)$suffix.png"))
            $encoder.Save($stream)
            $stream.Close()
        }
        $content = $window.Content
        $back = if ($window.Background) { $window.Background } else { [Windows.Media.Brushes]::Black }
        Set-Layout $content 1400 900
        Pad $view "Left"
        Pad $view "Right"
        Pad $view "Right"
        foreach ($size in $sizes) { Save-Shot $content $back $size "tab" }
        [void](Call $view "AskTurnOn")
        Save-Shot $content $back $sizes[1] "confirm"
        [void](Call $view "FinishTurnOn" @($false))
        $gamma = (Get-Member2 $view "Shown") | Where-Object { (Get-Member2 $_ "Title") -eq "Gamma Frontier" }
        [void](Call $view "OpenPage" @($gamma))
        foreach ($size in $sizes) { Save-Shot $content $back $size "page" }

        $model = New-Internal "ControllerSetup.GameSettingsModel" @($settings, $toolset, $library, $catalogue)
        $gameId = Get-Member2 (Get-Member2 $gamma "Library") "Id"
        $compose = (Get-TrayType "ControllerSetup.QuickPanelWindow").GetMethod("Compose", $all)
        $theme = New-Object Windows.ResourceDictionary
        $theme.Source = New-Object Uri "/ApexSenseBridgeTray;component/Themes/ConsoleTheme.xaml", ([UriKind]::Relative)
        foreach ($size in $sizes) {
            foreach ($shade in @{ Name = "light"; Colour = "#E8E4DA" }, @{ Name = "dark"; Colour = "#10131A" }) {
                $panelView = New-Internal "ControllerSetup.GameSettingsView" @($model, $true)
                $card = Call $model "Find" @($null, $gameId)
                [void](Call $panelView "Show" @($card))
                $arguments = New-Object object[] 4
                $arguments[0] = $panelView.psobject.BaseObject
                $arguments[1] = $card.psobject.BaseObject
                $layout = $compose.Invoke($null, $arguments)
                $layout.Resources.MergedDictionaries.Add($theme)
                [Windows.Documents.TextElement]::SetFontFamily($layout, (New-Object Windows.Media.FontFamily "Segoe UI"))
                $brush = (New-Object Windows.Media.BrushConverter).ConvertFromString($shade.Colour)
                Save-Shot $layout $brush $size "panel-$($shade.Name)"
            }
        }
    }

    # The mouse and keyboard page of the desktop's controller setup.
    function Find-Id($element, [string]$id) {
        for ($i = 0; $i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($element); $i++) {
            $child = [Windows.Media.VisualTreeHelper]::GetChild($element, $i)
            if ([Windows.Automation.AutomationProperties]::GetAutomationId($child) -eq $id) { return $child }
            $found = Find-Id $child $id
            if ($found) { return $found }
        }
    }
    function Click($element) {
        $element.RaiseEvent((New-Object Windows.RoutedEventArgs ([Windows.Controls.Primitives.ButtonBase]::ClickEvent)))
        Wait-Dispatcher
    }
    $setup = New-Internal "ControllerSetup.ControllerSetupView" @($window)
    Set-Layout $setup 1280 800
    [void](Call $setup "Open" @("@global"))
    Set-Layout $setup 1280 800
    Click (Find-Id $setup "nav-Mouse")
    Set-Layout $setup 1280 800
    Check ($null -ne (Find-Id $setup "mouse-auto") -and $null -eq (Find-Id $setup "mouse-no-way-out")) "The global mouse page"
    [void](Call $setup "Select" @("Cross"))
    Set-Layout $setup 1280 800
    Click (Find-Id $setup "clear")
    Set-Layout $setup 1280 800
    $layout = Call $toolset "Read" @("@mouse")
    Check (-not ($layout.Mappings | Where-Object { $_.Sources -join "+" -eq "Cross" })) "Clear did not change the layout"
    Check (-not ((Call $toolset "Read" @("@global")).Mappings | Where-Object { $_.Sources -join "+" -eq "Cross" })) "The profile gained a button"
    [void](Call $setup "Undo")
    Set-Layout $setup 1280 800
    Check ((Call $toolset "Read" @("@mouse")).Mappings | Where-Object { $_.Sources -join "+" -eq "Cross" }) "Undo"
    Click (Find-Id $setup "mouse-Sticks")
    Set-Layout $setup 1280 800
    Check ($null -ne (Find-Id $setup "role") -and $null -eq (Find-Id $setup "swap") -and $null -eq (Find-Id $setup "analog-L2")) "The stick page"
    Check ($null -eq (Find-Id $setup "slider-speed") -and $null -eq (Find-Id $setup "slider-accel")) "A speed for a stick as arrow keys"
    (Find-Id $setup "role").SelectedIndex = 1
    Set-Layout $setup 1280 800
    Check ($null -ne (Find-Id $setup "slider-speed")) "No speed for a scrolling stick"
    if ($Shots) { Save-Shot $setup ([Windows.Media.Brushes]::Black) @{ Name = "800"; W = 1280; H = 800 } "desktop-mouse-sticks" }
    Click (Find-Id $setup "mouse-Buttons")
    Set-Layout $setup 1280 800
    if ($Shots) { Save-Shot $setup ([Windows.Media.Brushes]::Black) @{ Name = "800"; W = 1280; H = 800 } "desktop-mouse" }
    Click (Find-Id $setup "nav-Buttons")
    Set-Layout $setup 1280 800
    Check ($null -eq (Find-Id $setup "mouse-auto")) "The mouse page stayed"

    # A menu's settings: the delay is asked for only when submenus open by it.
    Click (Find-Id $setup "nav-Radial")
    Set-Layout $setup 1280 800
    Click (Find-Id $setup "tab-menu")
    Set-Layout $setup 1280 800
    $choice = Find-Id $setup "menu-subopen"
    Check ($choice -and $choice.SelectedIndex -eq 0 -and $null -eq (Find-Id $setup "slider-subdelay")) "Submenus open with A by default"
    $choice.SelectedIndex = 1
    Set-Layout $setup 1280 800
    Check ((Call $toolset "Read" @("@global")).Menus[0].SubOpen -eq "delay" -and (Find-Id $setup "slider-subdelay")) "No delay after choosing it"
    [void](Call $setup "Close")
    $count++

    Write-Output "PASS: $count installed games scenarios; no user settings written."
} finally {
    if ($window) { $window.Close() }
    if ($manager) { ([Threading.Timer]$manager.GetType().GetField("healthTimer", $all).GetValue($manager)).Dispose() }
    $app.Shutdown()
    Remove-Item -Recurse -Force $script:TestTrayData -ErrorAction SilentlyContinue
}
