$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\CityBikes\LocalBuildFiles.ps1')
$testRoot = Join-Path $PSScriptRoot '..\CityBikes\artifacts\public-presentation\installer-regression'
$sourceRoot = Join-Path $testRoot 'source'
$targetRoot = Join-Path $testRoot 'target'
New-Item -ItemType Directory -Force -Path (Join-Path $sourceRoot 'Icons'), (Join-Path $targetRoot 'Icons') | Out-Null
foreach ($relative in @('mod.dll', 'ui.mjs', 'Icons\station.svg')) {
    Set-Content -LiteralPath (Join-Path $sourceRoot $relative) -Value 'matching build content'
    Copy-Item -LiteralPath (Join-Path $sourceRoot $relative) -Destination (Join-Path $targetRoot $relative) -Force
}
if (-not (Test-CityBikesBuildMatch $sourceRoot $targetRoot -Exact)) { throw 'Identical nested build should match.' }
Set-Content -LiteralPath (Join-Path $sourceRoot 'Icons\station.svg') -Value 'new menu artwork, unchanged DLL'
if (Test-CityBikesBuildMatch $sourceRoot $targetRoot) { throw 'Artwork-only changes must trigger installation.' }
Copy-Item -LiteralPath (Join-Path $sourceRoot 'Icons\station.svg') -Destination (Join-Path $targetRoot 'Icons\station.svg') -Force
if (-not (Test-CityBikesBuildMatch $sourceRoot $targetRoot)) { throw 'Updated nested artwork should match.' }
Set-Content -LiteralPath (Join-Path $targetRoot 'Icons\station.svg') -Value 'incomplete installation'
if (Test-CityBikesBuildMatch $sourceRoot $targetRoot) { throw 'Damaged installed artwork must fail verification.' }
Copy-Item -LiteralPath (Join-Path $sourceRoot 'Icons\station.svg') -Destination (Join-Path $targetRoot 'Icons\station.svg') -Force
$backupOnly = Join-Path $sourceRoot 'deleted-during-staging.txt'
Set-Content -LiteralPath $backupOnly -Value 'An older backup contains a file absent from the active installation.'
try {
    if (-not (Test-CityBikesBuildMatch $targetRoot $sourceRoot)) { throw 'Ordinary build overlays must allow extra installed files.' }
    if (Test-CityBikesBuildMatch $targetRoot $sourceRoot -Exact) { throw 'Exact comparison must detect files deleted after backup.' }
} finally {
    Remove-Item -LiteralPath $backupOnly
}
$snapshot = Get-CityBikesBuildManifest -BuildPath $sourceRoot
Set-Content -LiteralPath (Join-Path $sourceRoot 'ui.mjs') -Value 'A concurrent build changed this module.'
if (-not (Test-CityBikesBuildManifest -Manifest $snapshot -TargetPath $targetRoot) -or
    (Test-CityBikesBuildManifest -Manifest $snapshot -TargetPath $sourceRoot -Exact)) {
    throw 'Manifest verification must identify the exact files from the preflight build.'
}
Write-Output 'PASS: exact file sets, build overlays, artwork-only changes, nested copying and damaged-artwork verification.'
