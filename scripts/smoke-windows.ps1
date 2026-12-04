[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackagePath,
    [string] $EvidenceDirectory = (Join-Path $PSScriptRoot '../artifacts/windows-smoke'),
    [string] $ScriptCommit = '',
    [string] $ExpectedPackageCommit = '',
    [string] $PackageRunId = '',
    [switch] $CheckBackdrop
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'This smoke test requires a Windows desktop session.'
}
if (![Environment]::UserInteractive) {
    throw 'This smoke test requires an interactive Windows desktop session.'
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Drawing
Add-Type -ReferencedAssemblies UIAutomationClient, UIAutomationTypes, WindowsBase -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;
public static class SmokeWindow {
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendSettingChange(
        IntPtr window, uint message, IntPtr wParam, string text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(
        IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    public static Task InvokeAsync(AutomationElement element) {
        return Task.Run(() => {
            ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        });
    }
    public static void NotifyThemeChanged() {
        IntPtr result;
        SendSettingChange(new IntPtr(0xffff), 0x001a, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 2000, out result);
    }
}
'@
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class SmokeChooser {
    public sealed class ControlInfo {
        public long WindowHandle;
        public long ParentHandle;
        public int Id;
        public uint ProcessId;
        public string ClassName;
        public bool Enabled;
        public bool Visible;
    }
    private delegate bool EnumWindowProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(
        IntPtr parent, EnumWindowProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(
        IntPtr window, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SendText(
        IntPtr window, uint message, IntPtr wParam, string text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr ReadText(
        IntPtr window, uint message, IntPtr wParam, StringBuilder text, uint flags, uint timeout, out IntPtr result);
    private static ControlInfo Describe(IntPtr window) {
        var className = new StringBuilder(256);
        GetClassName(window, className, className.Capacity);
        uint processId;
        GetWindowThreadProcessId(window, out processId);
        return new ControlInfo {
            WindowHandle = window.ToInt64(), ParentHandle = GetParent(window).ToInt64(),
            Id = GetDlgCtrlID(window), ProcessId = processId, ClassName = className.ToString(),
            Enabled = IsWindowEnabled(window), Visible = IsWindowVisible(window)
        };
    }
    public static ControlInfo[] GetControls(IntPtr parent) {
        var controls = new List<ControlInfo> { Describe(parent) };
        EnumChildWindows(parent, (window, parameter) => {
            controls.Add(Describe(window));
            return true;
        }, IntPtr.Zero);
        return controls.ToArray();
    }
    public static void SetText(IntPtr window, string text) {
        IntPtr result;
        // WM_SETTEXT, with SMTO_ABORTIFHUNG and a bounded wait.
        if (SendText(window, 0x000C, IntPtr.Zero, text, 0x0002, 5000, out result) == IntPtr.Zero ||
            result == IntPtr.Zero) {
            throw new InvalidOperationException("The native filename edit rejected WM_SETTEXT.");
        }
    }
    public static string GetText(IntPtr window) {
        var text = new StringBuilder(32768);
        IntPtr result;
        // WM_GETTEXT also works for an edit control in another process.
        if (ReadText(window, 0x000D, new IntPtr(text.Capacity), text, 0x0002, 5000, out result) == IntPtr.Zero) {
            throw new InvalidOperationException("Cannot read the native filename edit.");
        }
        return text.ToString();
    }
}
'@
[SmokeWindow]::SetProcessDPIAware() | Out-Null

$EvidenceDirectory = [IO.Path]::GetFullPath($EvidenceDirectory)
New-Item -ItemType Directory -Path $EvidenceDirectory -Force | Out-Null
$work = Join-Path $EvidenceDirectory ('.work-' + [Guid]::NewGuid().ToString('N'))
$report = [ordered]@{
    startedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    script = $PSCommandPath
    arguments = [ordered]@{
        PackagePath = [IO.Path]::GetFullPath($PackagePath)
        EvidenceDirectory = $EvidenceDirectory
        ScriptCommit = $ScriptCommit
        ExpectedPackageCommit = $ExpectedPackageCommit
        PackageRunId = $PackageRunId
    }
    package = [IO.Path]::GetFileName($PackagePath)
    provenance = [ordered]@{
        scriptCommit = $ScriptCommit
        scriptSha256 = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant()
        packageCommit = $null
        expectedPackageCommit = $ExpectedPackageCommit
        packageRunId = $PackageRunId
        packageSha256 = (Get-FileHash -LiteralPath $PackagePath -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    status = 'running'
    exitCode = $null
    checks = [Collections.Generic.List[object]]::new()
    processes = [Collections.Generic.List[object]]::new()
    nativeDialogs = [Collections.Generic.List[object]]::new()
    backdropStatus = 'not-run'
    backdropChecks = [Collections.Generic.List[object]]::new()
}
$script:application = $null
$script:automation = $null
$script:dialog = $null
$script:explorer = $null
$script:explorerCreated = $false
$script:themeSnapshot = $null
$failed = $false

function Wait-For {
    param([scriptblock] $Condition, [string] $Description, [int] $Seconds = 20, [switch] $IgnoreApplicationExit)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (& $Condition) { return }
        if (!$IgnoreApplicationExit -and $script:application -and $script:application.HasExited) {
            throw "Application exited while waiting for $Description (exit $($script:application.ExitCode))."
        }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt $Seconds)
    throw "Timed out waiting for $Description."
}

function Get-Control {
    param([string] $Id, $Root = $script:automation)
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $Root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Get-ReadyControl {
    param([string] $Id, $Root = $script:automation)
    Wait-For { $control = Get-Control $Id -Root $Root; $control -and $control.Current.IsEnabled } "enabled control $Id"
    Get-Control $Id -Root $Root
}

function Invoke-Control {
    param([string] $Id)
    $control = Get-ReadyControl $Id
    $pattern = $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
    ([Windows.Automation.InvokePattern]$pattern).Invoke()
}

function Set-Text {
    param([string] $Id, [string] $Text)
    $control = Get-ReadyControl $Id
    $pattern = $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    ([Windows.Automation.ValuePattern]$pattern).SetValue($Text)
}

function Get-Text {
    param([string] $Id)
    $control = Get-Control $Id
    if ($control) { $control.Current.Name } else { '' }
}

function Get-EntryCount {
    $list = Get-Control 'EntryList'
    if (!$list) { return 0 }
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,
        [Windows.Automation.ControlType]::ListItem)
    $list.FindAll([Windows.Automation.TreeScope]::Descendants, $condition).Count
}

function Set-ReviewTheme {
    param([bool] $Dark)
    # Personal desktops keep their current preference. Theme changes are restricted to disposable CI.
    if ($env:NO_TEST_DISPOSABLE_DESKTOP -ne '1') { return $false }
    $path = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
    if ($null -eq $script:themeSnapshot) {
        $keyExisted = Test-Path -LiteralPath $path
        $value = if ($keyExisted) { (Get-Item -LiteralPath $path).GetValue('AppsUseLightTheme', $null) } else { $null }
        $script:themeSnapshot = [ordered]@{
            keyExisted = $keyExisted
            valueExisted = $null -ne $value
            value = $value
        }
        $report.theme = [ordered]@{ original = $script:themeSnapshot; restored = $false }
    }
    if (!(Test-Path -LiteralPath $path)) { New-Item -Path $path -Force | Out-Null }
    New-ItemProperty -LiteralPath $path -Name 'AppsUseLightTheme' -PropertyType DWord `
        -Value $(if ($Dark) { 0 } else { 1 }) -Force | Out-Null
    [SmokeWindow]::NotifyThemeChanged()
    $report.theme.current = if ($Dark) { 'dark' } else { 'light' }
    return $true
}

function Restore-ReviewTheme {
    if ($null -eq $script:themeSnapshot) { return }
    $path = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
    if ($script:themeSnapshot.valueExisted) {
        New-ItemProperty -LiteralPath $path -Name 'AppsUseLightTheme' -PropertyType DWord `
            -Value $script:themeSnapshot.value -Force | Out-Null
    }
    else {
        Remove-ItemProperty -LiteralPath $path -Name 'AppsUseLightTheme'
        $key = Get-Item -LiteralPath $path
        if (!$script:themeSnapshot.keyExisted -and $key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0) {
            Remove-Item -LiteralPath $path
        }
    }
    [SmokeWindow]::NotifyThemeChanged()
    $report.theme.restored = $true
}

function Select-ReviewEntry {
    param([string] $SelectedName, [string] $HoveredName, [string] $Screenshot)
    $list = Get-Control 'EntryList'
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,
        [Windows.Automation.ControlType]::ListItem)
    $items = $list.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
    $selected = $null
    $hovered = $null
    foreach ($item in $items) {
        foreach ($name in @($SelectedName, $HoveredName)) {
            $nameCondition = [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::NameProperty, $name)
            if ($item.Current.Name -eq $name -or
                $null -ne $item.FindFirst([Windows.Automation.TreeScope]::Descendants, $nameCondition)) {
                if ($name -eq $SelectedName) { $selected = $item } else { $hovered = $item }
            }
        }
    }
    if (!$selected -or !$hovered) { throw 'The Unicode review entries are not present in the native list.' }
    $pattern = [Windows.Automation.SelectionItemPattern]$selected.GetCurrentPattern(
        [Windows.Automation.SelectionItemPattern]::Pattern)
    $pattern.Select()
    Get-ReadyControl 'ExtractSelectedButton' | Out-Null
    $bounds = $hovered.Current.BoundingRectangle
    [SmokeWindow]::SetForegroundWindow($script:application.MainWindowHandle) | Out-Null
    [SmokeWindow]::SetCursorPos([int]($bounds.X + $bounds.Width / 2), [int]($bounds.Y + $bounds.Height / 2)) | Out-Null
    Save-Window $Screenshot
    Record-Check "Native list exposes selected Chinese and hovered accented entries: $Screenshot"
}

function Save-RoundedControls {
    param([string] $Theme)
    $headerBounds = (Get-Control 'SortNameButton').Current.BoundingRectangle
    [SmokeWindow]::SetCursorPos([int]($headerBounds.X + $headerBounds.Width / 2),
        [int]($headerBounds.Y + $headerBounds.Height / 2)) | Out-Null
    Start-Sleep -Milliseconds 150
    Save-Window "rounded-header-$Theme"

    $rowCondition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,
        [Windows.Automation.ControlType]::ListItem)
    $selectedRows = @(
        foreach ($row in (Get-Control 'EntryList').FindAll(
            [Windows.Automation.TreeScope]::Descendants, $rowCondition)) {
            $selection = $null
            if ($row.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selection) -and
                $selection.Current.IsSelected) { $row }
        }
    )
    if ($selectedRows.Count -ne 1) { throw 'The context-menu capture needs the selected review entry.' }
    $rowBounds = $selectedRows[0].Current.BoundingRectangle
    $point = [ClearWindowGeometryProbe+Point]::new()
    $point.X = [int]($rowBounds.X + $rowBounds.Width / 2)
    $point.Y = [int]($rowBounds.Y + $rowBounds.Height / 2)
    [ClearWindowGeometryProbe]::Click($point, $true)
    Start-Sleep -Milliseconds 250
    Save-Window "rounded-context-menu-$Theme"
    # Dismiss with a real click in the header; its sorting action does not change the selected files.
    $point.X = [int]($headerBounds.X + $headerBounds.Width / 2)
    $point.Y = [int]($headerBounds.Y + $headerBounds.Height / 2)
    [ClearWindowGeometryProbe]::Click($point, $false)

    $openBounds = (Get-ReadyControl 'OpenButton').Current.BoundingRectangle
    [SmokeWindow]::SetCursorPos([int]($openBounds.X + $openBounds.Width / 2),
        [int]($openBounds.Y + $openBounds.Height / 2)) | Out-Null
    Start-Sleep -Milliseconds 800
    Save-Window "rounded-open-tooltip-$Theme"
    [SmokeWindow]::SetCursorPos([int]$headerBounds.X, [int]$headerBounds.Y) | Out-Null
}

function Test-ArchiveScrollbarInput {
    $scrollCondition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,
        [Windows.Automation.ControlType]::ScrollBar)
    foreach ($size in @(
        @{ name = 'normal'; width = 900; height = 600 },
        @{ name = 'small'; width = 480; height = 380 }
    )) {
        [SmokeWindow]::SetWindowPos($script:application.MainWindowHandle, [IntPtr]::Zero,
            40, 40, $size.width, $size.height, 0) | Out-Null
        Start-Sleep -Milliseconds 250
        $script:reviewScrollbar = $null
        Wait-For {
            $list = Get-Control 'EntryList'
            $bars = @($list.FindAll([Windows.Automation.TreeScope]::Descendants, $scrollCondition) |
                Where-Object {
                    -not $_.Current.IsOffscreen -and
                    $_.Current.BoundingRectangle.Height -gt $_.Current.BoundingRectangle.Width
                })
            if ($bars.Count -ne 1) { return $false }
            $script:reviewScrollbar = $bars[0]
            return $true
        } 'the archive vertical scrollbar'
        Save-Window "scrollbar-$($size.name)"
        Test-NativeScrollbarInput -ApplicationProcess $script:application `
            -Scrollbar $script:reviewScrollbar -EvidenceDirectory $EvidenceDirectory `
            -Name "scrollbar-$($size.name)-input" | Out-Null
    }
    Record-Check 'At normal and minimum window sizes the full scrollbar takes input and a real edge click scrolls without resizing the window'
}

function Save-Window {
    param([string] $Name, [IntPtr] $WindowHandle = [IntPtr]::Zero)
    if ($WindowHandle -eq [IntPtr]::Zero) { $WindowHandle = $script:application.MainWindowHandle }
    $rect = [SmokeWindow+Rect]::new()
    if (![SmokeWindow]::GetWindowRect($WindowHandle, [ref]$rect)) {
        throw 'Cannot read application window bounds.'
    }
    [SmokeWindow]::SetForegroundWindow($WindowHandle) | Out-Null
    Start-Sleep -Milliseconds 250
    $bitmap = [Drawing.Bitmap]::new(($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $EvidenceDirectory "$Name.png"), [Drawing.Imaging.ImageFormat]::Png)
        Save-WindowGeometry -WindowHandle $WindowHandle -Path (Join-Path $EvidenceDirectory "$Name-window.json")
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Record-Check {
    param([string] $Name)
    $report.checks.Add([ordered]@{ name = $Name; passed = $true; timeUtc = [DateTimeOffset]::UtcNow.ToString('o') })
    Write-Host "PASS: $Name"
}

function Test-SamePath {
    param([string] $Left, [string] $Right)
    if (!$Left -or !$Right) { return $false }
    $leftPath = [IO.Path]::GetFullPath($Left).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $rightPath = [IO.Path]::GetFullPath($Right).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    [StringComparer]::OrdinalIgnoreCase.Equals($leftPath, $rightPath)
}

function Confirm-PackageProvenance {
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $work 'app/NoZip.dll')).ProductVersion
    $report.provenance.packageProductVersion = $version
    if ($version -match '\+([0-9a-f]{40})(?:\.|$)') { $report.provenance.packageCommit = $Matches[1] }
    if ($ExpectedPackageCommit -and $report.provenance.packageCommit -ne $ExpectedPackageCommit) {
        throw "Package commit does not match source run: expected $ExpectedPackageCommit, found $version."
    }
    $manifestPath = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($PackagePath))) 'package.json'
    if (Test-Path -LiteralPath $manifestPath) {
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        if ($manifest.sha256 -ne $report.provenance.packageSha256 -or $manifest.package -ne $report.package) {
            throw 'Package bytes do not match the downloaded package manifest.'
        }
    }
    Record-Check 'Package hash and embedded commit match the tested source'
}

