param(
    [Parameter(Mandatory)][int]$AppId,
    [Parameter(Mandatory)][ValidateSet('Tray','Help','OpenStamp','OpenFolder','Edit','Invalid','Read','HighQuality','Other','StampOnly','RemoveFirstStamp','RemoveLastStamp','SymbolLimit','ImportFormats','PasteImageStamp')][string]$Action,
    [string]$Folder,
    [string]$StampPath,
    [string]$CaptureShortcut
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$root = [System.Windows.Automation.AutomationElement]::RootElement
$children = [System.Windows.Automation.TreeScope]::Children
$descendants = [System.Windows.Automation.TreeScope]::Descendants

function Condition($Property, $Value) {
    return New-Object System.Windows.Automation.PropertyCondition($Property, $Value)
}

function Wait-Element($Find, $Description) {
    $until = [datetime]::UtcNow.AddSeconds(5)
    do {
        try {
            $result = & $Find
            if ($null -ne $result) { return $result }
        } catch [System.Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 40
    } while ([datetime]::UtcNow -lt $until)
    throw "Missing $Description"
}

function Named($Parent, $Name, $Type = $null) {
    $condition = Condition ([System.Windows.Automation.AutomationElement]::NameProperty) $Name
    if ($null -ne $Type) {
        $condition = New-Object System.Windows.Automation.AndCondition(
            $condition, (Condition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty) $Type))
    }
    $Parent.FindFirst($descendants, $condition)
}

function Find-ExactStamp($Parent, $Name) {
    $condition = Condition ([System.Windows.Automation.AutomationElement]::NameProperty) $Name
    foreach ($candidate in $Parent.FindAll($descendants, $condition)) {
        if ([string]::Equals($candidate.Current.Name, $Name, [StringComparison]::Ordinal)) {
            return $candidate
        }
    }
}

function Invoke-Control($Element) {
    $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Find-Settings {
    Wait-Element {
        $byProcess = Condition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty) $AppId
        foreach ($candidate in $root.FindAll($children, $byProcess)) {
            if ($candidate.Current.Name -eq ("InferShot " + [char]0x2022 + " Settings") -and -not $candidate.Current.IsOffscreen) {
                return $candidate
            }
        }
    } 'visible Settings window'
}

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class SettingsMouse {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct IconId { public uint Size; public IntPtr Window; public uint Id; public Guid Guid; }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", EntryPoint="FindWindowW", CharSet=CharSet.Unicode)]
    public static extern IntPtr FindNamedWindow(IntPtr cls, string title);
    [DllImport("user32.dll", EntryPoint="PostMessageW")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool SetPhysicalCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr parent, int id);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr parameter, string text);
    public static void SubmitFileName(IntPtr picker, string path) {
        var combo = GetDlgItem(picker, 1148);
        if (combo == IntPtr.Zero) throw new InvalidOperationException("Could not find the native file picker filename.");
        var inner = FindWindowEx(combo, IntPtr.Zero, "ComboBox", null);
        var edit = FindWindowEx(inner == IntPtr.Zero ? combo : inner, IntPtr.Zero, "Edit", null);
        if (edit == IntPtr.Zero || SendMessage(edit, 0x000C, IntPtr.Zero, path) == IntPtr.Zero)
            throw new InvalidOperationException("Could not set the native file picker filename.");
        var submit = GetDlgItem(picker, 1);
        if (submit == IntPtr.Zero || !PostMessage(picker, 0x0111, (IntPtr)1, submit))
            throw new InvalidOperationException("Could not submit the native file picker filename.");
    }
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("shell32.dll")] public static extern int Shell_NotifyIconGetRect(ref IconId id, out Rect rect);
}
'@
[void][SettingsMouse]::SetProcessDpiAwarenessContext([IntPtr](-4))

