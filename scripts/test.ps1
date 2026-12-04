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
        'test', 'NoZip.slnx', '--no-restore', '--configuration', $Configuration,
        '--logger', 'trx', '--results-directory', $ResultsDirectory,
        '--blame-hang-timeout', '2m'
    )
    if ($Filter) { $arguments += @('--filter', $Filter) }
    Invoke-DotNet -Arguments $arguments -LogDirectory $ResultsDirectory -Step 'test'
}
finally {
    $env:NOZIP_TEST_ARTIFACTS = $previousArtifacts
    Pop-Location
}