function Get-NativeChooserControls {
    param([object[]] $Controls, [int] $ApplicationProcessId)
    $byHandle = @{}
    foreach ($control in $Controls) { $byHandle[[long]$control.WindowHandle] = $control }
    $fields = @(
        foreach ($control in $Controls) {
            if ($control.ClassName -ne 'Edit' -or !$control.Enabled -or !$control.Visible -or
                $control.ProcessId -ne $ApplicationProcessId) { continue }
            $ancestor = $control
            while ($ancestor) {
                # Common dialog filename controls: cmb13 (1148) and edt1 (1152).
                if ($ancestor.Id -in 1148, 1152) { $control; break }
                $ancestor = $byHandle[[long]$ancestor.ParentHandle]
            }
        }
    )
    $buttons = @($Controls | Where-Object {
        $_.Id -eq 1 -and $_.ClassName -eq 'Button' -and $_.Enabled -and $_.Visible -and
            $_.ProcessId -eq $ApplicationProcessId
    })
    if ($fields.Count -gt 1 -or $buttons.Count -gt 1) {
        throw "Ambiguous native chooser controls: $($fields.Count) filename edits, $($buttons.Count) confirm buttons."
    }
    if ($fields.Count -eq 1 -and $buttons.Count -eq 1) {
        [pscustomobject]@{ Field = $fields[0]; Accept = $buttons[0] }
    }
}

