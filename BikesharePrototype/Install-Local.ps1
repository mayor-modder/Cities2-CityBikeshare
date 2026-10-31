[CmdletBinding()]
param([switch]$Replace)

$ErrorActionPreference = 'Stop'
if (Get-Process -Name Cities2 -ErrorAction SilentlyContinue) {
    throw 'Close Cities: Skylines II before installing this local playtest build.'
}

$bikeSource = Join-Path $PSScriptRoot 'artifacts\local-mods\bikeshareprototype'
$bikeAssembly = Join-Path $bikeSource 'bikeshareprototype.dll'
if (-not (Test-Path -LiteralPath $bikeAssembly -PathType Leaf)) {
    throw 'No installable artifact exists. Run dotnet build -c Release first.'
}
$bikeAssemblyName = [Reflection.AssemblyName]::GetAssemblyName($bikeAssembly).Name
if ($bikeAssemblyName -ne 'bikeshareprototype') { throw 'Unexpected assembly in prototype output.' }

$bikeModsRoot = [Environment]::GetEnvironmentVariable('CSII_LOCALMODSPATH', 'User')
if (-not $bikeModsRoot) {
    $bikeLocal = [Environment]::GetFolderPath('LocalApplicationData')
    $bikeModsRoot = Join-Path $bikeLocal '..\LocalLow\Colossal Order\Cities Skylines II\Mods'
}
$bikeModsRoot = [IO.Path]::GetFullPath($bikeModsRoot)
$bikeTarget = [IO.Path]::GetFullPath((Join-Path $bikeModsRoot 'bikeshareprototype'))
if (-not $bikeTarget.StartsWith($bikeModsRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Install target escaped the local Mods folder.'
}
if (Test-Path -LiteralPath $bikeTarget) {
    $bikeInstalled = Join-Path $bikeTarget 'bikeshareprototype.dll'
    if ((Test-Path -LiteralPath $bikeInstalled) -and
        (Get-FileHash -LiteralPath $bikeInstalled).Hash -eq (Get-FileHash -LiteralPath $bikeAssembly).Hash -and
        (Test-Path -LiteralPath (Join-Path $bikeTarget 'bikeshareprototype.mjs')) -and
        (Get-FileHash -LiteralPath (Join-Path $bikeTarget 'bikeshareprototype.mjs')).Hash -eq
        (Get-FileHash -LiteralPath (Join-Path $bikeSource 'bikeshareprototype.mjs')).Hash) {
        Write-Output "Identical prototype build is already installed at $bikeTarget"
        return
    }
    if (-not $Replace) { throw "A different prototype build exists at $bikeTarget. Use -Replace to back it up and replace it while the game is closed." }
    if (-not (Test-Path -LiteralPath $bikeInstalled) -or
        [Reflection.AssemblyName]::GetAssemblyName($bikeInstalled).Name -ne 'bikeshareprototype') {
        throw 'Refusing to replace a folder that does not contain the expected prototype assembly.'
    }
    $bikeBackup = Join-Path $PSScriptRoot ('artifacts\backups\' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $bikeBackup | Out-Null
    Copy-Item -LiteralPath $bikeTarget -Destination $bikeBackup -Recurse
    Write-Output "Preserved the previous prototype build at $bikeBackup"
}
if (-not (Test-Path -LiteralPath $bikeModsRoot)) {
    New-Item -ItemType Directory -Path $bikeModsRoot | Out-Null
}
if (Test-Path -LiteralPath $bikeTarget) {
    Get-ChildItem -LiteralPath $bikeSource | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $bikeTarget -Recurse -Force
    }
} else {
    Copy-Item -LiteralPath $bikeSource -Destination $bikeTarget -Recurse
}
if ((Get-FileHash -LiteralPath (Join-Path $bikeTarget 'bikeshareprototype.dll')).Hash -ne
    (Get-FileHash -LiteralPath $bikeAssembly).Hash) { throw 'Installed DLL hash does not match the built DLL.' }
Write-Output "Installed local playtest build at $bikeTarget. Launch the game, load a test city, and follow README.md."
