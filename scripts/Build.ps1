# PowerShell 7. Build, test and verify the actual archives. No publishing from this script.
param([string] $OutputRoot = 'artifacts')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows) { throw 'Run the packaging and executable smoke checks on Windows x64.' }
Set-Location (Split-Path $PSScriptRoot)
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
function Invoke-DotnetTool([string[]] $Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE" }
}
$version = ([xml](Get-Content -Raw Directory.Build.props)).Project.PropertyGroup.Version
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-rc\.[0-9]+)?$') { throw 'Unexpected version' }
$tag = "v$version"
$root = Join-Path $OutputRoot $tag
if (Test-Path $root) { throw "Output already exists. Use -OutputRoot with a fresh directory." }
$stage = Join-Path $root 'portable'
$out = Join-Path $root 'out'
New-Item -ItemType Directory -Path $stage,$out | Out-Null
Invoke-DotnetTool @('restore','tests/StandbyLens.Tests.csproj','--locked-mode')
Invoke-DotnetTool @('build','tests/StandbyLens.Tests.csproj','-c','Release','--no-restore')
Invoke-DotnetTool @('tests/bin/Release/net10.0/StandbyLens.Tests.dll')
Invoke-DotnetTool @('src/bin/Release/net10.0/StandbyLens.dll','--self-test')
Invoke-DotnetTool @('publish','src/StandbyLens.csproj','-c','Release','-r','win-x64','--self-contained','true',
    '--no-restore','-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true','-p:DebugType=None','-p:DebugSymbols=false','-o',$stage)
Copy-Item -LiteralPath 'README.md','LICENSE','docs/THIRD-PARTY.txt' -Destination $stage
$licenses = Join-Path $stage 'licenses'
New-Item -ItemType Directory -Path $licenses | Out-Null
$cache = (Get-Content -Raw src/obj/project.assets.json | ConvertFrom-Json -AsHashtable).project.restore.packagesPath
foreach ($package in @('microsoft.netcore.app.runtime.win-x64/10.0.16','system.diagnostics.eventlog/10.0.16',
    'skiasharp.nativeassets.win32/2.88.9','harfbuzzsharp.nativeassets.win32/8.3.1.1','avalonia.angle.windows.natives/2.1.25547.20250602')) {
    $notices = @(Get-ChildItem -LiteralPath (Join-Path $cache $package) -File |
        Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(.txt)?$' })
    if (!$notices.Count) { throw "Could not find notices for $package" }
    foreach ($file in $notices) {
        $target = ($package -replace '/', '-') + '-' + $file.Name
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $licenses $target)
    }
}
$portable = "StandbyLens-$tag-win-x64.zip"
$source = "StandbyLens-$tag-source.zip"
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath (Join-Path $out $portable) -CompressionLevel Optimal
# Always archive the reviewed commit, never local files, diagnostics or a working directory.
$sourcePath = Join-Path $out $source
& git archive --format=zip "--output=$sourcePath" HEAD
if ($LASTEXITCODE -ne 0) { throw 'Source archive failed. Run in a clean Git checkout.' }
$lines = foreach ($name in @($portable,$source)) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $out $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name"
}
$manifest = Join-Path $out 'SHA256SUMS.txt'
$lines | Set-Content -LiteralPath $manifest -Encoding ascii
$manifestHash = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash.ToLowerInvariant()
& "$PSScriptRoot/Verify.ps1" -Tag $tag -Directory $out -ManifestHash $manifestHash -Smoke
if ($env:GITHUB_OUTPUT) {
    "tag=$tag" | Add-Content $env:GITHUB_OUTPUT
    "manifest=$manifestHash" | Add-Content $env:GITHUB_OUTPUT
    "out=$out" | Add-Content $env:GITHUB_OUTPUT
}
Write-Host "Manifest SHA256 $manifestHash"