function Select-NativePath {
    param([string] $ButtonId, [string] $Path, [string] $Screenshot)
    $opening = [SmokeWindow]::InvokeAsync((Get-ReadyControl $ButtonId))
    $dialogCondition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $script:application.Id),
        [Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Window))
    Wait-For {
        if ($opening.IsFaulted) { $opening.GetAwaiter().GetResult() }
        $script:dialog = $script:automation.FindFirst([Windows.Automation.TreeScope]::Descendants, $dialogCondition)
        $script:dialog -and $script:dialog.Current.NativeWindowHandle -ne 0
    } "native dialog opened by $ButtonId"
    $handle = [IntPtr]$script:dialog.Current.NativeWindowHandle
    $dialogRecord = [ordered]@{
        button = $ButtonId
        title = $script:dialog.Current.Name
        className = $script:dialog.Current.ClassName
        processId = $script:dialog.Current.ProcessId
        windowHandle = $handle.ToInt64()
        requestedPath = $Path
        selectedPath = $null
        inputMethod = 'Native Edit WM_SETTEXT/WM_GETTEXT and Button BM_CLICK'
        nameField = $null
        acceptButton = $null
        screenshot = "$Screenshot.png"
    }
    $report.nativeDialogs.Add($dialogRecord)
    Wait-For {
        $null -ne (Get-NativeChooserControls ([SmokeChooser]::GetControls($handle)) $script:application.Id)
    } 'native filename edit and confirm button'
    Save-AutomationTree -Root $script:dialog -Name "$Screenshot-controls"
    $chooser = Get-NativeChooserControls ([SmokeChooser]::GetControls($handle)) $script:application.Id
    $dialogRecord.nameField = $chooser.Field
    $dialogRecord.acceptButton = $chooser.Accept
    $fieldHandle = [IntPtr]$chooser.Field.WindowHandle
    [SmokeChooser]::SetText($fieldHandle, $Path)
    $dialogRecord.selectedPath = [SmokeChooser]::GetText($fieldHandle)
    if ($dialogRecord.selectedPath -cne $Path) {
        throw 'The native chooser did not accept the requested path.'
    }
    Save-Window $Screenshot -WindowHandle $handle
    Wait-For { [SmokeWindow]::GetForegroundWindow() -eq $handle } 'native chooser to be foreground' -Seconds 5
    Save-NativeWindowFrame -WindowHandle $script:application.MainWindowHandle `
        -Directory $EvidenceDirectory -Name "$Screenshot-parent-inactive"
    if (![SmokeWindow]::PostMessage([IntPtr]$chooser.Accept.WindowHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'Cannot click the native chooser confirm button.'
    }
    Wait-For { ![SmokeWindow]::IsWindow($handle) } 'native chooser to close after selection'
    Wait-For { $opening.IsCompleted } 'native chooser action to finish'
    $opening.GetAwaiter().GetResult()
    $script:dialog = $null
}

function Assert-ExtractedFiles {
    param([string] $Destination)
    Wait-For {
        @($expectedFiles.Keys | Where-Object { !(Test-Path -LiteralPath (Join-Path $Destination $_) -PathType Leaf) }).Count -eq 0
    } 'all extracted fixture files'
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    Get-ReadyControl 'OpenFolderButton' | Out-Null
    $actual = @(Get-ChildItem -LiteralPath $Destination -File -Recurse)
    if ($actual.Count -ne $expectedFiles.Count) { throw 'The output contains an unexpected number of files.' }
    foreach ($entry in $expectedFiles.GetEnumerator()) {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $Destination $entry.Key))
        if ([Convert]::ToBase64String($bytes) -cne [Convert]::ToBase64String($utf8.GetBytes($entry.Value))) {
            throw "Extracted bytes differ for $($entry.Key)."
        }
    }
    $report.extractedFiles = @($actual | ForEach-Object { [ordered]@{ path = $_.FullName; bytes = $_.Length } })
}

function Close-Explorer {
    if ($script:explorer -and $script:explorerCreated) {
        $handle = [IntPtr]$script:explorer.HWND
        $script:explorer.Quit()
        Wait-For { ![SmokeWindow]::IsWindow($handle) } 'the Explorer window opened by smoke to close' -IgnoreApplicationExit
        Record-Check 'Explorer window opened by smoke was closed'
    }
    $script:explorer = $null
    $script:explorerCreated = $false
}

function Start-Application {
    param([string] $Name, [string] $ArchivePath = '')
    $options = @{
        FilePath = (Join-Path $work 'app/NoZip.exe')
        WorkingDirectory = (Join-Path $work 'app')
        PassThru = $true
        RedirectStandardOutput = (Join-Path $EvidenceDirectory "$Name.stdout.log")
        RedirectStandardError = (Join-Path $EvidenceDirectory "$Name.stderr.log")
    }
    if ($ArchivePath) { $options.ArgumentList = '"' + $ArchivePath + '"' }
    $script:application = Start-Process @options
    $report.processes.Add([ordered]@{
        id = $script:application.Id
        command = @($options.FilePath, $ArchivePath)
        exitCode = $null
    })
    # Windows PowerShell needs the handle cached before a redirected process exits.
    $null = $script:application.Handle
    $startupTimer = [Diagnostics.Stopwatch]::StartNew()
    try {
        Wait-For {
            $script:application.Refresh()
            $script:application.MainWindowHandle -ne [IntPtr]::Zero
        } 'application window' -Seconds 120
    } finally {
        $report.processes[$report.processes.Count - 1].startupSeconds = $startupTimer.Elapsed.TotalSeconds
    }
    $script:automation = [Windows.Automation.AutomationElement]::FromHandle($script:application.MainWindowHandle)
    Get-ReadyControl 'OpenButton' | Out-Null
}

function Close-Application {
    param(
        [switch] $MaximizedCorner,
        [ValidateSet('ClickEdge', 'EdgeToCenter', 'CenterToEdge')][string] $Gesture = 'ClickEdge'
    )
    if (!$script:application) { return }
    if (!$script:application.HasExited) {
        $report.processes[$report.processes.Count - 1].closeInput =
            Close-NativeAppWindow $script:application -MaximizedCorner:$MaximizedCorner `
                -Gesture $Gesture -EvidenceDirectory $EvidenceDirectory
    }
    if (!$script:application.WaitForExit(10000)) { throw 'Application did not exit cleanly within 10 seconds.' }
    $script:application.WaitForExit()
    $exitCode = $script:application.ExitCode
    $report.processes[$report.processes.Count - 1].exitCode = $exitCode
    if ($null -eq $exitCode) { throw 'Application exited, but its exit code could not be read.' }
    if ($exitCode -ne 0) { throw "Application exited with code $exitCode." }
    Record-Check 'Application closed with exit code 0'
    $script:application.Dispose()
    $script:application = $null
    $script:automation = $null
}

