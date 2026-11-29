function Get-CityBikesRuntimeFiles {
    param([switch]$WindowsOnly)

    'BikesharePrototype.dll', 'BikesharePrototype_win_x86_64.dll', 'bikeshareprototype.mjs'
    if (-not $WindowsOnly) {
        'BikesharePrototype_linux_x86_64.so', 'BikesharePrototype_mac_x86_64.bundle'
    }
    foreach ($artwork in @('small-bicycle-storage', 'medium-bicycle-storage', 'large-bicycle-storage',
            'bicycle-hub', 'large-bicycle-hub', 'underground-bicycle-hub')) {
        "Icons\$artwork.svg"
    }
}

function Assert-CityBikesRuntimeFiles {
    param([string]$BuildPath, [string[]]$Files)

    foreach ($relative in $Files) {
        $entry = Get-Item -LiteralPath (Join-Path $BuildPath $relative) -Force -ErrorAction SilentlyContinue
        if (-not $entry -or $entry.PSIsContainer -or $entry.Length -le 0) {
            throw "Required City Bikes build output is missing or empty: $relative"
        }
    }
}

function Get-CityBikesBuildManifest {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$BuildPath)

    $buildRoot = [IO.Path]::GetFullPath($BuildPath).TrimEnd('\')
    $manifest = @{}
    foreach ($file in Get-ChildItem -LiteralPath $buildRoot -File -Recurse -Force) {
        $relative = $file.FullName.Substring($buildRoot.Length).TrimStart('\')
        $manifest.Add($relative, (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)
    }
    return $manifest
}

function Test-CityBikesBuildManifest {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][hashtable]$Manifest,
        [Parameter(Mandatory)][string]$TargetPath,
        [switch]$Exact
    )

    $targetRoot = [IO.Path]::GetFullPath($TargetPath).TrimEnd('\')
    if ($Manifest.Count -eq 0) { return $false }
    if ($Exact -and (-not (Test-Path -LiteralPath $targetRoot -PathType Container) -or
        @(Get-ChildItem -LiteralPath $targetRoot -File -Recurse -Force).Count -ne $Manifest.Count)) {
        return $false
    }
    foreach ($relative in $Manifest.Keys) {
        $installed = Join-Path $targetRoot $relative
        if (-not (Test-Path -LiteralPath $installed -PathType Leaf)) { return $false }
        if ($Manifest[$relative] -ne (Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash) { return $false }
    }
    return $true
}

function Test-CityBikesBuildMatch {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$BuildPath,
        [Parameter(Mandatory)][string]$TargetPath,
        [switch]$Exact
    )

    $manifest = Get-CityBikesBuildManifest -BuildPath $BuildPath
    return Test-CityBikesBuildManifest -Manifest $manifest -TargetPath $TargetPath -Exact:$Exact
}
