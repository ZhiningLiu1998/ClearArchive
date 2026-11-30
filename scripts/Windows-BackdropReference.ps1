Set-StrictMode -Version Latest

function Build-BackdropReference {
    param([string] $ApplicationDirectory, [string] $OutputDirectory)
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    Copy-Item (Join-Path $ApplicationDirectory '*') $OutputDirectory -Recurse -Force
    $sdkLine = @(dotnet --list-sdks | Where-Object { $_ -match '^10\.' })[-1]
    if ($sdkLine -notmatch '^(\S+)\s+\[(.+)\]$') { throw 'A .NET 10 SDK is required for the isolated reference window.' }
    $sdkDirectory = Join-Path $Matches[2] $Matches[1]
    $dotnetRoot = Split-Path (Split-Path $sdkDirectory -Parent) -Parent
    $referencePack = Get-ChildItem (Join-Path $dotnetRoot 'packs/Microsoft.NETCore.App.Ref') -Directory |
        Where-Object Name -Match '^10\.' | Sort-Object { [version]$_.Name } | Select-Object -Last 1
    if (!$referencePack) { throw 'The .NET 10 reference assemblies are missing.' }
    $arguments = @('-nologo', '-target:exe', '-nullable:enable',
        "-out:`"$(Join-Path $OutputDirectory 'BackdropReference.dll')`"",
        "`"$(Join-Path $PSScriptRoot 'Backdrop-Reference.cs')`"")
    foreach ($assembly in Get-ChildItem (Join-Path $referencePack.FullName 'ref/net10.0/*.dll')) {
        $arguments += "-reference:`"$($assembly.FullName)`""
    }
    foreach ($assembly in Get-ChildItem (Join-Path $ApplicationDirectory 'Avalonia*.dll')) {
        $arguments += "-reference:`"$($assembly.FullName)`""
    }
    $responseFile = Join-Path $OutputDirectory 'compile.rsp'
    [IO.File]::WriteAllLines($responseFile, $arguments, [Text.UTF8Encoding]::new($false))
    $compileLog = & dotnet (Join-Path $sdkDirectory 'Roslyn/bincore/csc.dll') "@$responseFile" 2>&1
    $compileExit = $LASTEXITCODE
    $compileLog | Set-Content (Join-Path $OutputDirectory 'compile.log')
    if ($compileExit -ne 0) { throw "Reference-window compilation failed: $compileLog" }
    foreach ($extension in @('deps.json', 'runtimeconfig.json')) {
        Copy-Item (Join-Path $ApplicationDirectory "ClearArchive.$extension") `
            (Join-Path $OutputDirectory "BackdropReference.$extension")
    }
    return Join-Path $OutputDirectory 'BackdropReference.dll'
}

function Invoke-BackdropReference {
    param([string] $ApplicationDirectory, [string] $WorkDirectory, [string] $EvidenceDirectory)
    New-Item -ItemType Directory -Force -Path $EvidenceDirectory | Out-Null
    $assembly = Build-BackdropReference $ApplicationDirectory $WorkDirectory
    Copy-Item (Join-Path $WorkDirectory 'compile.log') (Join-Path $EvidenceDirectory 'compile.log')
    $records = @()
    foreach ($mode in @('transparent', 'avalonia-acrylic', 'avalonia-after-open', 'avalonia-full-frame', 'system-acrylic')) {
        $record = [ordered]@{ mode = $mode; status = 'running'; exitCode = $null }
        $probe = $null
        try {
            $infoPath = Join-Path $EvidenceDirectory "$mode-native.json"
            $start = New-Object Diagnostics.ProcessStartInfo
            $start.FileName = (Get-Command dotnet).Source
            $start.Arguments = "`"$assembly`" `"$mode`" `"$infoPath`""
            $start.WorkingDirectory = $WorkDirectory
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            $probe = [Diagnostics.Process]::Start($start)
            $output = $probe.StandardOutput.ReadToEndAsync()
            $errors = $probe.StandardError.ReadToEndAsync()
            Wait-For {
                $probe.Refresh()
                if ($probe.HasExited) { throw 'The reference window exited before it opened.' }
                $probe.MainWindowHandle -ne [IntPtr]::Zero -and (Test-Path $infoPath)
            } "reference window $mode"
            [ClearBackdropFixture]::StartBehind($probe.MainWindowHandle)
            foreach ($pattern in 0, 1) {
                [ClearBackdropFixture]::SetPattern($pattern)
                Start-Sleep -Milliseconds 650
                Save-BackdropClient $probe (Join-Path $EvidenceDirectory "$mode-$pattern-client.png")
                Save-Window "$mode-$pattern" -WindowHandle $probe.MainWindowHandle
            }
            $record['difference'] = Compare-BackdropClients `
                (Join-Path $EvidenceDirectory "$mode-0-client.png") `
                (Join-Path $EvidenceDirectory "$mode-1-client.png")
            $record['native'] = Get-Content $infoPath -Raw | ConvertFrom-Json
            $record.status = 'captured'
        } catch {
            $record.status = 'failed'
            $record['error'] = $_.Exception.Message
            $record['errorLocation'] = $_.ScriptStackTrace
        } finally {
            [ClearBackdropFixture]::Stop()
            if ($probe) {
                if (!$probe.HasExited) {
                    $probe.CloseMainWindow() | Out-Null
                    if (!$probe.WaitForExit(10000)) { $probe.Kill(); $probe.WaitForExit() }
                }
                $record.exitCode = $probe.ExitCode
                $output.GetAwaiter().GetResult() | Set-Content (Join-Path $EvidenceDirectory "$mode.stdout.log")
                $errors.GetAwaiter().GetResult() | Set-Content (Join-Path $EvidenceDirectory "$mode.stderr.log")
                $probe.Dispose()
            }
            $records += $record
            $records | ConvertTo-Json -Depth 8 |
                Set-Content (Join-Path $EvidenceDirectory 'reference.json') -Encoding utf8
        }
    }
}
