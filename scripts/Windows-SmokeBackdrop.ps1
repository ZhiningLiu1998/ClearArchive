Set-StrictMode -Version Latest

function Invoke-ArchiveBackdropComparison {
    param([string] $ArchiveBackdropLabel)
    Select-ReviewEntry -SelectedName $chineseName -HoveredName $unicodeName `
        -Screenshot "glass-$ArchiveBackdropLabel-selection"
    $entryCountBefore = Get-EntryCount
    $destinationBefore = (Get-Control 'DestinationBox').GetCurrentPattern(
        [Windows.Automation.ValuePattern]::Pattern).Current.Value
    $selectionBefore = @(Get-SelectedArchiveEntries)
    if ($selectionBefore.Count -ne 1 -or $selectionBefore[0] -ne $chineseName) {
        throw 'The Chinese fixture entry was not selected before the backdrop check.'
    }
    $backdropEvidence = Join-Path $EvidenceDirectory "backdrop-$ArchiveBackdropLabel"
    Invoke-BackdropComparison -ApplicationProcess $script:application -EvidenceDirectory $backdropEvidence `
        -SetPreference { param($enabled) Set-BackdropToggle $script:automation $enabled } `
        -ReadPreference { Get-BackdropToggleState $script:automation } `
        -CanEnable { Test-BackdropAvailable $script:automation } `
        -CaptureWindow { param($name) Save-Window "$ArchiveBackdropLabel-$name" }
    $observed = Get-Content (Join-Path $backdropEvidence 'backdrop.json') -Raw | ConvertFrom-Json
    if ($observed.status -ne 'passed') {
        throw 'This desktop cannot verify native frosted glass; see backdrop.json for its fallback evidence.'
    }
    $selectionAfter = @(Get-SelectedArchiveEntries)
    $destinationAfter = (Get-Control 'DestinationBox').GetCurrentPattern(
        [Windows.Automation.ValuePattern]::Pattern).Current.Value
    if ((Get-EntryCount) -ne $entryCountBefore -or $destinationAfter -ne $destinationBefore -or
        ($selectionBefore -join "`n") -ne ($selectionAfter -join "`n")) {
        throw 'Switching appearance changed the archive, selection or destination.'
    }
    Record-Check "Native backdrop verified in $ArchiveBackdropLabel; archive, selection and destination retained"
}

function Get-SelectedArchiveEntries {
    $list = Get-Control 'EntryList'
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,
        [Windows.Automation.ControlType]::ListItem)
    foreach ($item in $list.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) {
        $selection = $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
        if ($selection.Current.IsSelected) { $item.Current.Name }
    }
}

function Invoke-ArchiveBackdropPersistence {
    Start-Application 'glass-preference' $archive
    Set-BackdropToggle $script:automation $false
    Close-Application
    Start-Application 'glass-saved-off' $archive
    if (Get-BackdropToggleState $script:automation) { throw 'The saved off preference was lost at startup.' }
    Set-BackdropToggle $script:automation $true
    Close-Application
    Start-Application 'glass-saved-on' $archive
    if (-not (Get-BackdropToggleState $script:automation)) { throw 'The saved on preference was lost at startup.' }
    $report.backdropSystemPolicy = Test-BackdropTransparencyPreference -ApplicationProcess $script:application `
        -AutomationRoot $script:automation -CaptureWindow { param($name) Save-Window $name }
    Initialize-BackdropValidation
    try {
        [ClearBackdropFixture]::StartBehind($script:application.MainWindowHandle)
        $resizeSamples = @()
        foreach ($enabled in @($false, $true)) {
            Set-BackdropToggle $script:automation $enabled
            $script:application.Refresh()
            $cpuBefore = $script:application.TotalProcessorTime.TotalMilliseconds
            $resizeTimer = [Diagnostics.Stopwatch]::StartNew()
            foreach ($size in @(@(900, 600), @(480, 380), @(900, 600), @(480, 380))) {
                $client = [ClearBackdropFixture]::ClientBounds($script:application.MainWindowHandle)
                $outer = New-Object ClearBackdropFixture+Rect
                if (-not [ClearBackdropFixture]::GetWindowRect($script:application.MainWindowHandle, [ref]$outer)) {
                    throw 'Cannot measure the archive window before resizing.'
                }
                $width = $size[0] + ($outer.Right - $outer.Left) - ($client.Right - $client.Left)
                $height = $size[1] + ($outer.Bottom - $outer.Top) - ($client.Bottom - $client.Top)
                if (-not [SmokeWindow]::SetWindowPos($script:application.MainWindowHandle,
                    [IntPtr]::Zero, 60, 60, $width, $height, 0x0004)) {
                    throw 'Cannot resize the archive window.'
                }
                [ClearBackdropFixture]::PlaceBehind($script:application.MainWindowHandle)
                Get-ReadyControl 'OpenButton' | Out-Null
                Start-Sleep -Milliseconds 250
            }
            $resizeTimer.Stop()
            $script:application.Refresh()
            $resizeSamples += [ordered]@{
                frosted = $enabled
                elapsedMs = $resizeTimer.Elapsed.TotalMilliseconds
                processCpuMs = $script:application.TotalProcessorTime.TotalMilliseconds - $cpuBefore
                resizeCount = 4
            }
            Save-Window "glass-narrow-$enabled"
        }
        $report.backdropResize = $resizeSamples
    } finally {
        [ClearBackdropFixture]::Stop()
    }
    Close-Application
    Record-Check 'Both appearance preferences survived a process restart; native resizing remained responsive'
    Invoke-ArchiveBackdropScrolling
}