function Save-AutomationTree {
    param($Root = $script:automation, [string] $Name = 'automation-tree')
    if (!$Root) { return }
    $elements = $Root.FindAll(
        [Windows.Automation.TreeScope]::Subtree, [Windows.Automation.Condition]::TrueCondition)
    $items = foreach ($element in $elements) {
        [ordered]@{
            id = $element.Current.AutomationId
            name = $element.Current.Name
            type = $element.Current.ControlType.ProgrammaticName
            className = $element.Current.ClassName
            processId = $element.Current.ProcessId
            windowHandle = $element.Current.NativeWindowHandle
            patterns = @($element.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName })
            enabled = $element.Current.IsEnabled
            offscreen = $element.Current.IsOffscreen
        }
    }
    @($items) | ConvertTo-Json -Depth 4 |
        Set-Content (Join-Path $EvidenceDirectory "$Name.json") -Encoding utf8
    $nativeHandle = [IntPtr]$Root.Current.NativeWindowHandle
    if ($nativeHandle -ne [IntPtr]::Zero) {
        @([SmokeChooser]::GetControls($nativeHandle)) | ConvertTo-Json -Depth 4 |
            Set-Content (Join-Path $EvidenceDirectory "$Name-native.json") -Encoding utf8
    }
}

. (Join-Path $PSScriptRoot 'Windows-BackdropChecks.ps1')
. (Join-Path $PSScriptRoot 'Windows-IconChecks.ps1')
. (Join-Path $PSScriptRoot 'Windows-BackdropState.ps1')
. (Join-Path $PSScriptRoot 'Windows-SmokeBackdrop.ps1')
. (Join-Path $PSScriptRoot 'Windows-BackdropReference.ps1')
. (Join-Path $PSScriptRoot 'Windows-WindowGeometry.ps1')
Initialize-NativeAutomation
$backdropSettingsSnapshot = Backup-BackdropSettings 'NoZip'

