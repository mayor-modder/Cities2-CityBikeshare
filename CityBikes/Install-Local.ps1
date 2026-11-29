[CmdletBinding()]
param([switch]$Replace,[string]$ModsRoot,[string]$BuildPath)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'LocalBuildFiles.ps1')
if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
    throw 'Close Cities: Skylines II before installing this local playtest build.'
}

function Resolve-CityBikesInstallPath {
    param([string]$Path)

    $pathProvider = $null
    $pathDrive = $null
    $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath(
        $Path, [ref]$pathProvider, [ref]$pathDrive)
    if ($pathProvider.Name -ne 'FileSystem') { throw 'City Bikes install paths must use the filesystem provider.' }
    return [IO.Path]::GetFullPath($resolved)
}

function Get-CityBikesInstallBuild {
    param([string]$CustomPath)

    $defaultBuild = Join-Path $PSScriptRoot 'artifacts\local-mods\BikesharePrototype'
    $source = if ($CustomPath) { Resolve-CityBikesInstallPath $CustomPath } else { $defaultBuild }
    $assembly = Join-Path $source 'BikesharePrototype.dll'
    if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) {
        throw 'No installable artifact exists. Run dotnet build -c Release first.'
    }
    if ([Reflection.AssemblyName]::GetAssemblyName($assembly).Name -cne 'BikesharePrototype') {
        throw 'Unexpected assembly in City Bikes build output.'
    }
    $required = @(Get-CityBikesRuntimeFiles -WindowsOnly)
    $flavorPath = Join-Path $source 'build-flavor.txt'
    $flavor = Get-Item -LiteralPath $flavorPath -ErrorAction SilentlyContinue
    if ($source.TrimEnd('\') -ieq $defaultBuild -and
        (-not $flavor -or (Get-Content -LiteralPath $flavorPath -Raw).Trim() -cnotmatch '^.+-(Public|Development)$')) {
        throw 'Default City Bikes build output has no valid completion marker. Finish the build before installing.'
    }
    Assert-CityBikesRuntimeFiles -BuildPath $source -Files $required
    $manifest = Get-CityBikesBuildManifest -BuildPath $source
    foreach ($file in $required) {
        if (-not $manifest.ContainsKey($file)) {
            throw "Build changed during verification. Required output is missing: $file"
        }
    }
    return [pscustomobject]@{
        Source = $source
        RuntimeFiles = $required
        Manifest = $manifest
        FlavorPath = $flavorPath
        FlavorStamp = $flavor.LastWriteTimeUtc
    }
}