function Invoke-ArchiveBackdropScrolling {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $scrollArchive = Join-Path $work 'scrolling-fixture.zip'
    $zip = [IO.Compression.ZipFile]::Open($scrollArchive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        for ($index = 0; $index -lt 1000; $index++) {
            $zip.CreateEntry(('document-{0:D4}.txt' -f $index)) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }
    Start-Application 'glass-scrolling' $scrollArchive
    Get-ReadyControl 'ExtractAllButton' | Out-Null
    $listBounds = (Get-Control 'EntryList').Current.BoundingRectangle
    $pointerX = [int]($listBounds.X + $listBounds.Width / 2)
    $pointerY = [int]($listBounds.Y + $listBounds.Height / 2)
    $scrollSamples = @()
    try {
        [ClearBackdropFixture]::StartBehind($script:application.MainWindowHandle)
        foreach ($enabled in @($false, $true, $true, $false)) {
            Set-BackdropToggle $script:automation $enabled
            [ClearBackdropFixture]::ScrollWheel($script:application.MainWindowHandle, $pointerX, $pointerY, 120000)
            Start-Sleep -Milliseconds 300
            $firstBefore = Get-FirstVisibleArchiveEntry
            $script:application.Refresh()
            $cpuBefore = $script:application.TotalProcessorTime.TotalMilliseconds
            $scrollTimer = [Diagnostics.Stopwatch]::StartNew()
            foreach ($step in 1..4) {
                [ClearBackdropFixture]::ScrollWheel($script:application.MainWindowHandle, $pointerX, $pointerY, -720)
                Start-Sleep -Milliseconds 125
            }
            $firstScrolled = Get-FirstVisibleArchiveEntry
            if ($firstScrolled -eq $firstBefore) { throw 'Native wheel input did not scroll the archive list.' }
            foreach ($step in 1..4) {
                [ClearBackdropFixture]::ScrollWheel($script:application.MainWindowHandle, $pointerX, $pointerY, 720)
                Start-Sleep -Milliseconds 125
            }
            $scrollTimer.Stop()
            if ((Get-FirstVisibleArchiveEntry) -ne $firstBefore) { throw 'Reverse scrolling did not restore the top row.' }
            $script:application.Refresh()
            $scrollSamples += [ordered]@{
                frosted = $enabled
                elapsedMs = $scrollTimer.Elapsed.TotalMilliseconds
                processCpuMs = $script:application.TotalProcessorTime.TotalMilliseconds - $cpuBefore
                scrollCount = 8
                entries = 1000
                input = 'native mouse wheel'
                firstEntryBefore = $firstBefore
                firstEntryScrolled = $firstScrolled
            }
        }
        $report.backdropScrolling = $scrollSamples
        Save-Window 'glass-scrolling'
    } finally {
        [ClearBackdropFixture]::Stop()
    }
    Close-Application
    Record-Check 'The 1000-entry archive remained responsive during scrolling with frost on and off'
}

function Get-FirstVisibleArchiveEntry {
    $list = Get-Control 'EntryList'
    $listBounds = $list.Current.BoundingRectangle
    $rowCondition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty,
        [Windows.Automation.ControlType]::ListItem)
    $rows = @($list.FindAll([Windows.Automation.TreeScope]::Descendants, $rowCondition) |
        Where-Object {
            $bounds = $_.Current.BoundingRectangle
            -not $_.Current.IsOffscreen -and $bounds.Bottom -gt $listBounds.Top + 8 -and
                $bounds.Top -lt $listBounds.Bottom - 8
        } | Sort-Object { $_.Current.BoundingRectangle.Top })
    if (-not $rows.Count) { throw 'The archive list has no visible rows.' }
    return $rows[0].Current.Name
}
