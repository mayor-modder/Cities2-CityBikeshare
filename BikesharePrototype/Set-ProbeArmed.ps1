[CmdletBinding()]
param([Parameter(Mandatory = $true)][bool]$Armed)

$ErrorActionPreference = 'Stop'
$bikeLocal = [Environment]::GetFolderPath('LocalApplicationData')
$bikeControl = [IO.Path]::GetFullPath((Join-Path $bikeLocal '..\LocalLow\Colossal Order\Cities Skylines II\ModsSettings\BikesharePrototype\control.json'))
if (-not (Test-Path -LiteralPath $bikeControl -PathType Leaf)) {
    throw 'The prototype has not created control.json yet. Load the mod in the game first.'
}
$bikeConfig = Get-Content -LiteralPath $bikeControl -Raw | ConvertFrom-Json
$bikeConfig.armed = $Armed
$bikeConfig | ConvertTo-Json | Set-Content -LiteralPath $bikeControl -Encoding utf8
Write-Output "armed=$Armed in $bikeControl"