function Clear-CityBikesInstallStaging {
    param([string]$Path, [string]$ModsRoot)

    $stage = Get-Item -LiteralPath $Path -Force
    if (-not $stage.PSIsContainer -or $stage.Name -notmatch '^\.CityBikes-install-[a-f0-9]{32}$' -or
        ($stage.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        -not $stage.Parent.FullName.TrimEnd('\').Equals($ModsRoot.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Installation staging changed or escaped the local Mods folder.'
    }
    $parked = Join-Path $stage.FullName 'previous'
    if (Test-Path -LiteralPath $parked) { [IO.Directory]::Delete($parked, $true) }
    [IO.Directory]::Delete($stage.FullName, $true)
}

function Write-CityBikesInstallState {
    param([string]$Path, [string]$Content)

    $bytes = [Text.Encoding]::UTF8.GetBytes($Content)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Flush($true)
    } finally {
        $stream.Dispose()
    }
}

function Test-CityBikesVerifiedMarker {
    param([string]$Path)

    return (Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-Content -LiteralPath $Path -Raw) -ceq 'verified'
}

function Write-CityBikesVerifiedMarker {
    param([string]$Stage, [string]$Name)

    $marker = Join-Path $Stage $Name
    if (Test-CityBikesVerifiedMarker -Path $marker) { return }
    $pending = Join-Path $Stage ('marker-' + [guid]::NewGuid().ToString('N'))
    Write-CityBikesInstallState -Path $pending -Content 'verified'
    [IO.File]::Move($pending, $marker)
}

function ConvertFrom-CityBikesInstallManifest {
    param($Properties)

    $files = @{}
    foreach ($property in $Properties.PSObject.Properties) {
        $files.Add($property.Name, $property.Value)
    }
    return $files
}

function Restore-CityBikesInstallSwap {
    param([string]$ModsRoot, [string[]]$ModNames)

    if (-not (Test-Path -LiteralPath $ModsRoot -PathType Container)) { return }
    foreach ($stage in Get-ChildItem -LiteralPath $ModsRoot -Directory -Force) {
        if ($stage.Name -notmatch '^\.CityBikes-install-[a-f0-9]{32}$') { continue }
        if ($stage.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Installation staging cannot be a directory link: $($stage.FullName)"
        }
        $previous = Join-Path $stage.FullName 'previous'
        $recordPath = Join-Path $stage.FullName 'transaction.json'
        if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) {
            if (Test-Path -LiteralPath $previous) {
                throw "Missing interrupted install record. The original remains at $previous."
            }
            continue
        }
        if (Test-Path -LiteralPath $previous) {
            $record = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
            $expectedTarget = if ($record.original -like '.*') { '.City Bikes' } else { 'City Bikes' }
            if ($record.original -notin $ModNames -or $record.target -ne $expectedTarget) {
                throw "Invalid interrupted install record. The original is preserved at $previous."
            }
            $original = Join-Path $ModsRoot $record.original
            $target = Join-Path $ModsRoot $record.target
            $savedFiles = ConvertFrom-CityBikesInstallManifest $record.backupManifest
            if ((Test-CityBikesVerifiedMarker -Path (Join-Path $stage.FullName 'restoring')) -and
                (Test-Path -LiteralPath $original)) {
                if (($original -ine $target -and (Test-Path -LiteralPath $target)) -or
                    -not (Test-CityBikesBuildManifest -Manifest $savedFiles -TargetPath $original -Exact)) {
                    throw "Cannot verify the restored original. The interrupted installation remains at $($stage.FullName)."
                }
            } elseif (Test-Path -LiteralPath $target) {
                if ((Test-Path -LiteralPath (Join-Path $stage.FullName 'replacement')) -or
                    ($original -ine $target -and (Test-Path -LiteralPath $original))) {
                    throw "Cannot recover an interrupted swap because a mod folder already exists. The original is preserved at $previous."
                }
                $installedFiles = ConvertFrom-CityBikesInstallManifest $record.replacementManifest
                if (-not $record.backup -or
                    -not (Test-CityBikesBuildManifest -Manifest $savedFiles -TargetPath $record.backup -Exact)) {
                    throw "Cannot verify the backup for the activated mod. The original is preserved at $previous."
                }
                if (-not (Test-CityBikesBuildManifest -Manifest $installedFiles -TargetPath $target -Exact)) {
                    throw "Cannot verify the activated mod. The original remains at $previous."
                }
                Write-CityBikesVerifiedMarker -Stage $stage.FullName -Name 'activated'
            } else {
                if (Test-Path -LiteralPath $original) {
                    throw "Cannot restore the original folder because its name is in use. The original remains at $previous."
                }
                $restoreFrom = $previous
                if (-not (Test-CityBikesBuildManifest -Manifest $savedFiles -TargetPath $previous -Exact)) {
                    $activated = Join-Path $stage.FullName 'activated'
                    if (-not (Test-CityBikesVerifiedMarker -Path $activated) -or -not $record.backup -or
                        -not (Test-CityBikesBuildManifest -Manifest $savedFiles -TargetPath $record.backup -Exact)) {
                        throw "Cannot verify the parked original. It remains available at $previous."
                    }
                    $remainingFiles = Get-CityBikesBuildManifest -BuildPath $previous
                    if ($remainingFiles.Count -gt 0 -and
                        -not (Test-CityBikesBuildManifest -Manifest $remainingFiles -TargetPath $record.backup)) {
                        throw "The parked original contains changed files. It remains available at $previous."
                    }
                    $restoreFrom = Join-Path $stage.FullName ('restore-' + [guid]::NewGuid().ToString('N'))
                    Copy-Item -LiteralPath $record.backup -Destination $restoreFrom -Recurse -Force
                    if (-not (Test-CityBikesBuildManifest -Manifest $savedFiles -TargetPath $restoreFrom -Exact)) {
                        throw 'Restoration files do not match the verified backup.'
                    }
                    Write-CityBikesVerifiedMarker -Stage $stage.FullName -Name 'restoring'
                }
                if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
                    throw 'Close Cities: Skylines II before recovering the interrupted installation.'
                }
                [IO.Directory]::Move($restoreFrom, $original)
                if (-not (Test-CityBikesBuildManifest -Manifest $savedFiles -TargetPath $original -Exact)) {
                    throw 'The restored City Bikes folder does not match its backup manifest.'
                }
                Write-Output "Restored an interrupted City Bikes installation at $original"
            }
        }
        Clear-CityBikesInstallStaging -Path $stage.FullName -ModsRoot $ModsRoot
    }
}

