# City Bikeshare

Cities: Skylines II bikeshare mod, including shared City Bikes and City Scoots, station inventory and distribution vehicles.

## Development status

Experimental source project, not a packaged release. The latest service-recovery fix still needs live gameplay validation. Use a separate backup save for testing.

## Layout

- `BikesharePrototype/`: mod source, branding assets, UI, build and local install script.
- `BikesharePrototype.Tests/`: C# inventory, routing and recovery regression harness.
- `tests/`: Python evidence-verifier tests.
- `docs/superpowers/`: design and implementation notes.

## Build and test

The configured Cities: Skylines II modding toolchain is required.

```powershell
dotnet build BikesharePrototype/bikeshareprototype.csproj -c Release --maxcpucount:1
dotnet run --project BikesharePrototype.Tests/BikesharePrototype.Tests.csproj -c Release
py -m unittest discover -s tests -v
```

Build output stays under `BikesharePrototype/artifacts/local-mods`. Close CS2 before explicitly running `BikesharePrototype/Install-Local.ps1 -Replace`. Moving this source project does not change the installed mod or saved cities.

Historical game captures, decompiled references and runtime investigation journals remain under `the former Cities2-MCP worktree artifacts directory (local archive; not included in this repository)`. The mod-local artifacts and install backups moved with the source. The old source worktree is no longer the development location.
