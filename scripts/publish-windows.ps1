[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/packages'),
    [string] $Version = ''
)

. (Join-Path $PSScriptRoot 'common.ps1')
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$staging = Join-Path $OutputDirectory ('.publish-' + [Guid]::NewGuid().ToString('N'))
$logs = Join-Path $root 'artifacts/publish-logs'
if (!$Version) {
    [xml] $properties = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
    $Version = [string]$properties.Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'Version must have the form 1.2.3 or 1.2.3-preview.1.'
}

Push-Location $root
try {
    Assert-BuildSpace $OutputDirectory
    New-Item -ItemType Directory -Path $staging -Force | Out-Null
    Invoke-DotNet -Arguments @(
        'publish', 'src/NoZip.App/NoZip.App.csproj',
        '--configuration', 'Release', '--runtime', 'win-x64', '--self-contained', 'true',
        '--output', $staging, "-p:Version=$Version",
        '-p:PublishSingleFile=false', '-p:PublishTrimmed=false',
        '-p:DebugType=None', '-p:DebugSymbols=false'
    ) -LogDirectory $logs -Step 'publish-win-x64'

    foreach ($file in @(
        'NoZip.exe', 'NoZip.dll', 'NoZip.Core.dll', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll',
        'Avalonia.Base.dll', 'Avalonia.Controls.dll', 'Avalonia.Win32.dll',
        'SkiaSharp.dll', 'libSkiaSharp.dll', 'HarfBuzzSharp.dll', 'libHarfBuzzSharp.dll',
        'av_libglesv2.dll', 'SharpCompress.dll'
    )) {
        if (!(Test-Path (Join-Path $staging $file) -PathType Leaf)) {
            throw "Self-contained package is missing $file."
        }
    }
    foreach ($file in @('LICENSE', 'README.md', 'THIRD_PARTY_NOTICES.md')) {
        Copy-Item (Join-Path $root $file) $staging
    }
    $designDirectory = Join-Path $staging 'docs'
    New-Item -ItemType Directory -Path $designDirectory -Force | Out-Null
    Copy-Item (Join-Path $root 'docs/DESIGN.md') $designDirectory
    Copy-Item (Join-Path $root 'licenses') -Destination $staging -Recurse

    $runtimeConfig = Get-Content (Join-Path $staging 'NoZip.runtimeconfig.json') -Raw | ConvertFrom-Json
    $runtimeVersion = ($runtimeConfig.runtimeOptions.includedFrameworks |
        Where-Object name -eq 'Microsoft.NETCore.App' | Select-Object -First 1).version
    $assets = Get-Content (Join-Path $root 'src/NoZip.App/obj/project.assets.json') -Raw | ConvertFrom-Json
    $runtimePack = $null
    foreach ($cache in $assets.packageFolders.PSObject.Properties.Name) {
        $candidate = Join-Path $cache "microsoft.netcore.app.runtime.win-x64/$runtimeVersion"
        if (Test-Path $candidate -PathType Container) {
            $runtimePack = $candidate
            break
        }
    }
    if (!$runtimePack) {
        throw "Cannot find the restored Windows runtime pack $runtimeVersion to include its licenses."
    }
    $runtimeLicenses = Join-Path $staging 'licenses/dotnet-runtime'
    New-Item -ItemType Directory -Path $runtimeLicenses -Force | Out-Null
    foreach ($name in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
        $file = Get-ChildItem -LiteralPath $runtimePack -File | Where-Object Name -IEQ $name | Select-Object -First 1
        if (!$file) { throw "The runtime pack $runtimeVersion is missing $name." }
        Copy-Item -LiteralPath $file.FullName -Destination $runtimeLicenses
    }

    $applicationVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $staging 'NoZip.dll'))
    $launcherVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $staging 'NoZip.exe'))
    $package = Join-Path $OutputDirectory "NoZip-$Version-win-x64.zip"
    & (Join-Path $PSScriptRoot 'Write-UpdateManifest.ps1') -Directory $staging -Application NoZip -Version $Version
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $package -CompressionLevel Optimal -Force
    $hash = Get-FileHash $package -Algorithm SHA256
    "$($hash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($package))" |
        Set-Content -Path "$package.sha256" -Encoding ascii
    [ordered]@{
        package = [IO.Path]::GetFileName($package)
        version = $Version
        runtime = 'win-x64'
        runtimeVersion = $runtimeVersion
        selfContained = $true
        applicationProductName = $applicationVersion.ProductName
        applicationFileVersion = $applicationVersion.FileVersion
        launcherProductName = $launcherVersion.ProductName
        launcherDescription = $launcherVersion.FileDescription
        launcherFileVersion = $launcherVersion.FileVersion
        sha256 = $hash.Hash.ToLowerInvariant()
        bytes = (Get-Item $package).Length
        createdUtc = [DateTimeOffset]::UtcNow.ToString('o')
    } | ConvertTo-Json | Set-Content (Join-Path $OutputDirectory 'package.json') -Encoding utf8
    Write-Host "Created $package"
}
finally {
    if (Test-Path $staging) {
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($staging))
        $freeBefore = $drive.AvailableFreeSpace
        $fileBytes = [long](Get-ChildItem $staging -File -Recurse | Measure-Object Length -Sum).Sum
        Remove-Item $staging -Recurse -Force
        New-Item -ItemType Directory -Path $logs -Force | Out-Null
        [ordered]@{
            path = $staging
            removed = !(Test-Path $staging)
            completedUtc = [DateTimeOffset]::UtcNow.ToString('o')
            fileBytes = $fileBytes
            freeBytesBefore = $freeBefore
            freeBytesAfter = $drive.AvailableFreeSpace
            note = 'Temporary publish output can be regenerated with this script. Free-space changes may include other activity.'
        } | ConvertTo-Json | Set-Content (Join-Path $logs 'staging-cleanup.json') -Encoding utf8
    }
    Pop-Location
}