$bikeModsRoot = $ModsRoot
if (-not $bikeModsRoot) { $bikeModsRoot = [Environment]::GetEnvironmentVariable('CSII_LOCALMODSPATH', 'User') }
if (-not $bikeModsRoot) {
    $bikeLocal = [Environment]::GetFolderPath('LocalApplicationData')
    $bikeModsRoot = Join-Path $bikeLocal '..\LocalLow\Colossal Order\Cities Skylines II\Mods'
}
$bikeModsRoot = Resolve-CityBikesInstallPath $bikeModsRoot
$bikeRootPrefix = $bikeModsRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar

$bikeNames = @('City Bikes', '.City Bikes', 'bikeshareprototype', '.bikeshareprototype')
$bikeBuild = $null
if (-not (Test-Path -LiteralPath $bikeModsRoot -PathType Container)) {
    $bikeBuild = Get-CityBikesInstallBuild -CustomPath $BuildPath
    New-Item -ItemType Directory -Path $bikeModsRoot | Out-Null
}
try {
    $bikeLock = [IO.File]::Open((Join-Path $bikeModsRoot '.CityBikes-install.lock'),
        [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
} catch [IO.IOException] {
    throw "Could not lock the local Mods folder for installation. $($_.Exception.Message)"
}
try {
    Restore-CityBikesInstallSwap -ModsRoot $bikeModsRoot -ModNames $bikeNames

    if (-not $bikeBuild) { $bikeBuild = Get-CityBikesInstallBuild -CustomPath $BuildPath }
    $bikeSource = $bikeBuild.Source
    $bikeBuildManifest = $bikeBuild.Manifest

    $bikeCandidates = $bikeNames | ForEach-Object {
        $bikeCandidate = [IO.Path]::GetFullPath((Join-Path $bikeModsRoot $_))
        if (-not $bikeCandidate.StartsWith($bikeRootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Install target escaped the local Mods folder.'
        }
        if (Test-Path -LiteralPath $bikeCandidate) { $bikeCandidate }
    }
    if (@($bikeCandidates).Count -gt 1) { throw 'Multiple City Bikes/prototype installations exist. Refusing to modify either copy.' }
    $bikeExisting = @($bikeCandidates) | Select-Object -First 1
    $bikeFolder = if ($bikeExisting -and (Split-Path $bikeExisting -Leaf).StartsWith('.')) { '.City Bikes' } else { 'City Bikes' }
    $bikeTarget = [IO.Path]::GetFullPath((Join-Path $bikeModsRoot $bikeFolder))
    $bikeBackupMod = $null
    $bikeBackupManifest = @{}
    $bikeMigrating = $false
    if ($bikeExisting) {
        $bikeInstalled = Join-Path $bikeExisting 'bikeshareprototype.dll'
        if (-not (Test-Path -LiteralPath $bikeInstalled) -or
            [Reflection.AssemblyName]::GetAssemblyName($bikeInstalled).Name -ine 'BikesharePrototype') {
            throw 'Refusing to replace a folder that does not contain the expected City Bikes assembly.'
        }
        $bikeMigrating = -not $bikeExisting.Equals($bikeTarget,[StringComparison]::OrdinalIgnoreCase)
        if (-not $bikeMigrating -and (Test-CityBikesBuildManifest -Manifest $bikeBuildManifest -TargetPath $bikeExisting)) {
            Write-Output "Identical City Bikes build is already installed at $bikeTarget"
            return
        }
        if (-not $Replace) { throw "An existing City Bikes installation needs migration or replacement. Use -Replace to back it up and update it while the game is closed." }
        $bikeBackup = Join-Path $PSScriptRoot ('artifacts\backups\' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $bikeBackup | Out-Null
        $bikeBackupManifest = Get-CityBikesBuildManifest -BuildPath $bikeExisting
        Copy-Item -LiteralPath $bikeExisting -Destination $bikeBackup -Recurse -Force
        $bikeBackupMod = Join-Path $bikeBackup (Split-Path $bikeExisting -Leaf)
        if (-not (Test-CityBikesBuildManifest -Manifest $bikeBackupManifest -TargetPath $bikeBackupMod -Exact)) {
            throw 'Previous installation backup verification failed; migration stopped.'
        }
        Write-Output "Preserved the previous City Bikes build at $bikeBackup"
    }
    $bikeReplacementManifest = $bikeBackupManifest.Clone()
    foreach ($bikeRelative in $bikeBuildManifest.Keys) {
        $bikeReplacementManifest[$bikeRelative] = $bikeBuildManifest[$bikeRelative]
    }
    $bikeSwapRoot = [IO.Path]::GetFullPath((Join-Path $bikeModsRoot ('.CityBikes-install-' + [guid]::NewGuid().ToString('N'))))
    if (-not $bikeSwapRoot.StartsWith($bikeRootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Installation staging escaped the local Mods folder.'
    }
    $bikeReplacement = Join-Path $bikeSwapRoot 'replacement'
    $bikePrevious = Join-Path $bikeSwapRoot 'previous'
    $bikePreviousMoved = $false
    $bikeActivated = $false
    $bikeKeepStaging = $false
    New-Item -ItemType Directory -Path $bikeSwapRoot | Out-Null
    try {
        $bikeRecord = @{
            original = if ($bikeExisting) { Split-Path $bikeExisting -Leaf } else { '' }
            target = $bikeFolder
            backup = $bikeBackupMod
            backupManifest = $bikeBackupManifest
            replacementManifest = $bikeReplacementManifest
        } | ConvertTo-Json -Compress
        Write-CityBikesInstallState -Path (Join-Path $bikeSwapRoot 'transaction.json') -Content $bikeRecord
        if ($bikeBackupMod) {
            Copy-Item -LiteralPath $bikeBackupMod -Destination $bikeReplacement -Recurse -Force
        } else {
            New-Item -ItemType Directory -Path $bikeReplacement | Out-Null
        }
        foreach ($bikeRelative in $bikeBuildManifest.Keys) {
            $bikeStagedFile = Join-Path $bikeReplacement $bikeRelative
            New-Item -ItemType Directory -Path (Split-Path $bikeStagedFile -Parent) -Force | Out-Null
            Copy-Item -LiteralPath (Join-Path $bikeSource $bikeRelative) -Destination $bikeStagedFile -Force
        }
        Assert-CityBikesRuntimeFiles -BuildPath $bikeReplacement -Files $bikeBuild.RuntimeFiles
        if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $bikeReplacement 'BikesharePrototype.dll')).Name -cne 'BikesharePrototype') {
            throw 'Unexpected assembly in the staged City Bikes output.'
        }
        if (-not (Test-CityBikesBuildManifest -Manifest $bikeReplacementManifest -TargetPath $bikeReplacement -Exact) -or
            -not (Test-CityBikesBuildManifest -Manifest $bikeBuildManifest -TargetPath $bikeSource -Exact) -or
            $bikeBuild.FlavorStamp -ne (Get-Item -LiteralPath $bikeBuild.FlavorPath -ErrorAction SilentlyContinue).LastWriteTimeUtc) {
            throw 'Build changed during staging. Retry with one complete build.'
        }
        if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
            throw 'Cities: Skylines II opened during staging. Close the game before installing.'
        }
        if ($bikeExisting) {
            [IO.Directory]::Move($bikeExisting, $bikePrevious)
            $bikePreviousMoved = $true
            if (-not (Test-CityBikesBuildManifest -Manifest $bikeBackupManifest -TargetPath $bikePrevious -Exact)) {
                throw 'The installed mod changed during staging. Retry to back up the current files.'
            }
            if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
                throw 'Cities: Skylines II opened during the swap. Restoring the previous installation.'
            }
        }
        # These are same-volume directory moves. An unexpected destination stops the
        # swap instead of merging files into that directory.
        [IO.Directory]::Move($bikeReplacement, $bikeTarget)
        $bikeActivated = $true
        if (-not (Test-CityBikesBuildManifest -Manifest $bikeReplacementManifest -TargetPath $bikeTarget -Exact) -or
            ($bikeBackupMod -and -not (Test-CityBikesBuildManifest -Manifest $bikeBackupManifest -TargetPath $bikeBackupMod -Exact))) {
            throw "Activated files or the backup changed during verification. The installation record remains at $bikeSwapRoot."
        }
        Write-CityBikesVerifiedMarker -Stage $bikeSwapRoot -Name 'activated'
    } catch {
        if ($bikeActivated) {
            $bikeKeepStaging = $true
        } elseif ($bikePreviousMoved) {
            try {
                [IO.Directory]::Move($bikePrevious, $bikeExisting)
            } catch {
                $bikeKeepStaging = $true
                throw "Activation and rollback failed. The original installation is preserved at $bikePrevious. A verified backup is at $bikeBackupMod."
            }
        }
        throw
    } finally {
        if (-not $bikeKeepStaging) {
            try {
                Clear-CityBikesInstallStaging -Path $bikeSwapRoot -ModsRoot $bikeModsRoot
            } catch {
                Write-Warning "Could not remove installation staging at $bikeSwapRoot. $($_.Exception.Message)"
            }
        }
    }
    if ($bikeMigrating) {
        Write-Output "Migrated the local mod folder to $bikeTarget; assembly and save identities are unchanged."
    }
    Write-Output "Installed local playtest build at $bikeTarget. Launch the game, load a separate backup of the existing city, and follow README.md."
} finally {
    $bikeLock.Dispose()
}
