[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackagePath,
    [string] $EvidenceDirectory = (Join-Path $PSScriptRoot '../artifacts/windows-smoke'),
    [string] $ScriptCommit = '',
    [string] $ExpectedPackageCommit = '',
    [string] $PackageRunId = ''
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
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(
        IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    public static Task InvokeAsync(AutomationElement element) {
        return Task.Run(() => {
            ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        });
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
}
$script:application = $null
$script:automation = $null
$script:dialog = $null
$script:explorer = $null
$script:explorerCreated = $false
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
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $work 'app/ClearArchive.dll')).ProductVersion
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

function Select-NativePath {
    param([string] $ButtonId, [string] $Path, [string] $Screenshot)
    $opening = [SmokeWindow]::InvokeAsync((Get-ReadyControl $ButtonId))
    $dialogCondition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $script:application.Id),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty, '#32770'))
    Wait-For {
        $script:dialog = [Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [Windows.Automation.TreeScope]::Children, $dialogCondition)
        $null -ne $script:dialog
    } "native dialog opened by $ButtonId"
    $handle = [IntPtr]$script:dialog.Current.NativeWindowHandle
    Save-AutomationTree -Root $script:dialog -Name "$Screenshot-controls"
    $field = Get-ReadyControl '1148' -Root $script:dialog
    $value = $null
    if (!$field.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$value)) {
        $field = $field.FindFirst([Windows.Automation.TreeScope]::Descendants,
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit))
        if (!$field) { throw 'The native chooser name control has no editable child.' }
        $value = $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    }
    ([Windows.Automation.ValuePattern]$value).SetValue($Path)
    if (([Windows.Automation.ValuePattern]$value).Current.Value -cne $Path) {
        throw 'The native chooser did not accept the requested path.'
    }
    $report.nativeDialogs.Add([ordered]@{
        button = $ButtonId
        title = $script:dialog.Current.Name
        className = $script:dialog.Current.ClassName
        processId = $script:dialog.Current.ProcessId
        windowHandle = $handle.ToInt64()
        selectedPath = ([Windows.Automation.ValuePattern]$value).Current.Value
        screenshot = "$Screenshot.png"
    })
    Save-Window $Screenshot -WindowHandle $handle
    $accept = Get-ReadyControl '1' -Root $script:dialog
    $accepting = [SmokeWindow]::InvokeAsync($accept)
    Wait-For { ![SmokeWindow]::IsWindow($handle) } 'native chooser to close after selection'
    Wait-For { $opening.IsCompleted -and $accepting.IsCompleted } 'native chooser actions to finish'
    $opening.GetAwaiter().GetResult()
    $accepting.GetAwaiter().GetResult()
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
        FilePath = (Join-Path $work 'app/ClearArchive.exe')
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
    Wait-For {
        $script:application.Refresh()
        $script:application.MainWindowHandle -ne [IntPtr]::Zero
    } 'application window'
    $script:automation = [Windows.Automation.AutomationElement]::FromHandle($script:application.MainWindowHandle)
    Get-ReadyControl 'OpenButton' | Out-Null
}

function Close-Application {
    if (!$script:application) { return }
    if (!$script:application.HasExited) {
        if (!$script:application.CloseMainWindow()) { throw 'Application rejected its close request.' }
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
        [Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
    $items = foreach ($element in $elements) {
        [ordered]@{
            id = $element.Current.AutomationId
            name = $element.Current.Name
            type = $element.Current.ControlType.ProgrammaticName
            enabled = $element.Current.IsEnabled
            offscreen = $element.Current.IsOffscreen
        }
    }
    @($items) | ConvertTo-Json -Depth 4 |
        Set-Content (Join-Path $EvidenceDirectory "$Name.json") -Encoding utf8
}

try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    Expand-Archive -LiteralPath $PackagePath -DestinationPath (Join-Path $work 'app')
    Confirm-PackageProvenance
    $fixture = Join-Path $work 'fixture'
    New-Item -ItemType Directory -Path (Join-Path $fixture 'documents') -Force | Out-Null
    $utf8 = [Text.UTF8Encoding]::new($false)
    $accent = [char]0x00E9
    $unicodeName = "r${accent}sum${accent}.txt"
    $expectedFiles = [ordered]@{
        'readme.txt' = "Archive smoke test`n"
        'documents/notes.txt' = "Actual packaged extraction`n"
        $unicodeName = "Unicode filename and content: caf${accent}`n"
    }
    foreach ($entry in $expectedFiles.GetEnumerator()) {
        [IO.File]::WriteAllText((Join-Path $fixture $entry.Key), $entry.Value, $utf8)
    }
    $archive = Join-Path $work "sample caf${accent}.zip"
    Compress-Archive -Path (Join-Path $fixture '*') -DestinationPath $archive
    $output = Join-Path $work "Extracted files caf${accent}"
    New-Item -ItemType Directory -Path $output | Out-Null

    Start-Application 'empty'
    if ((Get-Control 'ExtractAllButton').Current.IsEnabled) { throw 'Extraction must be disabled before opening an archive.' }
    Save-Window '01-empty'
    Record-Check 'Empty window exposes Open and disables extraction'
    Close-Application

    Start-Application 'archive' $archive
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    Wait-For { (Get-EntryCount) -gt 0 } 'archive entries'
    Save-Window '02-archive'
    Record-Check 'Packaged application opened a ZIP passed on the command line'
    Close-Application

    Start-Application 'native'
    Select-NativePath -ButtonId 'OpenButton' -Path $archive -Screenshot '03-open-dialog'
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    Wait-For { (Get-EntryCount) -gt 0 } 'archive entries selected through the native file picker'
    Save-Window '04-native-archive'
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

    [SmokeWindow]::SetWindowPos($script:application.MainWindowHandle, [IntPtr]::Zero, 60, 60, 880, 620, 0) | Out-Null
    Save-Window '10-small-window'
    Close-Application
    $report.status = 'passed'
}
catch {
    $failed = $true
    $report.status = 'failed'
    $report.error = $_.Exception.Message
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
    $report.finishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    $report.exitCode = if ($failed) { 1 } else { 0 }
    $report | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $EvidenceDirectory 'smoke.json') -Encoding utf8
    if (Test-Path $work) { Remove-Item $work -Recurse -Force }
}

if ($failed) { exit 1 }