try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    Expand-Archive -LiteralPath $PackagePath -DestinationPath (Join-Path $work 'app')
    Confirm-PackageProvenance
    $fixture = Join-Path $work 'fixture'
    New-Item -ItemType Directory -Path (Join-Path $fixture 'documents') -Force | Out-Null
    $utf8 = [Text.UTF8Encoding]::new($false)
    $accent = [char]0x00E9
    $unicodeName = "r${accent}sum${accent}.txt"
    $chineseName = "$([char]0x6570)$([char]0x636e).csv"
    $expectedFiles = [ordered]@{
        'readme.txt' = "Archive smoke test`n"
        'documents/notes.txt' = "Actual packaged extraction`n"
        $unicodeName = "Unicode filename and content: caf${accent}`n"
        $chineseName = "name,value`nexample,42`n"
        'manifest.json' = "{`"format`":`"review fixture`"}`n"
        'release-notes.txt' = "A small archive used to inspect real Windows font rendering.`n"
    }
    foreach ($entry in $expectedFiles.GetEnumerator()) {
        [IO.File]::WriteAllText((Join-Path $fixture $entry.Key), $entry.Value, $utf8)
    }
    $archive = Join-Path $work "sample caf${accent}.zip"
    Compress-Archive -Path (Join-Path $fixture '*') -DestinationPath $archive
    $output = Join-Path $work "Extracted files caf${accent}"
    New-Item -ItemType Directory -Path $output | Out-Null

    $reviewThemes = Set-ReviewTheme -Dark $false
    Start-Application 'empty'
    $emptyExtract = Get-Control 'ExtractAllButton'
    if ($emptyExtract -and $emptyExtract.Current.IsEnabled) { throw 'Extraction must be disabled before opening an archive.' }
    Save-Window '01-empty'
    $report['icons'] = Invoke-AppIconChecks -AutomationRoot $script:automation -AppName NoZip `
        -EvidenceDirectory (Join-Path $EvidenceDirectory 'icons') `
        -CaptureWindow {param($name) Save-Window $name}
    $report.nativeWindowFailures = [Collections.Generic.List[object]]::new()
    foreach ($windowCheck in @(
        @{ name = 'windowStates'; command = 'Test-WindowStateTransitions' },
        @{ name = 'windowDragging'; command = 'Test-NativeWindowDragging' },
        @{ name = 'windowKeyboard'; command = 'Test-NativeWindowKeyboard' },
        @{ name = 'captionActions'; command = 'Test-NativeCaptionActions' }
    )) {
        $report[$windowCheck.name] = Invoke-NativeWindowCheck -Name $windowCheck.name `
            -ApplicationProcess $script:application -Failures $report.nativeWindowFailures -Operation {
                & $windowCheck.command -ApplicationProcess $script:application -EvidenceDirectory $EvidenceDirectory `
                    -CaptureWindow { param($name) Save-Window $name }
            }
    }
    Record-Check 'Empty window exposes Open and disables extraction'
    Close-Application -MaximizedCorner

    Start-Application 'archive' $archive
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    Wait-For { (Get-EntryCount) -gt 0 } 'archive entries'
    Save-Window '02-archive'
    Record-Check 'Packaged application opened a ZIP passed on the command line'
    Close-Application -Gesture EdgeToCenter

    Start-Application 'native'
    Select-NativePath -ButtonId 'OpenButton' -Path $archive -Screenshot '03-open-dialog'
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    Wait-For { (Get-EntryCount) -gt 0 } 'archive entries selected through the native file picker'
    Save-Window '04-native-archive'
    Select-ReviewEntry -SelectedName $chineseName -HoveredName $unicodeName -Screenshot '04b-native-selection-light'
    Save-RoundedControls 'light'
    Record-Check 'Open selected the fixture ZIP through the native Windows file picker'

    Set-Text 'SearchBox' 'no-such-file-in-fixture'
    Wait-For { (Get-EntryCount) -eq 0 } 'empty search result'
    Save-Window '05-search'
    Set-Text 'SearchBox' ''
    Wait-For { (Get-EntryCount) -gt 0 } 'restored archive entries'
    Record-Check 'Search changes the visible result set and can be cleared'

    Select-NativePath -ButtonId 'BrowseButton' -Path $output -Screenshot '06-folder-dialog'
    $destinationControl = Get-Control 'DestinationBox'
    $destinationPattern = $destinationControl.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $selectedDestination = ([Windows.Automation.ValuePattern]$destinationPattern).Current.Value
    if (!(Test-SamePath $selectedDestination $output)) { throw 'Browse selected a different destination directory.' }
    $report.selectedDestination = $selectedDestination
    Save-Window '07-destination'
    Record-Check 'Browse selected the exact directory containing spaces and Unicode through the native folder picker'
    if ($CheckBackdrop) { Invoke-ArchiveBackdropComparison 'light' }
    Invoke-Control 'ExtractAllButton'
    Assert-ExtractedFiles $output
    Save-Window '08-extracted'
    $report.finalStatus = Get-Text 'StatusText'
    Record-Check 'Extract all through the UI produced the expected files and bytes'

    $shell = New-Object -ComObject Shell.Application
    $previousWindows = @($shell.Windows() | ForEach-Object { [long]$_.HWND })
    Invoke-Control 'OpenFolderButton'
    Wait-For {
        foreach ($window in $shell.Windows()) {
            try {
                if ([IO.Path]::GetFileName($window.FullName) -ieq 'explorer.exe' -and
                    (Test-SamePath $window.Document.Folder.Self.Path $output)) {
                    $script:explorer = $window
                    return $true
                }
            }
            catch { continue }
        }
        return $false
    } 'Explorer showing the exact extraction directory'
    $script:explorerCreated = $previousWindows -notcontains [long]$script:explorer.HWND
    $report.explorer = [ordered]@{
        expectedPath = $output
        actualPath = $script:explorer.Document.Folder.Self.Path
        locationUrl = $script:explorer.LocationURL
        windowHandle = [long]$script:explorer.HWND
        createdForSmoke = $script:explorerCreated
    }
    Save-Window '09-explorer' -WindowHandle ([IntPtr]$script:explorer.HWND)
    Record-Check 'Open folder launched Explorer at the exact extraction directory'
    Close-Explorer

    Invoke-Control 'NewArchiveButton'
    Get-ReadyControl 'AddFolderButton' | Out-Null
    Select-NativePath -ButtonId 'AddFolderButton' -Path $fixture -Screenshot '09b-create-folder-dialog'
    $createdArchive = Join-Path $work 'created through NoZip.zip'
    Set-Text 'SaveAsBox' $createdArchive
    Get-ReadyControl 'CreateButton' | Out-Null
    Save-Window '09c-new-archive'
    Invoke-Control 'CreateButton'
    Wait-For { Test-Path -LiteralPath $createdArchive -PathType Leaf } 'new archive to be committed'
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    Wait-For { (Get-EntryCount) -gt 0 } 'created archive to open in the same window'
    $created = [IO.Compression.ZipFile]::OpenRead($createdArchive)
    try {
        $regularFiles = @($created.Entries | Where-Object { $_.Name.Length -gt 0 })
        if ($regularFiles.Count -ne $expectedFiles.Count) { throw 'The created ZIP has an unexpected file count.' }
        foreach ($entry in $expectedFiles.GetEnumerator()) {
            $member = $created.GetEntry("fixture/$($entry.Key)")
            if (!$member) { throw "The created ZIP is missing $($entry.Key)." }
            $reader = [IO.StreamReader]::new($member.Open(), $utf8)
            try {
                if ($reader.ReadToEnd() -cne $entry.Value) { throw "The created ZIP changed $($entry.Key)." }
            } finally { $reader.Dispose() }
        }
    } finally { $created.Dispose() }
    Save-Window '09d-created-archive'
    Record-Check 'New archive selected a folder through the native picker and created a ZIP with the exact names and bytes'
    Invoke-Control 'TestButton'
    Wait-For { (Get-Text 'StatusText') -eq "No errors in $($expectedFiles.Count) files." } 'archive integrity test to complete'
    Save-Window '09e-tested-archive'
    Record-Check 'Test archive read and verified every file of the created ZIP through the packaged UI'

    [SmokeWindow]::SetWindowPos($script:application.MainWindowHandle, [IntPtr]::Zero, 60, 60, 880, 620, 0) | Out-Null
    Save-Window '10-small-window'
    Close-Application -Gesture CenterToEdge
    if ($reviewThemes) {
        Set-ReviewTheme -Dark $true | Out-Null
        Start-Application 'dark-empty'
        Save-Window '11-empty-dark'
        Close-Application
        Start-Application 'dark-archive' $archive
        Get-ReadyControl 'ExtractAllButton' | Out-Null
        Wait-For { (Get-EntryCount) -ge 5 } 'dark archive entries'
        Select-ReviewEntry -SelectedName $chineseName -HoveredName $unicodeName -Screenshot '12-native-selection-dark'
        Save-RoundedControls 'dark'
        $darkWindow = [ClearWindowGeometryProbe]::Read($script:application.MainWindowHandle)
        if ($darkWindow.ResizeEdges.Count -ne 0) {
            $captionRoot = [Windows.Automation.AutomationElement]::FromHandle($script:application.MainWindowHandle)
            Get-AppCaptionControl $captionRoot 'WindowMaximizeButton' | Out-Null
            Save-NativeCaptionStates $script:application $EvidenceDirectory 'dark-normal'
            Click-AppCaptionControl $script:application.MainWindowHandle $captionRoot 'WindowMaximizeButton' 9
            Wait-WindowVisualState $script:application.MainWindowHandle 'Maximized'
            Save-NativeCaptionStates $script:application $EvidenceDirectory 'dark-maximized'
            Click-AppCaptionControl $script:application.MainWindowHandle $captionRoot 'WindowMaximizeButton' 9
            Wait-WindowVisualState $script:application.MainWindowHandle 'Normal'
            $report['darkCaptionStates'] = 'captured'
        } else {
            $report['darkCaptionStates'] = 'native system frame'
        }
        $report.theme.liveProcessId = $script:application.Id
        Set-ReviewTheme -Dark $false | Out-Null
        Save-Window '13-live-theme-light'
        Set-ReviewTheme -Dark $true | Out-Null
        Save-Window '14-live-theme-dark'
        if ($CheckBackdrop) { Invoke-ArchiveBackdropComparison 'dark' }
        Get-ReadyControl 'ExtractAllButton' | Out-Null
        if ((Get-EntryCount) -lt 5) { throw 'The archive list was lost during a live theme change.' }
        Record-Check 'The same running application retains its archive through light and dark theme changes; native frames captured for visual review'
        Close-Application
    }
    if ($CheckBackdrop) {
        Invoke-ArchiveBackdropPersistence
        $originalBackdrop = Get-Content "$EvidenceDirectory/backdrop-light/backdrop.json" -Raw | ConvertFrom-Json
        $report.reportedBackdropState = Invoke-BackdropStateProbe `
            -ApplicationDirectory (Join-Path $work 'app') -ApplicationName NoZip `
            -EvidenceDirectory "$EvidenceDirectory/reported-backdrop-state" `
            -ExpectedPackageCommit $ExpectedPackageCommit -OriginalWindowEnvironment $originalBackdrop.windowEnvironment `
            -ExpectOpaque:($report.backdropStatus -eq 'unsupported')
    }
    Assert-NativeWindowChecks $report.nativeWindowFailures
    $report.status = 'passed'
}
catch {
    $failed = $true
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    $report.errorLocation = $_.ScriptStackTrace
    if ($CheckBackdrop -and $report.error -like '*did not reveal changing content*') {
        try {
            Invoke-BackdropReference -ApplicationDirectory (Join-Path $work 'app') `
                -WorkDirectory (Join-Path $work 'backdrop-reference') `
                -EvidenceDirectory (Join-Path $EvidenceDirectory 'backdrop-reference')
        } catch {
            $report.backdropReferenceError = $_.Exception.Message
        }
    }
    if ($script:application -and !$script:application.HasExited) {
        try { Save-Window 'failure' } catch { Write-Warning $_.Exception.Message }
        try { Save-AutomationTree } catch { Write-Warning $_.Exception.Message }
        if ($script:dialog) {
            try { Save-Window 'failure-dialog' -WindowHandle ([IntPtr]$script:dialog.Current.NativeWindowHandle) } catch { Write-Warning $_.Exception.Message }
            try { Save-AutomationTree -Root $script:dialog -Name 'failure-dialog-controls' } catch { Write-Warning $_.Exception.Message }
        }
    }
    Write-Warning $report.error
}
finally {
    if ($script:dialog) {
        try {
            $handle = [IntPtr]$script:dialog.Current.NativeWindowHandle
            [SmokeWindow]::PostMessage($handle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
            Wait-For { ![SmokeWindow]::IsWindow($handle) } 'owned native dialog to close' -Seconds 5 -IgnoreApplicationExit
        }
        catch { Write-Warning $_.Exception.Message }
    }
    try { Close-Explorer }
    catch {
        $failed = $true
        $report.status = 'failed'
        $report.explorerCleanupError = $_.Exception.Message
    }
    if ($script:application) {
        try { Close-Application }
        catch {
            $failed = $true
            $report.status = 'failed'
            $report.cleanupError = $_.Exception.Message
            if (!$script:application.HasExited) {
                $report.processes[$report.processes.Count - 1].forcedTermination = $true
                Stop-Process -Id $script:application.Id -Force
                $script:application.WaitForExit()
            }
            $report.processes[$report.processes.Count - 1].exitCode = $script:application.ExitCode
        }
        finally {
            if ($script:application) {
                $script:application.Dispose()
                $script:application = $null
                $script:automation = $null
            }
        }
    }
    try { Restore-ReviewTheme }
    catch {
        $failed = $true
        $report.status = 'failed'
        $report.themeCleanupError = $_.Exception.Message
    }
    try { Restore-BackdropSettings $backdropSettingsSnapshot }
    catch {
        $failed = $true
        $report.status = 'failed'
        $report.backdropSettingsCleanupError = $_.Exception.Message
    }
    $report.finishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    $report.exitCode = if ($failed) { 1 } else { 0 }
    $report | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $EvidenceDirectory 'smoke.json') -Encoding utf8
    if (Test-Path $work) { Remove-Item $work -Recurse -Force }
}

if ($failed) { exit 1 }
