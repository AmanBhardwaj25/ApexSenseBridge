param(
    [string]$TrayAssembly = (Join-Path (Split-Path -Parent $PSScriptRoot) "build-win\Release\ApexSenseBridgeTray.exe"),
    # A folder for screenshots of every page at three sizes.
    [string]$Shots = "",
    [string]$Language = "en"
)

# The full-screen setup, driven with controller events only. Nothing is shown on
# screen, nothing is started and no input is sent.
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
[ApexSenseBridgeTray.Common.LocalizationManager]::Initialize($(if ($Language -eq "de-length") { "en" } else { $Language }))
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

$padEvent = Get-TrayType "ControllerSetup.PadEvent"
$padButton = Get-TrayType "ControllerSetup.PadButton"
$padPhase = Get-TrayType "ControllerSetup.PadPhase"
$padSource = Get-TrayType "ControllerSetup.PadSource"
function Send($view, [string]$button, [string]$phase) {
    $event = [Activator]::CreateInstance($padEvent, $all, $null,
        [object[]]@([Enum]::Parse($padButton, $button), [Enum]::Parse($padPhase, $phase)), $null)
    try { [void]$view.GetType().GetMethod("Handle", $all).Invoke($view.psobject.BaseObject, [object[]]@($event)) }
    catch { Write-Output "$button $phase at $(Cursor $view) on $(PageOf $view): $($_.Exception.InnerException)"; throw }
}
# Press and let go.
function Tap($view, [string]$button) { Send $view $button "Press"; Send $view $button "Release" }
function Items($view) { @(Get-Member2 $view "ItemIds") }
function Cursor($view) { Get-Member2 $view "CursorId" }
function Depth($view) { Get-Member2 $view "Depth" }
function PageOf($view) { (Get-Member2 $view "CurrentPage").ToString() }

# Moves the cursor to an item with the stick alone: the shortest path the items allow.
function Go($view, [string]$id) {
    Check ((Items $view) -contains $id) "No item $id in $((Items $view) -join ', ')"
    $start = Cursor $view
    if ($start -eq $id) { return }
    $paths = @{ $start = @() }
    $queue = New-Object Collections.Queue
    $queue.Enqueue($start)
    while ($queue.Count -gt 0 -and -not $paths.ContainsKey($id)) {
        $from = $queue.Dequeue()
        foreach ($direction in "Up", "Down", "Left", "Right") {
            [void](Call $view "MoveTo" @($from))
            # A value row uses left and right for itself.
            $stepping = $null -ne (Get-Member2 (Get-Member2 $view "current") "Step")
            if ($stepping -and ($direction -eq "Left" -or $direction -eq "Right")) { continue }
            Tap $view $direction
            $to = Cursor $view
            if (-not $paths.ContainsKey($to)) {
                $paths[$to] = @($paths[$from]) + $direction
                $queue.Enqueue($to)
            }
        }
    }
    Check ($paths.ContainsKey($id)) "The stick cannot reach $id from $start"
    [void](Call $view "MoveTo" @($start))
    foreach ($direction in $paths[$id]) { Tap $view $direction }
    Check ((Cursor $view) -eq $id) "Walking to $id ended on $(Cursor $view)"
}
function Choose($view, [string]$id) { Go $view $id; Tap $view "A" }
function Own { @(Call $toolset "OwnItems" @("alphagame")) }
function Read-Profile([string]$key) { Call $toolset "Read" @($key) }
function Mapping([string]$key, [string]$sources, [string]$activator = "single") {
    (Read-Profile $key).Mappings | Where-Object { ($_.Sources -join "+") -eq $sources -and $_.Activator -eq $activator }
}

