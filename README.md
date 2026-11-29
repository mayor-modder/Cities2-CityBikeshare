# City Bikeshare

Cities: Skylines II bikeshare mod, including shared City Bikes and City Scoots, station inventory and distribution vehicles.

## Development status

Experimental source project, not a packaged release. The latest service-recovery fix still needs live gameplay validation. Use a separate backup save for testing.

For station placement, rentals and returns, see the [player guide](docs/PLAYER_GUIDE.md).

## Layout

- `CityBikes/`: mod source, branding assets, UI, build and local install script.
- `CityBikes.Tests/`: C# inventory, routing and recovery regression harness. The sibling `BikesharePrototype/` and `BikesharePrototype.Tests/` trees are historical.
- `tests/`: Python evidence and lifecycle tests and PowerShell installer checks.
- `docs/superpowers/`: design and implementation notes.

## Build and test

The configured Cities: Skylines II modding toolchain is required.

```powershell
dotnet build CityBikes/CityBikes.csproj -c Release --maxcpucount:1
dotnet run --project CityBikes.Tests/CityBikes.Tests.csproj -c Release
py -m unittest discover -s tests -v
node --experimental-vm-modules --test CityBikes/UI/inventory-bars.test.mjs
.\tests\Test-LocalBuildFiles.ps1
.\tests\Test-InstallNaming.ps1
```

Build output stays under `CityBikes/artifacts/local-mods/BikesharePrototype`. Close CS2 before explicitly running `CityBikes/Install-Local.ps1 -Replace`. Moving this source project does not change the installed mod or saved cities.

Historical game captures, decompiled references and runtime investigation journals remain under `the former Cities2-MCP worktree artifacts directory (local archive; not included in this repository)`. The mod-local artifacts and install backups moved with the source. The old source worktree is no longer the development location.
