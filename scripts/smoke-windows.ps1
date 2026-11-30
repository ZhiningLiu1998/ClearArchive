[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackagePath,
    [string] $EvidenceDirectory = (Join-Path $PSScriptRoot '../artifacts/windows-smoke')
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
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SmokeWindow {
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(
        IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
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
    }
    package = [IO.Path]::GetFileName($PackagePath)
    status = 'running'
    exitCode = $null
    checks = [Collections.Generic.List[object]]::new()
    processes = [Collections.Generic.List[object]]::new()
}
$script:application = $null
$script:automation = $null
$failed = $false

function Wait-For {
    param([scriptblock] $Condition, [string] $Description, [int] $Seconds = 20)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (& $Condition) { return }
        if ($script:application -and $script:application.HasExited) {
            throw "Application exited while waiting for $Description (exit $($script:application.ExitCode))."
        }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt $Seconds)
    throw "Timed out waiting for $Description."
}

function Get-Control {
    param([string] $Id)
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $script:automation.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Get-ReadyControl {
    param([string] $Id)
    Wait-For { $control = Get-Control $Id; $control -and $control.Current.IsEnabled } "enabled control $Id"
    Get-Control $Id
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
    param([string] $Name)
    $rect = [SmokeWindow+Rect]::new()
    if (![SmokeWindow]::GetWindowRect($script:application.MainWindowHandle, [ref]$rect)) {
        throw 'Cannot read application window bounds.'
    }
    [SmokeWindow]::SetForegroundWindow($script:application.MainWindowHandle) | Out-Null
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
    if (!$script:automation) { return }
    $elements = $script:automation.FindAll(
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
        Set-Content (Join-Path $EvidenceDirectory 'automation-tree.json') -Encoding utf8
}

try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    Expand-Archive -LiteralPath $PackagePath -DestinationPath (Join-Path $work 'app')
    $fixture = Join-Path $work 'fixture'
    New-Item -ItemType Directory -Path (Join-Path $fixture 'documents') -Force | Out-Null
    $utf8 = [Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText((Join-Path $fixture 'readme.txt'), "Archive smoke test`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $fixture 'documents/notes.txt'), "Actual packaged extraction`n", $utf8)
    $archive = Join-Path $work 'sample.zip'
    Compress-Archive -Path (Join-Path $fixture '*') -DestinationPath $archive
    $output = Join-Path $work 'extracted'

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

    Set-Text 'SearchBox' 'no-such-file-in-fixture'
    Wait-For { (Get-EntryCount) -eq 0 } 'empty search result'
    Save-Window '03-search'
    Set-Text 'SearchBox' ''
    Wait-For { (Get-EntryCount) -gt 0 } 'restored archive entries'
    Record-Check 'Search changes the visible result set and can be cleared'

    Set-Text 'DestinationBox' $output
    Invoke-Control 'ExtractAllButton'
    Wait-For {
        (Test-Path (Join-Path $output 'readme.txt')) -and
        (Test-Path (Join-Path $output 'documents/notes.txt'))
    } 'extracted files'
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    Get-ReadyControl 'OpenFolderButton' | Out-Null
    if ([IO.File]::ReadAllText((Join-Path $output 'readme.txt')) -ne "Archive smoke test`n" -or
        [IO.File]::ReadAllText((Join-Path $output 'documents/notes.txt')) -ne "Actual packaged extraction`n") {
        throw 'Extracted bytes differ from the original ZIP contents.'
    }
    Save-Window '04-extracted'
    $report.finalStatus = Get-Text 'StatusText'
    Record-Check 'Extract all through the UI produced the expected files and bytes'

    [SmokeWindow]::SetWindowPos($script:application.MainWindowHandle, [IntPtr]::Zero, 60, 60, 880, 620, 0) | Out-Null
    Save-Window '05-small-window'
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
    }
    Write-Warning $report.error
}
finally {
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
