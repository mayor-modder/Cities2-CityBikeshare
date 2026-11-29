$ErrorActionPreference='Stop'
$bikeProject=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$bikeBuild=Join-Path $bikeProject 'CityBikes/artifacts/local-mods/BikesharePrototype'
$bikeInstaller=Join-Path $bikeProject 'CityBikes/Install-Local.ps1'
. (Join-Path $bikeProject 'CityBikes/LocalBuildFiles.ps1')
$bikeScratch=Join-Path $bikeProject ('CityBikes/artifacts/naming-installer/'+[guid]::NewGuid().ToString('N'))
$bikeMods=Join-Path $bikeScratch 'Mods'
New-Item -ItemType Directory -Path $bikeMods -Force | Out-Null
$bikeOld=Join-Path $bikeMods 'bikeshareprototype'
$bikeNew=Join-Path $bikeMods 'City Bikes'
New-Item -ItemType Directory -Path $bikeOld | Out-Null
$bikeLegacyDll=Join-Path $bikeOld 'bikeshareprototype.dll'
$bikeFixture=Join-Path $bikeScratch 'Legacy.cs'
'internal class Legacy {}' | Set-Content -LiteralPath $bikeFixture
$bikeCompiler=Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
if (-not (Test-Path -LiteralPath $bikeCompiler)) {
    $bikeCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
& $bikeCompiler /nologo /target:library "/out:$bikeLegacyDll" $bikeFixture
if ($LASTEXITCODE -ne 0 -or [Reflection.AssemblyName]::GetAssemblyName($bikeLegacyDll).Name -cne 'bikeshareprototype') { throw 'Expected a legacy assembly with lowercase metadata.' }
$bikeOriginalHash=(Get-FileHash -LiteralPath $bikeLegacyDll).Hash
$bikeBuildHash=(Get-FileHash -LiteralPath (Join-Path $bikeBuild 'BikesharePrototype.dll')).Hash
$bikeMessages=@(& $bikeInstaller -ModsRoot $bikeMods -Replace)
$bikeBackupMessage=$bikeMessages | Where-Object { $_ -like 'Preserved the previous City Bikes build at *' }
$bikeBackupRoot=$bikeBackupMessage.Substring('Preserved the previous City Bikes build at '.Length)
if ((Get-FileHash -LiteralPath (Join-Path $bikeBackupRoot 'bikeshareprototype/bikeshareprototype.dll')).Hash -ne $bikeOriginalHash) { throw 'Migration must preserve the exact legacy assembly in the backup.' }
if (-not (Test-Path -LiteralPath $bikeNew) -or (Test-Path -LiteralPath $bikeOld)) { throw 'Skyve must see one City Bikes folder and no old prototype folder after migration.' }
if ((Get-FileHash -LiteralPath (Join-Path $bikeNew 'BikesharePrototype.dll')).Hash -ne $bikeBuildHash) { throw 'Migration must install the current assembly.' }
if (@(Get-ChildItem -LiteralPath (Join-Path $bikeNew 'Icons') -Filter '*.svg').Count -ne 6) { throw 'Migration lost menu artwork.' }
& $bikeInstaller -ModsRoot $bikeMods -Replace
if (@(Get-ChildItem -LiteralPath $bikeMods -Directory).Count -ne 1) { throw 'Repeated install created another loadable mod copy.' }
Copy-Item -LiteralPath $bikeBuild -Destination $bikeOld -Recurse
$bikeRejected=$false
try { & $bikeInstaller -ModsRoot $bikeMods -Replace } catch { $bikeRejected=$true }
if (-not $bikeRejected -or -not (Test-Path -LiteralPath $bikeNew) -or -not (Test-Path -LiteralPath $bikeOld)) { throw 'Conflicting installations must stop without modifying either folder.' }
$bikeFresh=Join-Path $bikeScratch 'FreshMods'
& $bikeInstaller -ModsRoot ($bikeFresh + '\') -Replace
if (-not (Test-Path -LiteralPath (Join-Path $bikeFresh 'City Bikes/BikesharePrototype.dll'))) { throw 'A fresh install must use the City Bikes folder.' }
$bikeDisabled=Join-Path $bikeScratch 'DisabledMods'
New-Item -ItemType Directory -Path $bikeDisabled | Out-Null
Copy-Item -LiteralPath $bikeBuild -Destination (Join-Path $bikeDisabled '.bikeshareprototype') -Recurse
& $bikeInstaller -ModsRoot $bikeDisabled -Replace
if (-not (Test-Path -LiteralPath (Join-Path $bikeDisabled '.City Bikes')) -or (Test-Path -LiteralPath (Join-Path $bikeDisabled 'City Bikes'))) { throw 'Migration must preserve disabled folder state.' }
$bikeCopyFailure = Join-Path $bikeScratch 'CopyFailureMods'
New-Item -ItemType Directory -Path $bikeCopyFailure | Out-Null
$bikeFailedLegacy = Join-Path $bikeCopyFailure 'bikeshareprototype'
Copy-Item -LiteralPath (Join-Path $bikeBackupRoot 'bikeshareprototype') -Destination $bikeFailedLegacy -Recurse
'Original file that conflicts with the packaged artwork directory' |
    Set-Content -LiteralPath (Join-Path $bikeFailedLegacy 'Icons')
$bikeRejected = $false
try { & $bikeInstaller -ModsRoot $bikeCopyFailure -Replace } catch { $bikeRejected = $true }
if (-not $bikeRejected -or (Test-Path -LiteralPath (Join-Path $bikeCopyFailure 'City Bikes')) -or
    -not (Test-Path -LiteralPath (Join-Path $bikeFailedLegacy 'Icons') -PathType Leaf) -or
    (Get-FileHash -LiteralPath (Join-Path $bikeFailedLegacy 'bikeshareprototype.dll')).Hash -ne $bikeOriginalHash -or
    @(Get-ChildItem -LiteralPath $bikeCopyFailure -Directory -Force).Count -ne 1) {
    throw 'A replacement staging failure must preserve the original mod and leave no partial install.'
}
$bikeIncomplete = New-Item -ItemType Directory -Path (Join-Path $bikeScratch 'IncompleteBuild')
Copy-Item -LiteralPath (Join-Path $bikeBuild 'BikesharePrototype.dll') -Destination $bikeIncomplete.FullName
$bikeRejected = $false
$bikeIncompleteTarget = Join-Path $bikeScratch 'IncompleteMods'
try { & $bikeInstaller -ModsRoot $bikeIncompleteTarget -BuildPath $bikeIncomplete.FullName -Replace } catch { $bikeRejected = $true }
if (-not $bikeRejected -or (Test-Path -LiteralPath $bikeIncompleteTarget)) {
    throw 'An assembly-only build must be rejected before creating the Mods folder.'
}
Copy-Item -LiteralPath $bikeBuild -Destination (Join-Path $bikeScratch 'RelativeBuild') -Recurse
Push-Location -LiteralPath $bikeScratch
try {
    & $bikeInstaller -ModsRoot 'RelativeMods' -BuildPath 'RelativeBuild' -Replace
    if (-not (Test-Path -LiteralPath 'RelativeMods/City Bikes/bikeshareprototype.mjs')) {
        throw 'Relative arguments must resolve from the current PowerShell location.'
    }
} finally { Pop-Location }

$bikeInterrupted = New-Item -ItemType Directory -Path (Join-Path $bikeScratch 'InterruptedMods')
$bikePartialSwap = New-Item -ItemType Directory -Path (Join-Path $bikeInterrupted.FullName ('.CityBikes-install-' + [guid]::NewGuid().ToString('N')))
$bikeSavedLegacy = Join-Path $bikeBackupRoot 'bikeshareprototype'
Copy-Item -LiteralPath $bikeSavedLegacy -Destination (Join-Path $bikePartialSwap.FullName 'previous') -Recurse
Copy-Item -LiteralPath $bikeBuild -Destination (Join-Path $bikePartialSwap.FullName 'replacement') -Recurse
@{ original = '.bikeshareprototype'; target = '.City Bikes'; backup = $bikeSavedLegacy
   backupManifest = @{ 'bikeshareprototype.dll' = $bikeOriginalHash } } | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $bikePartialSwap.FullName 'transaction.json')
& $bikeInstaller -ModsRoot $bikeInterrupted.FullName -Replace
if (-not (Test-Path -LiteralPath (Join-Path $bikeInterrupted.FullName '.City Bikes/BikesharePrototype.dll')) -or
    (Test-Path -LiteralPath (Join-Path $bikeInterrupted.FullName 'City Bikes')) -or
    (Test-Path -LiteralPath $bikePartialSwap.FullName)) {
    throw 'An interrupted migration must resume from the original disabled installation.'
}

$bikeCommittedSwap = New-Item -ItemType Directory -Path (Join-Path $bikeInterrupted.FullName ('.CityBikes-install-' + [guid]::NewGuid().ToString('N')))
Copy-Item -LiteralPath $bikeSavedLegacy -Destination (Join-Path $bikeCommittedSwap.FullName 'previous') -Recurse
@{
    original = '.bikeshareprototype'
    target = '.City Bikes'
    backup = $bikeSavedLegacy
    backupManifest = @{ 'bikeshareprototype.dll' = $bikeOriginalHash }
    replacementManifest = Get-CityBikesBuildManifest -BuildPath $bikeBuild
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bikeCommittedSwap.FullName 'transaction.json')
$bikeCommittedUI = Join-Path $bikeInterrupted.FullName '.City Bikes/bikeshareprototype.mjs'
Set-Content -LiteralPath $bikeCommittedUI -Value 'Incomplete activation'
$bikeRejected = $false
try { & $bikeInstaller -ModsRoot $bikeInterrupted.FullName } catch { $bikeRejected = $_.Exception.Message -like '*Cannot verify the activated mod*' }
if (-not $bikeRejected -or -not (Test-Path -LiteralPath (Join-Path $bikeCommittedSwap.FullName 'previous'))) {
    throw 'A damaged activated folder must leave the original parked directory available for recovery.'
}
Copy-Item -LiteralPath (Join-Path $bikeBuild 'bikeshareprototype.mjs') -Destination $bikeCommittedUI -Force
$bikeParkedFile = Join-Path $bikeCommittedSwap.FullName 'previous/bikeshareprototype.dll'
$bikeParkedLock = [IO.File]::Open($bikeParkedFile, [IO.FileMode]::Open, [IO.FileAccess]::Read,
    [IO.FileShare]::ReadWrite)
try {
    $bikeRejected = $false
    try { & $bikeInstaller -ModsRoot $bikeInterrupted.FullName } catch { $bikeRejected = $true }
    if (-not $bikeRejected -or -not (Test-Path -LiteralPath (Join-Path $bikeCommittedSwap.FullName 'transaction.json'))) {
        throw 'Locked original files must preserve transaction metadata for the next attempt.'
    }
} finally { $bikeParkedLock.Dispose() }
& $bikeInstaller -ModsRoot $bikeInterrupted.FullName
if ((Test-Path -LiteralPath $bikeCommittedSwap.FullName) -or
    (Get-FileHash -LiteralPath (Join-Path $bikeInterrupted.FullName '.City Bikes/BikesharePrototype.dll')).Hash -ne $bikeBuildHash) {
    throw 'Resuming after activation must keep the completed disabled install.'
}

$bikeMissingTarget = New-Item -ItemType Directory -Path (Join-Path $bikeScratch 'MissingTargetMods')
$bikePartialCleanup = New-Item -ItemType Directory -Path (Join-Path $bikeMissingTarget.FullName ('.CityBikes-install-' + [guid]::NewGuid().ToString('N')))
New-Item -ItemType Directory -Path (Join-Path $bikePartialCleanup.FullName 'previous') | Out-Null
@{
    original = '.bikeshareprototype'
    target = '.City Bikes'
    backup = $bikeSavedLegacy
    backupManifest = @{ 'bikeshareprototype.dll' = $bikeOriginalHash }
    replacementManifest = Get-CityBikesBuildManifest -BuildPath $bikeBuild
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bikePartialCleanup.FullName 'transaction.json')
Set-Content -LiteralPath (Join-Path $bikePartialCleanup.FullName 'activated') -Value 'verified' -NoNewline
$bikeRejected = $false
try { & $bikeInstaller -ModsRoot $bikeMissingTarget.FullName } catch { $bikeRejected = $_.Exception.Message -like '*Use -Replace*' }
$bikeRestoredDll = Join-Path $bikeMissingTarget.FullName '.bikeshareprototype/bikeshareprototype.dll'
if (-not $bikeRejected -or -not (Test-Path -LiteralPath $bikeRestoredDll -PathType Leaf) -or
    (Get-FileHash -LiteralPath $bikeRestoredDll).Hash -ne $bikeOriginalHash) {
    throw 'Incomplete parked originals must recover from the exact verified backup.'
}

$bikeRestoredMods = New-Item -ItemType Directory -Path (Join-Path $bikeScratch 'RestoredMods')
$bikePendingCleanup = New-Item -ItemType Directory -Path (Join-Path $bikeRestoredMods.FullName ('.CityBikes-install-' + [guid]::NewGuid().ToString('N')))
New-Item -ItemType Directory -Path (Join-Path $bikePendingCleanup.FullName 'previous') | Out-Null
Copy-Item -LiteralPath $bikeSavedLegacy -Destination (Join-Path $bikeRestoredMods.FullName '.City Bikes') -Recurse
@{
    original = '.City Bikes'
    target = '.City Bikes'
    backup = $bikeSavedLegacy
    backupManifest = @{ 'bikeshareprototype.dll' = $bikeOriginalHash }
    replacementManifest = Get-CityBikesBuildManifest -BuildPath $bikeBuild
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bikePendingCleanup.FullName 'transaction.json')
foreach ($bikeMarker in 'activated', 'restoring') {
    Set-Content -LiteralPath (Join-Path $bikePendingCleanup.FullName $bikeMarker) -Value 'verified' -NoNewline
}
$bikeRejected = $false
try { & $bikeInstaller -ModsRoot $bikeRestoredMods.FullName } catch { $bikeRejected = $_.Exception.Message -like '*Use -Replace*' }
if (-not $bikeRejected -or (Test-Path -LiteralPath $bikePendingCleanup.FullName) -or
    (Get-FileHash -LiteralPath (Join-Path $bikeRestoredMods.FullName '.City Bikes/bikeshareprototype.dll')).Hash -ne $bikeOriginalHash) {
    throw 'A rollback interrupted during cleanup must recognize and preserve the restored original.'
}

$bikeAlias = New-Item -ItemType Junction -Path (Join-Path $bikeScratch 'ModsAlias') -Target $bikeInterrupted.FullName
$bikePhysicalLock = [IO.File]::Open((Join-Path $bikeInterrupted.FullName '.CityBikes-install.lock'),
    [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    $bikeRejected = $false
    try { & $bikeInstaller -ModsRoot $bikeAlias.FullName } catch { $bikeRejected = $_.Exception.Message -like '*Could not lock*' }
    if (-not $bikeRejected) { throw 'A junction alias must contend for the same physical Mods lock.' }
} finally { $bikePhysicalLock.Dispose() }

$bikeDefaultFixture = New-Item -ItemType Directory -Path (Join-Path $bikeScratch 'DefaultBuildFixture')
Copy-Item -LiteralPath $bikeInstaller, (Join-Path $bikeProject 'CityBikes/LocalBuildFiles.ps1') -Destination $bikeDefaultFixture.FullName
$bikeUnmarked = Join-Path $bikeDefaultFixture.FullName 'artifacts/local-mods/BikesharePrototype'
foreach ($bikeFile in (Get-CityBikesRuntimeFiles -WindowsOnly)) {
    $bikeCopy = Join-Path $bikeUnmarked $bikeFile
    New-Item -ItemType Directory -Path (Split-Path $bikeCopy -Parent) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $bikeBuild $bikeFile) -Destination $bikeCopy
}
$bikeRejected = $false
try {
    & (Join-Path $bikeDefaultFixture.FullName 'Install-Local.ps1') -ModsRoot (Join-Path $bikeScratch 'UnmarkedDefaultMods')
} catch { $bikeRejected = $_.Exception.Message -like '*completion marker*' }
if (-not $bikeRejected) { throw 'The default build path must contain a completion marker.' }
& $bikeInstaller -BuildPath $bikeUnmarked -ModsRoot (Join-Path $bikeScratch 'StandalonePackageMods')
Write-Output 'PASS: migration, exact payload, idempotence, conflicts, fresh and disabled installs, failed-copy isolation, incomplete package and default marker checks, relative paths, interrupted swaps, cleanup recovery and alias locking.'
