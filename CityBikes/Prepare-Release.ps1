[CmdletBinding()]
param([switch]$Archive)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'LocalBuildFiles.ps1')
$releaseProject = [IO.Path]::GetFullPath($PSScriptRoot)
$releaseRepo = Split-Path $releaseProject -Parent
$releaseBuild = Join-Path $releaseProject 'artifacts\local-mods\BikesharePrototype'
$releaseRoot = Join-Path $releaseProject ('artifacts\release\' + [guid]::NewGuid().ToString('N'))
$releaseStage = Join-Path $releaseRoot 'City Bikes'
$releaseFiles = @(Get-CityBikesRuntimeFiles)
$releaseLicense = Join-Path $releaseRepo 'LICENSE'
$releaseDocs = @('docs\PLAYER_GUIDE.md', 'docs\ARTWORK.md', 'CHANGELOG.md')
$releaseFlavor = Join-Path $releaseBuild 'build-flavor.txt'
if (-not (Test-Path -LiteralPath $releaseFlavor -PathType Leaf) -or
    (Get-Content -LiteralPath $releaseFlavor -Raw).Trim() -cne 'Release-Public') {
    throw 'Release staging requires a successful public Release build.'
}
if ($Archive -and -not (Test-Path -LiteralPath $releaseLicense -PathType Leaf)) {
    throw 'License is pending. Only local staging is available; no distribution archive was created.'
}
# Compile from the exact files recorded in the manifest. Keep the snapshot outside the
# working project so concurrent staging runs and uncommitted edits cannot mix their outputs.
$releaseSource = & git -C $releaseRepo -c core.quotepath=false ls-files --cached --others --exclude-standard
if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate the release source tree.' }
$snapshot = Join-Path $releaseRepo ('artifacts\release-sources\' + (Split-Path $releaseRoot -Leaf))
$releaseSourceHashes = foreach ($relative in ($releaseSource | Sort-Object -Unique)) {
    $sourceFile = Join-Path $releaseRepo $relative
    if (-not (Test-Path -LiteralPath $sourceFile -PathType Leaf)) { continue }
    $copy = Join-Path $snapshot $relative
    [IO.Directory]::CreateDirectory((Split-Path $copy -Parent)) | Out-Null
    [IO.File]::Copy($sourceFile,$copy)
    [pscustomobject]@{ file = $relative; sha256 = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash }
}
$releaseRepo = $snapshot
$releaseLicense = Join-Path $snapshot 'LICENSE'
if ($Archive -and -not (Test-Path -LiteralPath $releaseLicense -PathType Leaf)) { throw 'Snapshot license missing.' }
$releaseBuild = Join-Path $snapshot 'CityBikes\artifacts\local-mods\BikesharePrototype'
& dotnet build (Join-Path $snapshot 'CityBikes\CityBikes.csproj') -c Release --maxcpucount:1 -p:CityBikesDevelopment=false
if ($LASTEXITCODE -ne 0) { throw 'Release snapshot build failed.' }
if ((Get-Content -LiteralPath (Join-Path $releaseBuild 'build-flavor.txt') -Raw).Trim() -cne 'Release-Public') {
    throw 'Snapshot build did not produce a public Release.'
}
Assert-CityBikesRuntimeFiles -BuildPath $releaseBuild -Files $releaseFiles
foreach ($releaseDoc in $releaseDocs) {
    if (-not (Test-Path -LiteralPath (Join-Path $releaseRepo $releaseDoc) -PathType Leaf)) {
        throw "Required package documentation missing: $releaseDoc"
    }
}
New-Item -ItemType Directory -Path (Join-Path $releaseStage 'Icons') -Force | Out-Null
foreach ($releaseFile in $releaseFiles) {
    Copy-Item -LiteralPath (Join-Path $releaseBuild $releaseFile) -Destination (Join-Path $releaseStage $releaseFile)
}
foreach ($releaseDoc in $releaseDocs) {
    Copy-Item -LiteralPath (Join-Path $releaseRepo $releaseDoc) -Destination $releaseStage
}
if (Test-Path -LiteralPath $releaseLicense -PathType Leaf) {
    Copy-Item -LiteralPath $releaseLicense -Destination $releaseStage
}
@'
City Bikes - local mod installation

Close Cities: Skylines II. Extract the City Bikes folder into:
%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods
Keep the DLLs, UI module and Icons folder together. Keep only one installed copy.
Back up your city before updating; enable City Bikes in the playset and restart.
Tested with game version 1.6.4f1. See PLAYER_GUIDE.md and ARTWORK.md.
Support: https://github.com/mayor-modder/Cities2-CityBikeshare/issues
'@ | Set-Content -LiteralPath (Join-Path $releaseStage 'INSTALL.txt') -Encoding utf8
$releaseManifest = Get-ChildItem -LiteralPath $releaseStage -File -Recurse | ForEach-Object {
    [pscustomobject]@{ file = $_.FullName.Substring($releaseStage.Length + 1).Replace('\','/');
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash; bytes = $_.Length }
}
$releaseManifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $releaseRoot 'package-manifest.json') -Encoding utf8
$releaseSourceHashes | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $releaseRoot 'source-manifest.json') -Encoding utf8
if ($Archive) {
    $releaseZip = Join-Path $releaseRoot 'City-Bikes.zip'
    Compress-Archive -LiteralPath $releaseStage -DestinationPath $releaseZip
    Write-Output "Created distribution archive: $releaseZip"
} else {
    Write-Output 'Local staging only. Licensing, reviewed source commit and exact-package playtesting must be complete before publication.'
}
Write-Output "Staged files: $releaseStage"
