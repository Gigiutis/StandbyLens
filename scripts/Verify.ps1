# Verify an existing release directory or fetch public assets without a token.
param(
    [Parameter(Mandatory)][ValidatePattern('^v[0-9]+\.[0-9]+\.[0-9]+(-rc\.[0-9]+)?$')][string] $Tag,
    [Parameter(Mandatory)][string] $Directory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string] $ManifestHash,
    [switch] $Download,
    [switch] $Smoke
)
$ErrorActionPreference = 'Stop'
$names = @("StandbyLens-$Tag-win-x64.zip", "StandbyLens-$Tag-source.zip")
$manifest = 'SHA256SUMS.txt'
if ($Download) {
    if (Test-Path -LiteralPath $Directory) { throw "Choose a new download directory." }
    New-Item -ItemType Directory -Path $Directory | Out-Null
    foreach ($name in @($manifest) + $names) {
        $uri = "https://github.com/Gigiutis/StandbyLens/releases/download/$Tag/$name"
        Write-Host "Downloading public asset $name"
        Invoke-WebRequest -Uri $uri -OutFile (Join-Path $Directory $name) -MaximumRetryCount 4 -RetryIntervalSec 5
    }
}
$manifestPath = Join-Path $Directory $manifest
if ((Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash -ne $ManifestHash) { throw 'Checksum manifest does not match the build' }
$lines = @(Get-Content -LiteralPath $manifestPath)
if ($lines.Count -ne $names.Count) { throw 'Unexpected manifest size' }
foreach ($name in $names) {
    $path = Join-Path $Directory $name
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($lines -cnotcontains "$hash  $name") { throw "SHA256 mismatch for $name" }
    Write-Host "Verified SHA256 $hash  $name"
}
if ($Smoke) {
    $work = Join-Path $Directory ("Extracted app " + [guid]::NewGuid().ToString('N'))
    Expand-Archive -LiteralPath (Join-Path $Directory $names[0]) -DestinationPath $work
    foreach ($item in @('StandbyLens.exe','README.md','LICENSE','THIRD-PARTY.txt','licenses')) {
        if (!(Test-Path -LiteralPath (Join-Path $work $item))) { throw "Package missing $item" }
    }
    & "$PSScriptRoot/Smoke.ps1" -Executable (Join-Path $work 'StandbyLens.exe')
    $source = Join-Path $Directory ("Extracted source " + [guid]::NewGuid().ToString('N'))
    Expand-Archive -LiteralPath (Join-Path $Directory $names[1]) -DestinationPath $source
    foreach ($item in @('src/StandbyLens.csproj','fixtures/standby.xml','tests/Program.cs','.github/workflows/windows.yml','LICENSE')) {
        if (!(Test-Path -LiteralPath (Join-Path $source $item))) { throw "Source missing $item" }
    }
}
