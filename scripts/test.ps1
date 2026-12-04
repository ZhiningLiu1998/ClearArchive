[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string] $Configuration = 'Release',
    [string] $ResultsDirectory = (Join-Path $PSScriptRoot '../artifacts/test-results'),
    [string] $Filter = ''
)

. (Join-Path $PSScriptRoot 'common.ps1')
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$ResultsDirectory = [IO.Path]::GetFullPath($ResultsDirectory)
$previousArtifacts = $env:NOZIP_TEST_ARTIFACTS
Push-Location $root
try {
    Assert-BuildSpace $ResultsDirectory
    $env:NOZIP_TEST_ARTIFACTS = Join-Path $ResultsDirectory (
        'ui/' + [DateTimeOffset]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
    )
    Invoke-DotNet -Arguments @('restore', 'NoZip.slnx') -LogDirectory $ResultsDirectory -Step 'restore'
    $arguments = @(
        'test', 'NoZip.slnx', '--no-restore', '--configuration', $Configuration, '-maxcpucount:2',
        '--logger', 'trx', '--results-directory', $ResultsDirectory,
        '--blame-hang-timeout', '5m'
    )
    if ($Filter) { $arguments += @('--filter', $Filter) }
    Invoke-DotNet -Arguments $arguments -LogDirectory $ResultsDirectory -Step 'test'
    if (-not $Filter -and $env:OS -eq 'Windows_NT') {
        & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive `
            -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot '../tests/UpdateInstaller.Tests.ps1') `
            -OutputDirectory "$ResultsDirectory/update-installer" 2>&1 |
            Tee-Object -FilePath "$ResultsDirectory/update-installer.log" | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'The native update installer checks failed.' }
    }
}
finally {
    $env:NOZIP_TEST_ARTIFACTS = $previousArtifacts
    Pop-Location
}
