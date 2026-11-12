# VirtualVision

VirtualVision connects PLCs, cameras, motion controllers, IO and robot communication virtually, so a smart factory line's logic, layout, tact time and stability can be checked before the line is built.

- **Connect real programs as they are**: over Modbus TCP, the Mitsubishi MC protocol or text TCP, or through gRPC (C#, C++, Python). MX Component programs connect without being rebuilt, automatically while a run is active.
- **Repeatable runs**: the same seed gives the same trace hash. 28 hours of line operation run in under 2 seconds.
- **Layout at real size**: whatever unit a CAD file uses, it is placed at its real size (1000 mm = 100 cm = 1 m). The 2D editor and the 3D view share one model.

## Test version

Unzip the package and run `VirtualVision.exe`. Nothing else needs to be installed. See the [release notes](release-notes.md) for what this version does and its known limits, and the [user guide](03-user-guide.md) for how to use it.

## Building from source

Needs Windows and the .NET 10 SDK (or VS2026).

```bash
dotnet build VirtualVision.sln
```

```bash
dotnet test VirtualVision.sln
```

Run the application with the sample project and scenario:

```bash
src/VirtualVision.App.Wpf/bin/Debug/net10.0-windows/VirtualVision.exe samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json
```

Run a scenario without the screen:

```bash
src/VirtualVision.Cli/bin/Debug/net10.0/vv.exe run samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json --report artifacts/reports/pick
```

The design and status documents in `docs/` are in Korean.