$count = 0
try {
    $cover = Join-Path $script:TestTrayData "cover.png"
    Write-Cover $cover "#2E5AAC"
    $settings = New-Object ApexSenseBridgeTray.Models.TraySettings
    $settings.Language = $Language
    $catalogue = New-Object ApexSenseBridgeTray.Services.CloudGameListService
    [string]$json = '{"games":[{"title":"Alpha Game","normalized":"alphagame","profile":"standard","adaptiveTriggers":true}]}'
    Check (Call $catalogue "ParseAndLoadJson" @($json)) "Catalogue rejected"
    $toolset = New-Internal "Services.ProfileToolset" @($settings, $null, $null)
    $library = New-Internal "Services.PlayniteLibrary" @($script:TestTrayData, $settings, $catalogue)
    $model = New-Internal "ControllerSetup.GameSettingsModel" @($settings, $toolset, $library, $catalogue)
    $card = Call $model "Find" @("alphagame", $null)

    # The controller as the view sees it.
    $script:held = New-Object Collections.Generic.List[string]
    $script:source = "Stream"
    $script:now = [DateTime]::UtcNow
    $script:raw = [byte[]](128, 128, 128, 128, 0, 0)
    $script:left = 0
    # The keys of whatever layout this machine has; nothing is typed anywhere.
    $keyLayout = Get-TrayType "ControllerSetup.IKeyLayout"
    $script:layout = [Linq.Expressions.Expression]::Lambda([Func``1].MakeGenericType($keyLayout),
        [Linq.Expressions.Expression]::Constant((New-Internal "ControllerSetup.WindowsKeyLayout" @([IntPtr]::Zero)).psobject.BaseObject, $keyLayout)).Compile()
    function New-View($game, $entry) {
        if (-not $entry) {
            $entry = New-Internal "ControllerSetup.KeyboardTextEntry" @(
                [Func[string, string]] { param($key) Text $key }, $script:layout)
        }
        $view = New-Internal "ControllerSetup.FullSetupView" @($model, $game, $entry)
        Set-Member2 $view "Held" ([Func[Collections.Generic.IList[string]]] { , [string[]]$script:held.ToArray() })
        Set-Member2 $view "Raw" ([Func[byte[]]] { , $script:raw })
        Set-Member2 $view "Now" ([Func[DateTime]] { $script:now })
        $sourceType = [Func``1].MakeGenericType($padSource)
        Set-Member2 $view "Source" ([Linq.Expressions.Expression]::Lambda($sourceType,
            [Linq.Expressions.Expression]::Convert(
                [Linq.Expressions.Expression]::Field($script:sourceBox, "Value"), $padSource)).Compile())
        Set-Member2 $view "Leave" ([Action] { $script:left++ })
        $programs = [Collections.Generic.List[Collections.Generic.KeyValuePair[string, string]]]::new()
        $programs.Add((New-Object "Collections.Generic.KeyValuePair[string,string]" "Sample Tool", "C:\Sample\tool.lnk"))
        Set-Member2 $view "Programs" ([Func[Collections.Generic.IList[Collections.Generic.KeyValuePair[string, string]]]] { , $programs }.GetNewClosure())
        Set-Layout $view 1920 1080
        $view
    }
    function Use-Source([string]$name) {
        $script:sourceBox.Value.Value = [int][Enum]::Parse($padSource, $name)
    }
    $holder = New-Object Runtime.CompilerServices.StrongBox[int] ([int][Enum]::Parse($padSource, "Stream"))
    $script:sourceBox = [Linq.Expressions.Expression]::Constant($holder)

    # A button going down or up, as the engine's stream would report it.
    $buttonOf = @{ Cross = "A"; Circle = "B"; Square = "X"; Triangle = "Y"; L1 = "LB"; R1 = "RB"; M1 = "M1"; M2 = "M2"
                   DpadUp = "Up"; Create = "View"; Options = "Menu" }
    function Down($view, [string]$source) { $script:held.Add($source); Send $view $buttonOf[$source] "Press" }
    function Up($view, [string]$source) { [void]$script:held.Remove($source); Send $view $buttonOf[$source] "Release" }
    function Wait-Tick($view, [int]$milliseconds) {
        $script:now = $script:now.AddMilliseconds($milliseconds)
        [void](Call $view "Tick")
    }

    # Every page, and back out, with the shoulder buttons.
    $view = New-View $card
    foreach ($expected in "Combos", "Sticks", "Radial", "Changed", "Mouse", "Buttons") {
        Tap $view "RB"
        Check ((PageOf $view) -eq $expected) "RB went to $(PageOf $view), not $expected"
        Check ((Items $view).Count -gt 0 -and (Cursor $view)) "Nothing to point at on $expected"
    }
    Tap $view "LB"
    Check ((PageOf $view) -eq "Mouse") "LB did not go back"
    Tap $view "RB"
    Tap $view "B"
    Check ($script:left -eq 1) "B on a page did not leave"
    $count++

    # Buttons: the picture, the press type, the action list and each kind.
    foreach ($source in "M1", "M2", "M3", "M4", "PS", "L1", "DpadUp", "Cross", "R3") { Go $view "pad:$source" }
    Choose $view "pad:M1"
    Check ((Depth $view) -eq 2 -and (Items $view) -contains "press:single") "No press types"
    Choose $view "press:long"
    Check ((Depth $view) -eq 3 -and (Items $view) -contains "kind:key") "No action list"
    Choose $view "kind:media"
    Choose $view "choice:0"
    Check ((Depth $view) -eq 2) "The choice did not go back to the control"
    Check ((Mapping "alphagame" "M1" "long").Action -eq "key:AF") "Media key not saved"
    Check ((Own) -contains "map:M1") "The game has nothing of its own"
    foreach ($kind in "mouse", "system", "menu", "type") {
        Choose $view "press:long"
        if ((Items $view) -notcontains "kind:$kind") { throw "No kind $kind" }
        Choose $view "kind:$kind"
        if (@(Items $view) -contains "choice:0") { Choose $view "choice:0" } else { Tap $view "B" }
        while ((Depth $view) -gt 2) { Tap $view "B" }
    }
    Choose $view "press:long"; Choose $view "kind:none"
    Check ((Mapping "alphagame" "M1" "long").Action -eq "none") "Do nothing"
    Choose $view "press:long"; Choose $view "kind:switch"
    Check ((Mapping "alphagame" "M1" "long").Action -eq "none" -and (Get-Member2 $view "Message")) "A refused choice"
    Go $view "press:long"; Tap $view "X"; Choose $view "press:single"; Choose $view "kind:switch"
    Check ((Mapping "alphagame" "M1").Action -eq (Get-TrayType "Services.ProfileText").GetField("Switcher", $all).GetValue($null)) "Switch windows: $((Mapping 'alphagame' 'M1').Action) / $(Get-Member2 $view 'Message') / $((Items $view) -join ',')"
    Go $view "press:single"; Tap $view "X"
    Choose $view "press:long"; Choose $view "kind:app"; Choose $view "program:0"
    Check ((Mapping "alphagame" "M1" "long").Action.StartsWith("run:")) "Open an app"
    Choose $view "press:long"; Choose $view "quick:0"
    Check ((Depth $view) -eq 2) "A recent choice"
    $count++

    # A key combination picked on the keyboard: Ctrl, Shift, Esc.
    Choose $view "press:long"; Choose $view "kind:key"
    $entry = Get-Member2 $view "Entry"
    Check (Get-Member2 $entry "IsOpen") "No keyboard"
    function Move-Key([string]$token) {
        $queue = New-Object Collections.Queue
        $start = Get-Member2 $entry "cursor"
        $seen = @{ $start = @() }
        $queue.Enqueue($start)
        $found = $null
        while ($queue.Count -gt 0 -and -not $found) {
            $from = $queue.Dequeue()
            foreach ($direction in "Up", "Down", "Left", "Right") {
                Set-Member2 $entry "cursor" $from
                Tap $view $direction
                $to = Get-Member2 $entry "cursor"
                if (-not $seen.ContainsKey($to)) {
                    $seen[$to] = @($seen[$from]) + $direction
                    $queue.Enqueue($to)
                    if ((Get-Member2 $to "Token") -eq $token) { $found = $to; break }
                }
            }
        }
        Check $found "The stick cannot reach key $token"
        Set-Member2 $entry "cursor" $start
        foreach ($direction in $seen[$found]) { Tap $view $direction }
    }
    foreach ($token in "11", "10", "1B") { Move-Key $token; Tap $view "A" }
    Check (-not (Get-Member2 $entry "IsOpen")) "The keyboard stayed open"
    Check ((Mapping "alphagame" "M1" "long").Action -eq "key:11+10+1B") "Ctrl+Shift+Esc: $((Mapping 'alphagame' 'M1' 'long').Action)"
    $count++

    # A controller button from the output picture, then two together.
    Choose $view "press:long"; Choose $view "kind:pad"; Choose $view "pad:Cross"
    Check ((Mapping "alphagame" "M1" "long").Action -eq "pad:Cross") "Controller button"
    Choose $view "press:long"; Choose $view "kind:pad"
    Go $view "pad:L1"; Tap $view "X"; Go $view "pad:R1"; Tap $view "X"; Tap $view "Menu"
    Check ((Mapping "alphagame" "M1" "long").Action -eq "pad:L1+R1") "Two buttons: $((Mapping 'alphagame' 'M1' 'long').Action)"
    # Options, remove, and reset to global for this control.
    Go $view "press:long"; Tap $view "Y"
    Choose $view "turbo"
    Check ((Mapping "alphagame" "M1" "long").Turbo -ne 0) "Turbo"
    Choose $view "clear"
    Check ((Depth $view) -eq 2 -and -not (Mapping "alphagame" "M1" "long")) "Remove from options"
    Choose $view "press:single"; Choose $view "kind:none"
    Go $view "press:single"; Tap $view "X"
    Check (-not (Mapping "alphagame" "M1")) "X did not remove"
    if ((Items $view) -contains "reset") { Choose $view "reset" }
    Check ((Own) -notcontains "map:M1") "Reset to global left the change"
    Tap $view "B"
    Check ((Depth $view) -eq 1 -and (Cursor $view) -eq "pad:M1") "B did not return to the control: $(Cursor $view)"
    $count++

    # Pick by pressing: B, LB and RB are ordinary buttons there.
    foreach ($source in "R1", "Circle", "M2") {
        Tap $view "Y"
        Check (Get-Member2 $view "IsRecording") "Y did not start"
        Down $view $source; Up $view $source
        Check (-not (Get-Member2 $view "IsRecording") -and (Cursor $view) -eq "pad:$source") "Pressing $source selected $(Cursor $view)"
        Check ((PageOf $view) -eq "Buttons" -and (Depth $view) -eq 1) "Picking $source changed the page"
    }
    Choose $view "pick"
    Down $view "Circle"; Wait-Tick $view 1100
    Check (-not (Get-Member2 $view "IsRecording")) "Holding B did not cancel"
    Up $view "Circle"
    Check ($script:left -eq 1 -and (Depth $view) -eq 1) "The B that cancelled also went back"
    Tap $view "Y"; Wait-Tick $view 21000
    Check (-not (Get-Member2 $view "IsRecording")) "The countdown did not cancel"
    $count++

    # Combinations: recorded, refused, chosen on the picture, removed.
    Tap $view "RB"
    Choose $view "record"
    Down $view "L1"; Down $view "R1"
    Wait-Tick $view 200
    Up $view "L1"; Up $view "R1"
    Check (-not (Get-Member2 $view "IsRecording") -and (Depth $view) -eq 2) "Recording did not finish"
    Choose $view "press:single"; Choose $view "kind:media"; Choose $view "choice:3"
    Check ((Mapping "alphagame" "L1+R1").Action -eq "key:B3") "Combination not saved"
    Tap $view "B"
    Check ((Items $view) -contains "combo:L1+R1:single") "Combination not listed"
    Choose $view "record"; Down $view "L1"; Up $view "L1"
    Check ((Depth $view) -eq 1 -and (Get-Member2 $view "Message")) "One button was accepted"
    Choose $view "choose"; Choose $view "pad:M1"; Choose $view "pad:M2"; Tap $view "Menu"
    Check ((Depth $view) -eq 2 -and (Items $view) -contains "press:single") "Buttons chosen on the picture"
    Tap $view "B"
    Go $view "combo:L1+R1:single"; Tap $view "X"
    Check (-not (Mapping "alphagame" "L1+R1")) "X did not remove the combination"
    $count++

    # Undo and redo with the View button.
    Tap $view "View"
    Choose $view "undo"
    Check ((Mapping "alphagame" "L1+R1").Action -eq "key:B3") "Undo"
    Choose $view "redo"
    Check (-not (Mapping "alphagame" "L1+R1")) "Redo"
    Tap $view "B"
    Check ((Depth $view) -eq 1) "B did not close the list"
    $count++

    # Without the bridge: no back buttons to press, and it says so.
    Use-Source "XInput"
    Choose $view "record"
    $texts = @()
    function Get-Texts($element) {
        for ($i = 0; $i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($element); $i++) {
            $child = [Windows.Media.VisualTreeHelper]::GetChild($element, $i)
            if ($child -is [Windows.Controls.TextBlock]) { $child.Text }
            Get-Texts $child
        }
    }
    Set-Layout $view 1920 1080
    Check (@(Get-Texts $view) -contains (Text "Loc_Full_NoBackButtons")) "No explanation for the back buttons"
    # A change of source during recording cancels it.
    Down $view "L1"
    Use-Source "Stream"
    Up $view "L1"
    Check (-not (Get-Member2 $view "IsRecording") -and (Depth $view) -eq 1) "A source change did not cancel"
    # So does losing the controller to the game.
    Choose $view "record"
    [void](Call $view "Interrupted")
    Check (-not (Get-Member2 $view "IsRecording") -and (Depth $view) -eq 1) "Capture loss did not cancel"
    Check ((Get-Member2 $view "Message") -eq (Text "Loc_Panel_NotBlocked")) "Capture loss was not said"
    $count++

    # Sticks: values change with left and right, faster when held, saved once they rest.
    Tap $view "RB"
    Check ((PageOf $view) -eq "Sticks") "Not on sticks"
    Go $view "value:inner"
    $before = (Read-Profile "alphagame").LeftStick.Inner
    Tap $view "Right"
    Check ((Read-Profile "alphagame").LeftStick.Inner -eq $before) "Saved before it rested"
    Wait-Tick $view 500
    Check ((Read-Profile "alphagame").LeftStick.Inner -eq $before + 1) "Right did not save"
    Send $view "Right" "Press"
    foreach ($i in 1..10) { Send $view "Right" "Repeat" }
    Send $view "Right" "Release"
    Wait-Tick $view 500
    Check ((Read-Profile "alphagame").LeftStick.Inner -gt $before + 20) "Holding was not faster"
    $script:raw = [byte[]](255, 128, 128, 128, 0, 0); Wait-Tick $view 50
    $script:raw = [byte[]](128, 128, 128, 128, 0, 0)
    Choose $view "invertx"
    Check ((Read-Profile "alphagame").LeftStick.InvertX) "Invert"
    Choose $view "preset:2"; Choose $view "analog:L2"; Go $view "value:start"; Tap $view "Right"; Wait-Tick $view 500
    Check ((Read-Profile "alphagame").LeftTrigger.Start -eq 1) "Trigger start"
    Choose $view "reset-analog"
    Check ((Read-Profile "alphagame").LeftTrigger.Start -eq 0) "Reset of one trigger"
    $count++

    # Radial menus, edited on the ring.
    Tap $view "RB"
    Choose $view "menu-add"
    Choose $view "empty"
    Check ((Items $view) -contains "entry:3") "No ring"
    $menuId = Get-Member2 $view "SelectedMenu"
    function Menu { (Read-Profile "alphagame").Menus | Where-Object { $_.Id -eq $menuId } }
    Choose $view "entry:0"
    Choose $view "action"; Choose $view "kind:media"; Choose $view "choice:1"
    Check ((Menu).Items[0].Action -eq "key:AE") "Entry action"
    Choose $view "label"
    Check (Get-Member2 $entry "IsOpen") "No keyboard for the label"
    Tap $view "A"; Tap $view "Menu"
    Check (-not (Get-Member2 $entry "IsOpen") -and (Menu).Items[0].Label) "Label not saved"
    $label = (Menu).Items[0].Label
    Choose $view "icon"; Choose $view "icon:mouse"
    Check ((Menu).Items[0].Icon -eq "mouse") "Icon"
    Go $view "colour"; Tap $view "Right"
    Check ((Menu).Items[0].Color) "Colour"
    Tap $view "B"
    Go $view "entry:0"; Tap $view "Y"
    Check ((Menu).Items.Count -eq 5 -and (Cursor $view) -eq "entry:1") "Y did not add"
    Tap $view "X"
    Check ((Menu).Items.Count -eq 4) "X did not remove"
    # Hold A, move, drop.
    Go $view "entry:0"
    Send $view "A" "Press"; Send $view "A" "Repeat"; Send $view "A" "Release"
    Check (Get-Member2 $view "IsMoving") "Holding A did not pick up"
    Tap $view "Right"
    Check ((Menu).Items[1].Label -eq $label -and (Cursor $view) -eq "entry:1") "Not moved"
    Tap $view "A"
    Check (-not (Get-Member2 $view "IsMoving") -and (Depth $view) -eq 1) "Not dropped"
    Choose $view "entry:2"; Choose $view "submenu"
    Check ((Depth $view) -eq 2 -and (Items $view) -contains "entry:0") "No submenu ring"
    Tap $view "B"
    Choose $view "menu-settings"
    Go $view "mode"; Tap $view "Right"
    Check ((Menu).Mode -eq "toggle") "Menu mode"
    Go $view "size"; Tap $view "Left"
    Check ((Menu).Size -lt 100) "Menu size"
    Check ((Menu).SubOpen -eq "button" -and (Items $view) -notcontains "value:subdelay" -and
        (Items $view) -notcontains "subdelay") "A delay is offered while A opens submenus"
    Go $view "subopen"; Tap $view "Right"
    Check ((Menu).SubOpen -eq "delay" -and (Items $view) -contains "subdelay") "Submenu after a delay: $((Items $view) -join ', ')"
    Go $view "subopen"; Tap $view "Right"
    Check ((Menu).SubOpen -eq "button" -and (Items $view) -notcontains "subdelay") "Submenu with A again"
    # The overlay says what A does on a lit submenu, only while A is the way in.
    function Apply-Word($menu, [int]$highlight) {
        $arguments = [object[]]@((Read-Profile "alphagame"), $menu, 0, $highlight, (Get-Member2 $view "text"), $script:TestTrayData)
        $frame = (Get-TrayType "ControllerSetup.RadialFrame").GetMethod("Build", $all).Invoke($null, (Unwrap $arguments))
        (Get-Member2 $frame "Hints").Children[0].Child.Children[1].Text
    }
    $menu = Menu
    $sub = 1 + @($menu.Items | ForEach-Object { $_.Items.Count -gt 0 }).IndexOf($true)
    Check ($sub -ge 1 -and (Apply-Word $menu $sub) -eq (Text "Loc_Radial_Open")) "No Open hint"
    Check ((Apply-Word $menu 1) -eq (Text "Loc_Radial_Apply")) "Open on an ordinary entry"
    $menu.SubOpen = "delay"
    Check ((Apply-Word $menu $sub) -eq (Text "Loc_Radial_Apply")) "Open hint with a delay"
    Tap $view "B"
    Choose $view "menu-openers"; Choose $view "record"
    Down $view "M1"; Down $view "M2"; Up $view "M1"; Up $view "M2"
    Choose $view "press:single"
    Check ((Mapping "alphagame" "M1+M2").Action -eq "menu:$menuId") "Opener: $((Mapping 'alphagame' 'M1+M2').Action)"
    Check ((Items $view) -contains "opener:0") "Opener not listed"
    Go $view "opener:0"; Tap $view "X"
    Check (-not (Mapping "alphagame" "M1+M2")) "Opener not removed"
    Tap $view "B"
    Choose $view "menu-settings"; Choose $view "delete"; Choose $view "yes"
    Check (-not (Menu)) "Menu not deleted"
    $count++

    # Controller type, everything changed, reset per item and for the game.
    Choose $view "type"
    Choose $view "type:Xbox"
    Check ((Call $settings "GetControllerType" @("alphagame")) -eq "Xbox") "Controller type: $((Items $view) -join ',')"
    Tap $view "RB"
    Check ((PageOf $view) -eq "Changed") "Not on the changes"
    Check ((Items $view) -contains "reset:type" -and (Items $view) -contains "reset-all") "Changes: $((Items $view) -join ',')"
    Choose $view "reset:type"
    Check (-not (Call $settings "GetControllerType" @("alphagame"))) "Type not reset"
    Choose $view "reset-all"; Choose $view "yes"
    Check ((Own).Count -eq 0) "Reset all left: $((Own) -join ',')"
    $count++

    # Global defaults, with the header switch and the View list.
    Tap $view "RB"; Tap $view "RB"
    Choose $view "global"
    Check (Get-Member2 $view "EditingGlobal") "Not editing global"
    Choose $view "pad:L1"; Choose $view "press:long"; Choose $view "kind:media"; Choose $view "choice:2"
    Check ((Mapping "@global" "L1" "long").Action -eq "key:AD") "Global not saved"
    Check ((Own).Count -eq 0) "The game got its own copy"
    Check ((Mapping "alphagame" "L1" "long").Action -eq "key:AD") "The game does not inherit"
    Tap $view "View"; Choose $view "restore"; Choose $view "yes"
    Check (-not (Mapping "@global" "L1" "long")) "Restore defaults"
    Tap $view "B"
    Choose $view "global"
    Check (-not (Get-Member2 $view "EditingGlobal")) "Still editing global"
    [void](Call $view "Close")
    $unknown = New-View $null
    Check ((Get-Member2 $unknown "EditingGlobal") -and (Items $unknown) -notcontains "global") "Without a game"
    [void](Call $unknown "Close")
    $count++

    # A real keyboard, and closing with something unsaved.
    $view = New-View $card
    $keys = [System.Windows.Input.Key]
    [void](Call $view "HandleKey" @($keys::PageDown))
    [void](Call $view "HandleKey" @($keys::PageDown))
    Check ((PageOf $view) -eq "Sticks") "PageDown"
    Go $view "value:outer"
    $before = (Read-Profile "alphagame").LeftStick.Outer
    [void](Call $view "HandleKey" @($keys::Right))
    [void](Call $view "Close")
    Check ((Read-Profile "alphagame").LeftStick.Outer -eq $before + 1) "Closing lost a change"
    $count++

    # A click or a real key opens the keyboard; the next A on the controller still counts.
    $view = New-View $card
    Tap $view "RB"; Tap $view "RB"; Tap $view "RB"
    if ((Items $view) -notcontains "entry:0") { Choose $view "menu-add"; Choose $view "empty" }
    Choose $view "entry:0"
    Go $view "label"
    [void](Call $view "HandleKey" @([System.Windows.Input.Key]::Enter))
    $keyboard = Get-Member2 $view "Entry"
    Check (Get-Member2 $keyboard "IsOpen") "Enter did not open the keyboard"
    Tap $view "B"
    Go $view "label"
    Tap $view "A"
    Check (Get-Member2 $keyboard "IsOpen") "The first A after a real key was lost"
    [void](Call $view "Close")
    $count++

    # Both keyboards: cancel, and everything closing while one is open.
    foreach ($kind in "KeyboardTextEntry", "PlainTextEntry") {
        $arguments = @()
        if ($kind -eq "KeyboardTextEntry") { $arguments = @([Func[string, string]] { param($key) Text $key }, $script:layout) }
        $keyboard = New-Internal "ControllerSetup.$kind" $arguments
        [void](Call $toolset "RestoreDefaults")
        $view = New-View $card $keyboard
        function Stored { (Read-Profile "alphagame") | ConvertTo-Json -Depth 8 -Compress }
        Tap $view "RB"; Tap $view "RB"; Tap $view "RB"
        if ((Items $view) -notcontains "entry:0") { Choose $view "menu-add"; Choose $view "empty" }
        $menuId = Get-Member2 $view "SelectedMenu"
        Choose $view "entry:0"; Choose $view "action"; Choose $view "kind:media"; Choose $view "choice:0"
        $before = Stored
        Choose $view "label"
        Check (Get-Member2 $keyboard "IsOpen") "$kind did not open for a label"
        Tap $view "B"
        Check (-not (Get-Member2 $keyboard "IsOpen") -and (Stored) -eq $before -and (Depth $view) -eq 2) "$kind cancel changed something"
        Choose $view "label"
        Tap $view "A"
        if ($kind -eq "KeyboardTextEntry") { Tap $view "Menu" }
        Check (-not (Get-Member2 $keyboard "IsOpen")) "$kind did not finish a label"
        if ($kind -eq "KeyboardTextEntry") { Check ((Stored) -ne $before) "The typed label was not saved" }
        $before = Stored
        Choose $view "action"; Choose $view "kind:key"
        Check (Get-Member2 $keyboard "IsOpen") "$kind did not open for a key"
        Tap $view "B"
        Check (-not (Get-Member2 $keyboard "IsOpen") -and (Stored) -eq $before) "$kind cancel of a key changed something"
        if ($kind -eq "KeyboardTextEntry") {
            Choose $view "kind:key"
            $entry = $keyboard
            foreach ($token in "11", "41") { Move-Key $token; Tap $view "A" }
            $menu = (Read-Profile "alphagame").Menus | Where-Object { $_.Id -eq $menuId }
            Check ($menu.Items[0].Action -eq "key:11+41") "Combination through the keyboard: $($menu.Items[0].Action)"
            Choose $view "action"
        }
        # An emergency stop ends the session, which closes the view.
        Choose $view "kind:key"
        $before = Stored
        [void](Call $view "Close")
        Check (-not (Get-Member2 $keyboard "IsOpen") -and (Stored) -eq $before) "$kind stayed open after the stop"
        $keyboard = New-Internal "ControllerSetup.$kind" $arguments
        $view = New-View $card $keyboard
        Tap $view "RB"; Tap $view "RB"; Tap $view "RB"
        Choose $view "entry:0"; Choose $view "label"
        Check (Get-Member2 $keyboard "IsOpen") "$kind did not open again"
        [void](Call $view "Close")
        Check (-not (Get-Member2 $keyboard "IsOpen") -and (Stored) -eq $before) "$kind kept a label after the stop"
        $count++
    }

    # Mouse and keyboard: a game's own layout, then the global one.
    function Layout-Of([string]$key, [string]$sources) { @(Mapping $key $sources)[0].Action }
    $view = New-View $card
    Tap $view "LB"
    Check ((PageOf $view) -eq "Mouse" -and (Items $view) -contains "pad:Cross" -and (Items $view) -contains "mouse-reset" -and
        (Items $view) -notcontains "mouse-auto") "The game's mouse page: $((Items $view) -join ', ')"
    $profileBefore = (Read-Profile "alphagame") | ConvertTo-Json -Depth 8 -Compress
    Choose $view "pad:Cross"; Choose $view "press:single"
    Check ((Items $view) -notcontains "kind:menu") "A layout offered menus"
    Choose $view "kind:mouse"
    Choose $view "choice:10"
    Check ((Layout-Of "@mouse:alphagame" "Cross") -eq "slow") "Slow pointer: $(Layout-Of '@mouse:alphagame' 'Cross')"
    Check ((Layout-Of "@mouse" "Cross") -eq "wheel:down" -and ((Read-Profile "alphagame") | ConvertTo-Json -Depth 8 -Compress) -eq $profileBefore) "The wrong thing changed"
    Tap $view "B"
    Go $view "mouse:Sticks"; Tap $view "A"
    Check ((Items $view) -contains "role" -and (Items $view) -notcontains "value:speed" -and (Items $view) -notcontains "value:accel" -and
        (Items $view) -notcontains "analog:L2" -and (Items $view) -notcontains "swap") "The arrow stick: $((Items $view) -join ', ')"
    Go $view "role"; Tap $view "Left"
    Check ((Read-Profile "@mouse:alphagame").LeftStick.Role -eq "wasd" -and (Items $view) -notcontains "value:speed") "A speed for a WASD stick"
    Tap $view "Left"
    Check ((Read-Profile "@mouse:alphagame").LeftStick.Role -eq "scroll" -and (Items $view) -contains "value:speed" -and
        (Items $view) -notcontains "value:accel") "The scrolling stick: $((Items $view) -join ', ')"
    Go $view "value:speed"; Tap $view "Right"; Wait-Tick $view 500
    Check ((Read-Profile "@mouse:alphagame").LeftStick.Speed -eq 51) "Scroll speed"
    Go $view "role"; Tap $view "Right"
    Check ((Read-Profile "@mouse:alphagame").LeftStick.Role -eq "wasd") "Role: $((Read-Profile '@mouse:alphagame').LeftStick.Role)"
    Go $view "analog:R3"; Tap $view "A"
    Check ((Items $view) -contains "value:accel") "No acceleration for the pointer"
    Tap $view "View"; Choose $view "undo"; Tap $view "B"
    Check ((Read-Profile "@mouse:alphagame").LeftStick.Role -eq "scroll") "Undo of a role"
    Go $view "mouse-reset"; Tap $view "A"; Choose $view "yes"
    Check ((Layout-Of "@mouse:alphagame" "Cross") -eq "wheel:down" -and (Read-Profile "@mouse:alphagame").LeftStick.Speed -eq 50) "Reset to the global layout"
    Choose $view "global"
    Check ((Items $view) -contains "mouse-auto" -and -not $settings.MouseModeAutomatic) "No automatic switch, or on by default"
    $settings.HideRadialMenus = $false
    Choose $view "mouse-auto"
    Check ($settings.MouseModeAutomatic) "The automatic switch did not turn on"
    Choose $view "mouse-auto"
    Check (-not $settings.MouseModeAutomatic) "The automatic switch did not turn off"
    # An engine without the mode: the page is not there.
    $supported = (Get-TrayType "Services.MouseLayouts").GetField("Supported", $all)
    $before = $supported.GetValue($null)
    $supported.SetValue($null, [Func[bool]] { $false })
    try {
        $view = New-View $card
        Tap $view "LB"
        Check ((PageOf $view) -eq "Changed") "The hidden page was reached: $(PageOf $view)"
    } finally { $supported.SetValue($null, $before) }
    $count++

    if ($Shots) {
        # A third longer than the longest translation, for German.
        if ($Language -eq "de-length") {
            $field = [ApexSenseBridgeTray.Common.LocalizationManager].GetField("loadedDictionaries", $all)
            $loaded = $field.GetValue($null)["en"]
            foreach ($key in @($loaded.Keys)) {
                if ($key.StartsWith("Loc_")) { $loaded[$key] = $loaded[$key] + " Einstellungsbezeichnung" }
            }
        }
        [void](Call $toolset "RestoreDefaults")
        $sizes = @(@{ W = 1920; H = 1080 }, @{ W = 2560; H = 1440 }, @{ W = 3840; H = 2160 })
        function Save-Shot($element, [string]$colour, $size, [string]$name) {
            Set-Layout $element $size.W $size.H
            $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size.W, $size.H, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
            $fill = New-Object Windows.Media.DrawingVisual
            $context = $fill.RenderOpen()
            $brush = (New-Object Windows.Media.BrushConverter).ConvertFromString($colour)
            $context.DrawRectangle($brush, $null, (New-Object Windows.Rect 0, 0, $size.W, $size.H))
            $context.Close()
            $bitmap.Render($fill)
            $bitmap.Render($element)
            $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
            $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
            $stream = [IO.File]::Create((Join-Path $Shots "$name-$($size.H)-$Language.png"))
            $encoder.Save($stream)
            $stream.Close()
        }
        function Save-All($view, [string]$name) {
            foreach ($size in $sizes) {
                Save-Shot $view "#E8E4DA" $size "$name-light"
                if ($size.H -eq 1080) { Save-Shot $view "#10131A" $size "$name-dark" }
            }
        }
        $view = New-View $card
        Go $view "pad:M2"
        Save-All $view "buttons"
        Choose $view "pad:M2"; Save-All $view "control"
        Choose $view "press:single"; Save-All $view "actions"
        Choose $view "kind:key"; Save-All $view "keys"
        Tap $view "B"; Choose $view "kind:pad"; Save-All $view "output"
        Tap $view "B"; Tap $view "B"; Tap $view "B"
        Tap $view "Y"; Save-All $view "recording"; [void](Call $view "Interrupted")
        Tap $view "RB"; Save-All $view "combos"
        Tap $view "RB"; Go $view "value:inner"; Save-All $view "sticks"
        Tap $view "RB"
        if ((Items $view) -notcontains "entry:0") { Choose $view "menu-add"; Choose $view "general" }
        Go $view "entry:0"; Save-All $view "radial"
        Choose $view "entry:0"; Save-All $view "entry"
        Choose $view "icon"; Save-All $view "icons"
        Tap $view "B"; Tap $view "B"; Choose $view "menu-settings"; Save-All $view "menu"
        Tap $view "B"; Tap $view "RB"; Save-All $view "changed"
        Choose $view "global"; Save-All $view "global"
        Tap $view "RB"; Save-All $view "mouse"
        Choose $view "pad:Cross"; Save-All $view "mouse-control"
        Tap $view "B"; Choose $view "mouse:Sticks"; Save-All $view "mouse-sticks"
        Choose $view "mouse:Combos"; Save-All $view "mouse-combos"
    }

    Write-Output "PASS: $count full-screen setup scenarios; no user settings written."
} finally {
    $app.Shutdown()
    Remove-Item -Recurse -Force $script:TestTrayData -ErrorAction SilentlyContinue
}
