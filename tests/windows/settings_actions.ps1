param(
    [Parameter(Mandatory)][int]$AppId,
    [Parameter(Mandatory)][ValidateSet('Tray','Edit','Invalid','Read','HighQuality','Other')][string]$Action,
    [string]$Folder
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

function Invoke-Control($Element) {
    $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Find-Settings {
    Wait-Element {
        $byProcess = Condition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty) $AppId
        foreach ($candidate in $root.FindAll($children, $byProcess)) {
            if ($candidate.Current.Name -eq 'InferShot Settings' -and -not $candidate.Current.IsOffscreen) {
                return $candidate
            }
        }
    } 'visible Settings window'
}

if ($Action -eq 'Tray') {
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
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("shell32.dll")] public static extern int Shell_NotifyIconGetRect(ref IconId id, out Rect rect);
}
'@
    [void][SettingsMouse]::SetProcessDpiAwarenessContext([IntPtr](-4))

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
    } 'InferShot tray Settings command'
    Start-Sleep -Milliseconds 120
    $bounds = New-Object SettingsMouse+Rect
    if (-not [SettingsMouse]::GetWindowRect($menuHandle, [ref]$bounds)) { throw 'Unable to locate the tray menu.' }
    Click-At (($bounds.Left + $bounds.Right) / 2) ($bounds.Top + ($bounds.Bottom - $bounds.Top) / 4)
    [void](Find-Settings)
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

switch ($Action) {
    'Edit' {
        Page 'Capture'
        Set-Value 'ScreenshotFolder' $Folder
        Format 'JPEG'
        Set-Value 'Quality' '24'
        Page 'Hotkeys'
        Set-Value 'Hotkey_rectangle' 'Ctrl+Alt+PrintScreen'
        Set-Value 'Hotkey_screenshot_manager' 'Ctrl+Shift+PrintScreen'
        Set-Value 'Hotkey_save' 'F8'
        Page 'Appearance'
        Set-Value 'AnnotationFont' 'Arial'
        Set-Value 'FontSize' '36'
        Set-Value 'Colors' '#24e088, #ee5588'
        Page 'Toolbar icons'
        (By-Id 'Tool_freehand').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
        Apply-Changes 'Applied'
    }
    'Invalid' {
        Page 'Hotkeys'
        Set-Value 'Hotkey_screenshot_manager' 'Ctrl+Alt+PrintScreen'
        Apply-Changes '*different shortcuts*'
        Set-Value 'Hotkey_screenshot_manager' 'Ctrl+Shift+PrintScreen'
    }
    'Read' {
        Page 'Capture'
        if ((Get-Value 'ScreenshotFolder') -ne $Folder -or (Get-Value 'Quality') -ne '95') { throw 'Capture values after restart' }
        Page 'Hotkeys'
        if ((Get-Value 'Hotkey_rectangle') -ne 'Ctrl+Alt+PrintScreen' -or (Get-Value 'Hotkey_save') -ne 'F8') { throw 'Bindings after restart' }
        Page 'Appearance'
        if ((Get-Value 'AnnotationFont') -ne 'Arial' -or (Get-Value 'FontSize') -ne '36' -or (Get-Value 'Colors') -ne '#24E088, #EE5588') {
            throw 'Appearance values after restart'
        }
        Page 'Toolbar icons'
        if ((By-Id 'Tool_freehand').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off') {
            throw 'Toolbar icon setting after restart'
        }
    }
    'HighQuality' {
        Page 'Capture'
        Set-Value 'Quality' '95'
        Apply-Changes 'Applied'
    }
    'Other' {
        Page 'Hotkeys'
        if ((Get-Value 'Hotkey_rectangle') -ne 'PrintScreen') { throw 'Second profile inherited the first profile binding' }
        Page 'Appearance'
        if ((Get-Value 'AnnotationFont') -ne 'Palatino Linotype') { throw 'Second profile inherited the first profile font' }
        Page 'Capture'
        Set-Value 'ScreenshotFolder' $Folder
        Apply-Changes 'Applied'
    }
}
