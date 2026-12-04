Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

function Invoke-DotNet {
    param(
        [Parameter(Mandatory)][string[]] $Arguments,
        [Parameter(Mandatory)][string] $LogDirectory,
        [Parameter(Mandatory)][string] $Step
    )

    New-Item -ItemType Directory -Path $LogDirectory -Force | Out-Null
    $started = [DateTimeOffset]::UtcNow
    $logPath = Join-Path $LogDirectory "$($started.ToString('yyyyMMddTHHmmssfffZ'))-$Step.log"
    Write-Host "dotnet $($Arguments -join ' ')"
    & dotnet @Arguments 2>&1 | Tee-Object -FilePath $logPath | Out-Host
    $code = $LASTEXITCODE
    [ordered]@{
        command = @('dotnet') + $Arguments
        directory = (Get-Location).Path
        startedUtc = $started.ToString('o')
        finishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
        exitCode = $code
        log = $logPath
        uiArtifacts = $env:NOZIP_TEST_ARTIFACTS
    } | ConvertTo-Json -Compress | Add-Content -Path (Join-Path $LogDirectory 'commands.jsonl') -Encoding utf8

    if ($code -ne 0) {
        throw "dotnet $Step failed with exit code $code. See $logPath"
    }
}

function Assert-BuildSpace {
    param([Parameter(Mandatory)][string] $Path)

    $root = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Path))
    $free = [IO.DriveInfo]::new($root).AvailableFreeSpace
    Write-Host ("Free disk space: {0:N1} GiB. Estimated build/package peak: 1 GiB." -f ($free / 1GB))
    if ($free -lt 1GB) {
        throw 'At least 1 GiB of free disk space is needed for restore, build, and packaging.'
    }
    do {
        $availableMemory = $null
        if ($env:OS -eq 'Windows_NT') {
            $availableMemory = (Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory * 1KB
        } elseif (Test-Path '/proc/meminfo') {
            $line = Get-Content '/proc/meminfo' | Where-Object { $_ -match '^MemAvailable:' }
            $availableMemory = [long](($line -split '\s+')[1]) * 1KB
        }
        $waiting = $null -ne $availableMemory -and $availableMemory -lt 2GB
        if ($waiting) {
            Write-Host 'Waiting for 2 GiB of available memory before building.'
            Start-Sleep -Seconds 30
        }
    } while ($waiting)
    if ($null -ne $availableMemory) {
        Write-Host ("Available memory: {0:N1} GiB. Estimated build peak: 2 GiB." -f ($availableMemory / 1GB))
    }
}
