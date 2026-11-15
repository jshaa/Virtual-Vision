# Release notes: test version 0.1.0

VirtualVision connects PLCs, cameras, motion controllers, IO and robot communication virtually, so a smart factory line's logic, layout, tact time and stability can be checked before the line is built. This is a pre-release test version. Please try it and tell us about problems and ideas.

## Getting started

- **Requirements**: 64-bit Windows 10 or later. Nothing else is needed: no .NET, no Python.
- **Installing**: unzip the file and run `VirtualVision.exe`. There is no installer yet.
- **First start**: accept the test version terms of use and the start page appears. Open the sample project `line-a` to look around.
- **Time limit**: the test version can be used until the date shown in Help > About VirtualVision. After that date simulations no longer run, but projects still open and save.
- **Language**: Korean and English. It follows the Windows display language and can be changed in Help > Language.

## What this version does

- Lay out equipment in 2D and 3D, with overlap and clearance checks and undo
- Place STEP, IGES, STL and OBJ files at their real size (STEP and IGES converter included)
- Virtual PLCs (Modbus TCP, Mitsubishi MC protocol), cameras, motion controllers, digital IO and text TCP devices
- Manual operation, fault injection and device status (working normally, working abnormally, not working)
- Automatic scenario runs, tact time statistics, bottleneck analysis and HTML reports
- Runs that reproduce exactly from the same seed, and long stability tests (`vv soak`)
- Connecting existing programs: programs written for a real PLC connect by changing only the IP address and port, MX Component programs connect without being rebuilt (`vv mx install`), and gRPC (C# and Python samples)
- Editing scenarios in a form instead of JSON (Scenario tab > Steps)
- A connection check that finds why a program cannot connect (External programs tab)
- JUnit results for CI (`--junit`) and Jenkins and GitHub Actions examples (`samples/ci`)

See Help > User guide for details, and the Help menu's tutorial for testing MX Component programs.

## Known limits

| Item | Details |
|---|---|
| Windows warnings | The executables are not code-signed yet, so Windows SmartScreen or antivirus software may warn. Select More info > Run anyway. If company security policy blocks it, tell your contact |
| Native SolidWorks files | `.SLDPRT` and `.SLDASM` cannot be opened directly. Export STEP from SolidWorks and import that |
| Korean in the English screen | Names written in Korean in projects and scenarios (such as the sample devices and steps) are shown as written. A report's JSON file holds the run as recorded, so it can contain Korean text |
| Robots, conveyors | They have no motion model. Place a robot as a text TCP device or general equipment |
| Scenario editing | Scenarios are edited as JSON. There is no editing screen yet |
| Real-time accuracy | Windows is not a real-time operating system, so real-time mode can show jitter of a few tens of milliseconds. Do not use it for checks at PLC scan level |
| MX Component connection | Do not install it on a production PC: while registered, every MX Component program on that PC connects to the virtual PLC. The other way round, when a run warns at start that it could not connect, an MX Component program you start yourself during that run may reach a real PLC (a scenario's `launch` step does not start MX Component programs then). It has not yet been checked against a real Mitsubishi PLC |
| External connections | gRPC and device communication ports accept connections only from this PC (127.0.0.1) by default, and have no authentication |
| Autosave | Unsaved changes are kept in a recovery copy every minute, and after an abnormal exit the next start offers to recover them. The copy never replaces your file, so keep saving yourself |
| Updates | Help > Check for updates checks for a new version when an update address is set. Nothing is announced or installed automatically |

## Reporting a problem

Help > Report a problem... creates a diagnostics file (zip). Write down what you were doing and what happened, and send it together with this file. Where to send it is listed under "Report a problem" in Help > About VirtualVision. The diagnostics file contains the version, Windows version, PC name, file paths, settings, recent logs and error reports, and is never sent automatically.