function Choose-TrayItem([double]$Position) {

    $tray = [SettingsMouse]::FindNamedWindow([IntPtr]::Zero, 'InferShot Tray')
    [uint32]$owner = 0
    if ($tray -ne [IntPtr]::Zero) { [void][SettingsMouse]::GetWindowThreadProcessId($tray, [ref]$owner) }
    if ($owner -ne $AppId) { throw 'The test instance does not own the tray window.' }
    function Click-At($X, $Y) {
        [void][SettingsMouse]::SetPhysicalCursorPos([int]$X, [int]$Y)
        Start-Sleep -Milliseconds 100
        [SettingsMouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 45
        [SettingsMouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    }

    [void](Wait-Element {
        $id = New-Object SettingsMouse+IconId
        $id.Size = [System.Runtime.InteropServices.Marshal]::SizeOf($id)
        $id.Window = $tray
        $id.Id = 1
        $id.Guid = 'd550da51-2ef3-4268-b668-1bd28f802bb5'
        $iconBox = New-Object SettingsMouse+Rect
        $result = [SettingsMouse]::Shell_NotifyIconGetRect([ref]$id, [ref]$iconBox)
        if ($result -eq 0 -and $iconBox.Left -lt $iconBox.Right) { $true }
    } 'InferShot icon registered with Explorer')
    [void][SettingsMouse]::SetPhysicalCursorPos(920, 480)
    if (-not [SettingsMouse]::PostMessage($tray, 0x8001, [IntPtr]::Zero, [IntPtr]0x007B)) {
        throw "Could not deliver Explorer's WM_CONTEXTMENU notification to the test instance."
    }
    $menuHandle = Wait-Element {
        $handle = [SettingsMouse]::FindWindow('#32768', '')
        [uint32]$owner = 0
        if ($handle -ne [IntPtr]::Zero) { [void][SettingsMouse]::GetWindowThreadProcessId($handle, [ref]$owner) }
        if ($owner -eq $AppId -and [SettingsMouse]::IsWindowVisible($handle)) { $handle }
    } 'InferShot tray menu'
    Start-Sleep -Milliseconds 120
    $bounds = New-Object SettingsMouse+Rect
    if (-not [SettingsMouse]::GetWindowRect($menuHandle, [ref]$bounds)) { throw 'Unable to locate the tray menu.' }
    Click-At (($bounds.Left + $bounds.Right) / 2) ($bounds.Top + ($bounds.Bottom - $bounds.Top) * $Position)
}

if ($Action -eq 'Tray') {
    Choose-TrayItem (1 / 6)
    [void](Find-Settings)
    return
}

if ($Action -eq 'Help') {
    $helpTitle = "InferShot " + [char]0x2022 + " Help"
    $byProcess = Condition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty) $AppId
    function Find-HelpWindows {
        foreach ($candidate in $root.FindAll($children, $byProcess)) {
            if ($candidate.Current.Name -eq $helpTitle -and !$candidate.Current.IsOffscreen) { $candidate }
        }
    }
    Choose-TrayItem 0.5
    $help = Wait-Element { Find-HelpWindows } 'visible Help window'
    foreach ($title in @('Introduction', 'Capture and annotate', 'Screenshot Manager', 'Settings')) {
        [void](Wait-Element { Named $help $title ([System.Windows.Automation.ControlType]::Text) } $title)
    }
    if ($CaptureShortcut) {
        [void](Wait-Element {
            foreach ($item in $help.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                if ($item.Current.Name.StartsWith("Press $CaptureShortcut, then drag")) { return $item }
            }
        } 'Help shows the configured capture shortcut')
    }
    $guide = Named $help 'InferShot guide'
    $scroll = $guide.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    $scroll.SetScrollPercent(-1, 100)
    if ($scroll.Current.VerticalScrollPercent -lt 99) { throw 'Could not scroll to the end of Help.' }
    $helpHandle = $help.Current.NativeWindowHandle
    Choose-TrayItem 0.5
    [void](Wait-Element {
        $open = @(Find-HelpWindows)
        if ($open.Count -eq 1 -and $open[0].Current.NativeWindowHandle -eq $helpHandle) { $true }
    } "same Help window ($helpHandle) after reopening")
    [void][SettingsMouse]::SetForegroundWindow([IntPtr]$help.Current.NativeWindowHandle)
    [SettingsMouse]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
    [SettingsMouse]::keybd_event(0x1B, 0, 2, [UIntPtr]::Zero)
    [void](Wait-Element { if (!(Find-HelpWindows)) { $true } } 'Help closed by Escape')
    Choose-TrayItem 0.5
    $help = Wait-Element { Find-HelpWindows } 'reopened Help window'
    Invoke-Control (Named $help 'Close' ([System.Windows.Automation.ControlType]::Button))
    [void](Wait-Element { if (!(Find-HelpWindows)) { $true } } 'Help closed by its Close button')
    return
}

$window = Find-Settings
function By-Id($Id) {
    Wait-Element {
        $byId = Condition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $Id
        $window.FindFirst($descendants, $byId)
    } $Id
}

function Page($Name) {
    $tab = Wait-Element { Named $window $Name ([System.Windows.Automation.ControlType]::TabItem) } $Name
    $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Set-Value($Id, $Value) {
    (By-Id $Id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Value)
}
function Get-Value($Id) {
    (By-Id $Id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Range-Value($Id) {
    (By-Id $Id).GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
}
function Send-Keys([byte[]]$Keys) {
    foreach ($key in $Keys) {
        [SettingsMouse]::keybd_event($key, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 40
    }
    for ($i = $Keys.Count - 1; $i -ge 0; $i--) {
        [SettingsMouse]::keybd_event($Keys[$i], 0, 2, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 40
    }
}
function Record-Hotkey($Id, [byte[]]$Keys) {
    [void][SettingsMouse]::SetForegroundWindow([IntPtr]$window.Current.NativeWindowHandle)
    $gear = By-Id "ChangeHotkey_$Id"
    $gear.SetFocus()
    Invoke-Control $gear
    [void](Wait-Element {
        if ((By-Id "Hotkey_$Id").Current.Name -like 'Press a shortcut*') { $true }
    } "hotkey recorder $Id")
    Send-Keys $Keys
}
function Hover-Control($Element) {
    $rect = $Element.Current.BoundingRectangle
    [void][SettingsMouse]::SetPhysicalCursorPos([int]($rect.X + $rect.Width / 2), [int]($rect.Y + $rect.Height / 2))
    Start-Sleep -Milliseconds 110
}
function Move-Control($Source, $Destination) {
    Hover-Control $Source
    [SettingsMouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    try { Hover-Control $Destination } finally {
        [SettingsMouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    }
}
function Find-Dialog($Name) {
    Wait-Element {
        $byProcess = Condition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty) $AppId
        foreach ($candidate in $root.FindAll($children, $byProcess)) {
            if ($candidate.Current.Name -eq $Name) { return $candidate }
            $dialog = Named $candidate $Name ([System.Windows.Automation.ControlType]::Window)
            if ($dialog) { return $dialog }
        }
    } $Name
}
function Open-StampDialog {
    Invoke-Control (By-Id 'AddCustomStamp')
    Find-Dialog ("InferShot " + [char]0x2022 + " Custom Stamp")
}
function Submit-StampImage($Path) {
    $dialog = Open-StampDialog
    Invoke-Control (Named $dialog 'Import image')
    $chooser = Find-Dialog 'Import image'
    $stampFile = (Resolve-Path -LiteralPath $Path).ProviderPath
    [SettingsMouse]::SubmitFileName([IntPtr]$chooser.Current.NativeWindowHandle, $stampFile)
    $dialog
}
function Import-StampImage($Path, $Name) {
    [void](Submit-StampImage $Path)
    [void](Wait-Element { Named $window $Name } $Name)
}
function Format($Name) {
    $option = Wait-Element { Named $window $Name ([System.Windows.Automation.ControlType]::RadioButton) } $Name
    $option.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Apply-Changes($Expected) {
    Invoke-Control (By-Id 'ApplyButton')
    [void](Wait-Element {
        $line = (By-Id 'Status').Current.Name
        if ($line -like $Expected) { $line }
    } "status $Expected")
}

function Remove-StampDraft($Name) {
    Page 'Toolbar icons'
    $stamp = Wait-Element { Named $window $Name } $Name
    [void][SettingsMouse]::SetForegroundWindow([IntPtr]$window.Current.NativeWindowHandle)
    $stamp.SetFocus()
    Send-Keys @(0x2E)
    [void](Wait-Element { if (!(Named $window $Name)) { $true } } 'stamp removed from draft')
    if (!(Test-Path -LiteralPath $StampPath -PathType Leaf)) { throw 'Stamp file removed before Apply.' }
}

switch ($Action) {
    'OpenStamp' {
        Page 'Toolbar icons'
        [void](Open-StampDialog)
    }
    'OpenFolder' {
        Page 'Capture'
        Invoke-Control (Named $window 'Browse for screenshot folder')
        [void](Find-Dialog 'Choose screenshot folder')
    }
    'PasteImageStamp' {
        Add-Type -AssemblyName PresentationCore
        Page 'Toolbar icons'
        $dialog = Open-StampDialog
        $symbol = Named $dialog 'Stamp symbol'
        $symbolBounds = $symbol.Current.BoundingRectangle
        $confirmBounds = (Named $dialog 'Add stamp').Current.BoundingRectangle
        $importBounds = (Named $dialog 'Import image').Current.BoundingRectangle
        $dialogBounds = $dialog.Current.BoundingRectangle
        $checkGap = $confirmBounds.Left - $symbolBounds.Right
        $groupGap = $importBounds.Left - $confirmBounds.Right
        $left = $symbolBounds.Left - $dialogBounds.Left
        $right = $dialogBounds.Right - $importBounds.Right
        if ((Named $dialog 'Symbol') -or $checkGap -le 0 -or $checkGap -ge $groupGap / 3 -or
            [Math]::Abs($left - $right) -gt 2 -or [Math]::Abs($left - $groupGap) -gt $symbolBounds.Width / 4 -or
            $importBounds.Top -ge $symbolBounds.Bottom -or $importBounds.Bottom -le $symbolBounds.Top) {
            throw "Expected Apply next to the field and equal group spacing. Measured field/left/middle/right: $checkGap/$left/$groupGap/$right."
        }
        $readSymbol = $symbol.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $prior = [System.Windows.Clipboard]::GetDataObject()
        $sequence = $null
        $image = [IO.MemoryStream]::new([IO.File]::ReadAllBytes($StampPath))
        try {
            [System.Windows.Clipboard]::SetText('AB')
            $sequence = [SettingsMouse]::GetClipboardSequenceNumber()
            [void][SettingsMouse]::SetForegroundWindow([IntPtr]$dialog.Current.NativeWindowHandle)
            $symbol.SetFocus()
            Send-Keys @(0x11, 0x56)
            if ($readSymbol.Current.Value -cne 'A') { throw 'Plain text must still paste as a symbol.' }
            $data = [System.Windows.DataObject]::new()
            $data.SetData('PNG', $image, $false)
            $data.SetText('?')
            [System.Windows.Clipboard]::SetDataObject($data, $true)
            $sequence = [SettingsMouse]::GetClipboardSequenceNumber()
            Send-Keys @(0x11, 0x56)
            [void](Wait-Element { Named $window 'Pasted image' } 'pasted image stamp')
            $sampleSequences = @(
                [string][char]0x2764 + [char]0xFE0F
                [string][char]0x26A1
                [string][char]0x26A1 + [char]0xFE0F
                [char]::ConvertFromUtf32(0x1F469) + [char]::ConvertFromUtf32(0x1F3FD) +
                    [char]0x200D + [char]::ConvertFromUtf32(0x1F4BB)
                [char]::ConvertFromUtf32(0x1F1FA) + [char]::ConvertFromUtf32(0x1F1E6)
            )
            foreach ($emoji in $sampleSequences) {
                $dialog = Open-StampDialog
                [System.Windows.Clipboard]::SetText($emoji)
                $sequence = [SettingsMouse]::GetClipboardSequenceNumber()
                [void][SettingsMouse]::SetForegroundWindow([IntPtr]$dialog.Current.NativeWindowHandle)
                (Named $dialog 'Stamp symbol').SetFocus()
                Send-Keys @(0x11, 0x56)
                if (Find-ExactStamp $window ("Emoji " + $emoji)) { throw 'Emoji appeared in the toolbar before confirmation.' }
                $emojiField = (Named $dialog 'Stamp symbol').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
                if (![string]::Equals($emojiField.Current.Value, $emoji, [StringComparison]::Ordinal)) {
                    throw 'Emoji should stay in the stamp dialog until confirmed.'
                }
                $preview = Named $dialog 'Emoji preview'
                $fieldBounds = (Named $dialog 'Stamp symbol').Current.BoundingRectangle
                if (!$preview -or $preview.Current.IsOffscreen -or !$fieldBounds.Contains($preview.Current.BoundingRectangle)) {
                    throw 'Emoji preview is missing from inside the symbol field.'
                }
                Invoke-Control (Named $dialog 'Add stamp')
                [void](Wait-Element { Find-ExactStamp $window ("Emoji " + $emoji) } 'pasted emoji stamp')
            }
            Apply-Changes 'Applied'
        } finally {
            if ($null -ne $sequence -and [SettingsMouse]::GetClipboardSequenceNumber() -eq $sequence) {
                if ($null -eq $prior) { [System.Windows.Clipboard]::Clear() }
                else { [System.Windows.Clipboard]::SetDataObject($prior, $true) }
            }
            $image.Dispose()
        }
    }
    'ImportFormats' {
        Page 'Toolbar icons'
        $vector = Submit-StampImage (Join-Path $Folder 'vector.svg')
        [void](Wait-Element {
            Named $vector 'SVG stamps are unavailable. Export the image as PNG and try again.'
        } 'visible SVG rejection')
        $vector.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        foreach ($image in Get-ChildItem -LiteralPath $Folder -File | Where-Object Extension -ne '.svg') {
            Import-StampImage $image.FullName ("Stamp " + $image.BaseName)
        }
        Apply-Changes 'Applied'
    }
    'SymbolLimit' {
        Page 'Toolbar icons'
        $dialog = Open-StampDialog
        $field = Named $dialog 'Stamp symbol'
        $value = $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $value.SetValue('AB')
        if ($value.Current.Value -cne 'A') { throw 'Multiple symbols remained in the field.' }
        $field.SetFocus()
        Send-Keys @(0x23)
        Send-Keys @(0x42)
        if ($value.Current.Value -cne 'A') { throw 'Typing added a second symbol.' }
        $emoji = [char]::ConvertFromUtf32(0x1F469) + [char]0x200D + [char]::ConvertFromUtf32(0x1F4BB)
        $value.SetValue($emoji + 'A')
        if ($value.Current.Value -cne $emoji) { throw 'The composed emoji was not kept intact.' }
        $value.SetValue('')
        if ((Named $dialog 'Add stamp').Current.IsEnabled) { throw 'Empty symbol can be added.' }
        $dialog.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    }
    'RemoveFirstStamp' {
        Remove-StampDraft 'Stamp first'
        Apply-Changes 'Applied'
    }
    'RemoveLastStamp' {
        Remove-StampDraft 'Stamp second'
        Page 'Capture'
        $previousFolder = (By-Id 'ScreenshotFolder').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        Set-Value 'ScreenshotFolder' $StampPath
        Apply-Changes 'The screenshot path points to a file.'
        if (!(Test-Path -LiteralPath $StampPath -PathType Leaf)) { throw 'Failed Apply removed a stamp file.' }
        Set-Value 'ScreenshotFolder' $previousFolder
        Apply-Changes 'Applied'
    }
    'StampOnly' {
        [void](By-Id 'ScreenshotFolder')
        Page 'Toolbar icons'
        $plusBefore = (By-Id 'AddCustomStamp').Current.BoundingRectangle
        $lastBefore = (By-Id 'Tool_erase').Current.BoundingRectangle
        if ($plusBefore.Left -lt $lastBefore.Right -or $plusBefore.Top -ne $lastBefore.Top) {
            throw 'Add stamp must immediately follow the toolbar icons on the same row.'
        }
        $color = (Named $window 'Palette color #22C55E').Current.BoundingRectangle
        $picker = (Named $window 'Add color').Current.BoundingRectangle
        if ($picker.Left -lt $color.Right -or $picker.Left - $color.Right -gt 14) {
            throw 'Add color must sit next to the final swatch.'
        }
        $toolbarWidth = $window.Current.BoundingRectangle.Width
        Import-StampImage $StampPath 'Stamp fixture badge'
        $plusAfter = (By-Id 'AddCustomStamp').Current.BoundingRectangle
        $lastAfter = (By-Id 'Tool_erase').Current.BoundingRectangle
        if ($plusAfter.Left -lt $lastAfter.Right -or $plusAfter.Top -ne $lastAfter.Top -or
            $window.Current.BoundingRectangle.Width -le $toolbarWidth) {
            throw "Adding a stamp must extend the toolbar row and grow Settings ($toolbarWidth -> $($window.Current.BoundingRectangle.Width), add $plusAfter, last icon $lastAfter)."
        }
        $wide = $window.Current.BoundingRectangle.Width
        Apply-Changes 'Applied'
        $regularWidth = $null
        foreach ($name in 'Capture', 'Hotkeys', 'Appearance') {
            Page $name
            $width = Wait-Element {
                $current = $window.Current.BoundingRectangle.Width
                if ($current -lt $wide -and ($null -eq $regularWidth -or [Math]::Abs($current - $regularWidth) -le 1)) { $current }
            } "$name at the compact Settings width"
            $regularWidth = $width
            foreach ($tabName in 'Capture', 'Hotkeys', 'Appearance', 'Toolbar icons') {
                if ((Named $window $tabName ([System.Windows.Automation.ControlType]::TabItem)).Current.IsOffscreen) {
                    throw "$tabName is hidden on the $name page."
                }
            }
        }
    }
    'Edit' {
        Page 'Capture'
        Set-Value 'ScreenshotFolder' $Folder
        Format 'JPEG'
        (Range-Value 'Quality').SetValue(24)
        Page 'Hotkeys'
        Record-Hotkey 'rectangle' @(0x11, 0x12, 0x2C)
        Record-Hotkey 'screenshot_manager' @(0x11, 0x10, 0x2C)
        Record-Hotkey 'save' @(0x77)
        Invoke-Control (By-Id 'ChangeHotkey_line_finish')
        [void](Wait-Element {
            if ((By-Id 'Hotkey_line_finish').Current.Name -like 'Click a mouse button*') { $true }
        } 'mouse binding recorder')
        Hover-Control (By-Id 'Hotkey_line_finish')
        [SettingsMouse]::keybd_event(0x10, 0, 0, [UIntPtr]::Zero)
        [SettingsMouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
        [SettingsMouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
        [SettingsMouse]::keybd_event(0x10, 0, 2, [UIntPtr]::Zero)
        Page 'Appearance'
        Set-Value 'AnnotationFont' 'Arial'
        (Range-Value 'FontSize').SetValue(36)
        Page 'Toolbar icons'
        Invoke-Control (By-Id 'Tool_freehand')
        Hover-Control (Named $window 'Palette color #123456')
        [SettingsMouse]::mouse_event(8, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 45
        [SettingsMouse]::mouse_event(16, 0, 0, 0, [UIntPtr]::Zero)
        Move-Control (Named $window 'Palette color #24E088') (Named $window 'Palette color #EE5588')
        Move-Control (By-Id 'Tool_arrow') (By-Id 'Tool_line')
        $dialog = Open-StampDialog
        $field = Named $dialog 'Stamp symbol'
        $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue([string][char]0x25C6)
        Invoke-Control (Named $dialog 'Add stamp')
        [void](Wait-Element { Named $window ('Stamp ' + [char]0x25C6) } 'symbol tool')
        Import-StampImage $StampPath 'Stamp fixture badge'
        Apply-Changes 'Applied'
    }
    'Invalid' {
        Page 'Hotkeys'
        Record-Hotkey 'screenshot_manager' @(0x11, 0x12, 0x2C)
        [void](Wait-Element {
            if ((By-Id 'Status').Current.Name -eq 'Ctrl + Alt + PrintScreen is already used by Region capture.') { $true }
        } 'duplicate manager shortcut feedback')
        if ((By-Id 'Hotkey_screenshot_manager').Current.Name -ne 'Ctrl + Shift + PrintScreen') { throw 'Duplicate replaced the manager shortcut.' }
        [void](Wait-Element { if (!(By-Id 'Status').Current.Name) { $true } } 'duplicate feedback fades out')
        Record-Hotkey 'save' @(0x11, 0x12, 0x2C)
        [void](Wait-Element {
            if ((By-Id 'Status').Current.Name -eq 'Ctrl + Alt + PrintScreen is already used by Region capture.') { $true }
        } 'duplicate save shortcut feedback')
        if ((By-Id 'Hotkey_save').Current.Name -ne 'F8') { throw 'Duplicate replaced the save shortcut.' }
        Record-Hotkey 'save' @(0x78)
        [void](Wait-Element { if (!(By-Id 'Status').Current.Name) { $true } } 'resolved save conflict clears before Apply')
        Record-Hotkey 'save' @(0x77)
        Record-Hotkey 'save' @(0x70)
        [void](Wait-Element {
            if ((By-Id 'Status').Current.Name -eq 'F1 is already used by Help.') { $true }
        } 'reserved Help shortcut feedback')
    }
    'Read' {
        Page 'Capture'
        if ((Get-Value 'ScreenshotFolder') -ne $Folder -or (Range-Value 'Quality').Current.Value -ne 95) { throw 'Capture values after restart' }
        Page 'Hotkeys'
        if ((By-Id 'Hotkey_rectangle').Current.Name -ne 'Ctrl + Alt + PrintScreen' -or
            (By-Id 'Hotkey_save').Current.Name -ne 'F8' -or
            (By-Id 'Hotkey_line_finish').Current.Name -ne 'Shift + LMB') { throw 'Bindings after restart' }
        Page 'Appearance'
        if ((Get-Value 'AnnotationFont') -ne 'Arial' -or (Range-Value 'FontSize').Current.Value -ne 36) {
            throw 'Appearance values after restart'
        }
        Page 'Toolbar icons'
        if ((By-Id 'Tool_freehand').Current.ItemStatus -ne 'Off') {
            throw 'Toolbar icon setting after restart'
        }
        if ((By-Id 'Tool_arrow').Current.BoundingRectangle.X -ge (By-Id 'Tool_line').Current.BoundingRectangle.X) {
            throw 'Toolbar icon order after restart'
        }
        if (-not (Named $window ('Stamp ' + [char]0x25C6))) { throw 'Missing custom stamp after restart' }
        if (-not (Named $window 'Stamp fixture badge')) { throw 'Missing PNG stamp after restart' }
        if (Named $window 'Palette color #123456') { throw 'Removed palette square returned' }
        if ((Named $window 'Palette color #24E088').Current.BoundingRectangle.X -ge
            (Named $window 'Palette color #EE5588').Current.BoundingRectangle.X) { throw 'Palette order after restart' }
        if ((By-Id 'Tool_erase').Current.Name -ne 'Clear annotations') { throw 'Missing Clear annotations action' }
    }
    'HighQuality' {
        Page 'Capture'
        (Range-Value 'Quality').SetValue(95)
        Apply-Changes 'Applied'
    }
    'Other' {
        Page 'Hotkeys'
        if ((By-Id 'Hotkey_rectangle').Current.Name -ne 'PrintScreen') { throw 'Second profile inherited the first profile binding' }
        Page 'Appearance'
        if ((Get-Value 'AnnotationFont') -ne 'Palatino Linotype') { throw 'Second profile inherited the first profile font' }
        Page 'Capture'
        Set-Value 'ScreenshotFolder' $Folder
        Apply-Changes 'Applied'
    }
}
