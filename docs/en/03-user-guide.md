# User Guide

## 1. Installing and building

### Test version package

Unzip `VirtualVision-<version>.zip` into any folder and run `VirtualVision.exe`. Nothing else needs to be installed: .NET and the CAD converter are included. It needs 64-bit Windows 10 or later.

1. The first start shows the test version terms of use. Accept them to continue.
2. On the start page, open the sample project (`line-a`) to look around, or select **New** to start with an empty layout.
3. The screen language follows the Windows display language (Korean on Korean Windows, English otherwise). Change it under **Help > Language**; it applies after a restart.

A test version can be used until a set date. From two weeks before that date a notice at the top shows the days left. After the date you can still open and save projects, but simulations no longer run. The date is shown in **Help > About VirtualVision**.

### Free and paid editions (release version)

The release version runs as the **free edition** without a license, with no end date. Installing a license lifts the limits. Test versions and builds from source have no such limits.

| Feature | Free edition | Paid (Pro, trial license) |
|---|---|---|
| Design, manual control and scenario runs on screen | yes | yes |
| Devices in one run | up to 5 | no limit |
| Modbus TCP, Mitsubishi MC and text TCP connections | yes | yes |
| External programs connected over gRPC at once | 1 | no limit |
| STEP and IGES import | yes | yes |
| Running without the screen (`vv run`, `vv soak`, `vv serve`): automated regression tests, CI | no | yes |
| Connecting MX Component programs (automatic while running, `vv mx install`) | no | yes |

To get a license:

1. Find this PC's id: select **Copy PC ID** in **Help > About VirtualVision**, or run `vv license id`. A license works on that PC only.
2. Send the PC id when you buy or ask for a trial. A trial license unlocks everything for 30 days, then the PC returns to the free edition.
3. Install the `.vvlic` file you receive with **Help > Install license** or `vv license install <file>`, and restart.

A purchased license never expires and covers the versions released within one year of purchase. Later versions run as the free edition: extend the update period, or keep using a version released within it. `vv license status` and **Help > About VirtualVision** show the current edition and its limits.

### Building from source

Needs Windows and the .NET 10 SDK (or VS2026). Building puts the plugins in `artifacts/plugins/` and copies them to `plugins/` next to the executable.

```bash
dotnet build VirtualVision.sln
```

The test version package is made with `build/publish.ps1`. See the release checklist (`docs/release-checklist.md`, Korean) for the steps.

## 2. Using the screen

```text
┌ File · Undo · [Design|Manual|Auto] · ▶ Start ■ Stop · Clock/Speed · SimTime ── Help ┐
│ Palette        │ [2D layout] [3D view] [Scenario]           │ Properties         │
│ Placed devices │                                            │ Position, status,  │
│                │                                            │ manual operation   │
├────────────────┴────────────────────────────────────────────┴────────────────────┤
│ [Tact time] [Log] [Communication trace] [Alarms] [External programs]              │
└────────────────────────────────────────────────────────────────────────────────────┘
```

### Design mode

The layout can be changed in both the 2D layout and the 3D view. Both show the same data, so moving a device in one moves it in the other; every change can be undone and is saved in the project. Editing is possible only in Design mode and is locked while running.

| Action | 2D layout | 3D view |
|---|---|---|
| Add a device | Drag from the palette, or click | (as in 2D) |
| Select | Click, Ctrl+click (add), drag on empty space (box), the list on the left | Left click, Ctrl+click (add), click empty space (clear) |
| Move | Drag (50 mm grid, Alt turns it off), arrow keys | Left-drag a selected device (moves along the floor, 50 mm grid, Alt turns it off), arrow keys |
| Arrow key step | 50 mm, Shift 10 mm, Ctrl 1 mm. Up is +Y | Same steps as 2D. Directions follow the **screen**: up moves away from you, right moves to the screen's right. The device moves along whichever of X or Y is closest to that direction, and the top left shows the axis and distance |
| Rotate | Drag the ● handle in front (+X) of the selected device (15° steps, Alt for 1°), R (15°), Shift+R (-15°) | R (15°), Shift+R (-15°) |
| Enter values | X, Y, Z (height of its base) and rotation in the properties panel | (as in 2D) |
| View | Wheel to zoom, right or middle drag to pan, F to fit all | Wheel to zoom, right drag to orbit, middle or Shift+right drag to pan, F to fit all, Space to show the selection |
| Viewpoints | | **Fit all, Show selection, Top, Front, Side, Isometric** buttons |
| Delete | Delete | Delete |
| Undo | Ctrl+Z / Ctrl+Y | Ctrl+Z / Ctrl+Y |

A mouse drag follows the floor point under the cursor exactly, so when viewed from far away a small movement moves the device a long way. For precise placement use the arrow keys (Shift 10 mm, Ctrl 1 mm) or type values in the properties panel. To use arrow keys in 3D, first click a device so the 3D view has keyboard focus. With nothing selected, arrow keys turn the view.

The top left of the 3D view shows the selected device's name, real size, position and rotation, and the distance moved while dragging. **Show names** turns the name labels on and off. The bottom shows the floor grid's real spacing (thin lines 0.5 m, thick lines 1 m) and the floor size.

In the following cases the device gets a red dashed outline and a warning appears below the canvas. These are warnings only; they do not stop a run.

- **Overlap**: warned only when both the floor area and the height overlap. A robot on a table (Z = table height) or a camera mounted above is not an overlap.
- **Below the floor**: warned when Z is below 0.

The 2D layout draws lower devices first, so a robot on a table shows on top of the table, and overlapping names move down out of the way.

### Placing equipment from CAD

**Import CAD...** at the top left places a device at its real size. To change the shape of a device already placed, use **Change CAD** in the properties panel.

| Format | Unit | Notes |
|---|---|---|
| STEP (`.step`, `.stp`), IGES | The unit declared in the file is converted to mm automatically | Needs the CAD converter (see below). Keeps the positions of parts in an assembly |
| STL, OBJ | **The file carries no unit.** Set it yourself | |
| SolidWorks (`.SLDPRT`, `.SLDASM`) | **Cannot be read directly** | Export STEP from SolidWorks, then import that |

The import window asks for:

1. **Unit**: the drawing's unit (mm, cm, inch, ft, m). A 1 m machine is placed at the same size whatever unit its drawing uses.
2. **Up direction**: which axis of the file points up. SolidWorks uses +Y by default, so leaving the default lays the device on its side. Check in the preview on the right that it stands upright.
3. **Calibrate from a measurement**: if you do not know the unit, enter one dimension you know. For example, entering a height of 1900 mm scales the whole model to match.

The real size is shown in mm, cm and m at once, along with the real length of one grid cell. A warning appears when the size looks wrong (longest side under 5 mm or over 50 m). **The size is never adjusted automatically.** A model that is far too large or small has the wrong unit.

To change the size after placing, select **Unit & orientation** in the properties panel. The 2D canvas, the overlap check and the 3D view all use this size. If the CAD file goes missing, the layout keeps the size saved in the project and the 3D view shows a box of the same size. When the project and the CAD file are on the same drive, the path is saved relative to the project, so moving the whole folder keeps the link.

**CAD converter:** the test version package includes the converter for STEP and IGES, so nothing needs to be installed. Only when building from source, install it once with the command below (needs Python 3.10 or later). Without it only STL and OBJ open, and opening a STEP file shows an error with this command.

```bash
vv cad setup
```

You can also check a file's dimensions without the screen.

```bash
vv cad inspect "D:/models/work-table.STL" --up plusY
```

### Manual mode

▶ Start runs the simulation and opens the communication ports and gRPC. Select a device to see its current state, manual commands and fault injection in the properties panel.

If a port is already in use, the application keeps running and shows it in the Alarms tab.

### Device status

While running, every device shows one of three states. Each state has a symbol and text as well as a color, so color is never the only cue.

| Status | Symbol | Color | Meaning |
|---|---|---|---|
| Working normally | ✔ | Green | Started and healthy |
| Working abnormally | ✖ | Red | Alarm (for example a servo alarm or communication error) or model error. The kind is shown in brackets |
| Not working | ■ | Gray | Not started, or stopped |

| Where | What is shown |
|---|---|
| Placed devices list | Counts per status at the top, the symbol before each name and the status text below it |
| 2D layout | Device fill color (light green, red, gray), a symbol badge on the corner, status text under the name, legend and counts at the top left |
| 3D view | The whole device in the status color, symbol and status on the name label, legend and counts at the top left |
| Top of the properties panel | The status and, when abnormal, the **reason** (time and what the device reported). Pinned so it stays in view while scrolling |

Status updates with every screen refresh. The reason shows the last alarm the device reported and clears when it returns to normal. When the device reported no reason, it points you to the Log tab. While not running, the list shows only ■ and the 2D and 3D views return to colors by device type.

If a 3D model file cannot be read, a box of the same size is drawn instead and the reason appears in red under 3D model in the properties panel.

### Auto mode

Open a file in the Scenario tab and select ▶ Run scenario. The Tact time tab shows the mean, P95, target achieved, share per step, bottleneck and failed cycles.

### Help and problem reports

The **Help** menu at the top right offers:

| Menu | What it does |
|---|---|
| User guide (F1) | Opens this document |
| Release notes | What this version does and its known limits |
| Check for updates... | Checks for a new version only when selected, and opens its download page if there is one. Nothing connects to the internet on its own |
| Report a problem... | Says where to send a report and what to include, then creates the diagnostics file |
| Export diagnostics... | Packs the version, Windows details, settings, recent logs and error reports into one zip, with the current project if you choose. Nothing is sent automatically |
| Open data folder | The folder with logs, error reports and settings |
| Language | 한국어, English, or follow Windows. Applies after a restart |
| Open source notices | The open source components included and their licenses |
| About VirtualVision | Version, build date, end date, license and PC ID. **Copy information** puts it on the clipboard for a report |

**Settings** at the top right changes the screen language and the gRPC port for external programs (default 50051), and opens the data folder.

When something goes wrong, select **Report a problem...** to create the diagnostics file, write down what you were doing and what happened, and send both together.

### Clock modes

| Mode | Behavior | When to use | Determinism |
|---|---|---|---|
| Real time | Wall clock × speed | Connecting external programs. **Run external programs at speed 1** | Within the model |
| As fast as possible | Jumps straight to the next event | Many repetitions of a scenario on its own. External programs cannot connect | Full |
| Lockstep | Time stops until every participant answers | Running SDK programs reproducibly | Full, if the client is deterministic |

Raising the speed shortens scenario time limits in wall-clock terms by the same factor. At speed 10, a 10 second limit is 1 real second.

## 3. Command line `vv`

```bash
vv run samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json --report reports/pick
```

```bash
vv soak samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json --cycles 20000 --report reports/soak
```

| Command | What it does |
|---|---|
| `vv run` | Runs a scenario as fast as possible. HTML/JSON report |
| `vv soak` | Stability test. Passes or fails on failure rate, managed heap growth and handle growth |
| `vv serve` | Waits in real time (or `--mode lockstep`) for external programs |
| `vv plugins` | Lists the loaded plugins. `vv plugins trust <folder>` approves an additional plugin (administrator) |
| `vv import` | Converts a `config.json` from the previous version into a project and scenario |
| `vv import-source <source-folder> <output-folder>` | Reads the C# source of the program under test and drafts a project, normal and fault scenarios and a report (`import-report.md`). On screen: [Import from source] |

**Import from source**: the program's (C#) source folder is only read; nothing is built or run. It looks for:

- TCP connections: one text TCP device per piece of equipment the program connects to. Ports are followed through constants, method arguments, the initial text of input fields and INI defaults, and the report shows the path.
- Framing: line by line (line) or one read per message (chunk).
- Messages: what the program sends and what it waits for. What it waits for becomes the device panel's buttons (macros). A heartbeat such as PING/PONG becomes an automatic reply.
- Screens: control names (`name:...` selectors) and the button whose click opens the connection. IP fields get a step that sets them to 127.0.0.1.
- Equipment libraries: what VirtualVision can stand in for (Contec DIO, MX Component) and what it cannot (motion boards, camera SDKs).

The fault scenarios are drafts that cause, one at a time per device, a disconnect, a dropped message, a delay, a split or merged packet and a missing automatic reply. **No pass criteria are generated**: what the program must do under each fault is the tester's decision, so fix the report's 'check' and 'likely' items and add `waitLog` or `waitMessage` checks before running. The output folder must be outside the source folder.
| `vv cad` | Installs the CAD converter, checks a file's dimensions |
| `vv mx` | Connects MX Component programs to the virtual PLC, disconnects them, shows the status |
| `vv license` | Shows the PC ID (`id`), the license state (`status`), installs a received license file (`install`). On the screen: Help > Install license |
| `vv version` | Version, channel, build date, end date |
| `vv diag` | Creates the diagnostics zip (`--project` to include a project) |

Exit codes: 0 success, 1 run or check failed, 2 input error, test period ended, or a feature the free edition does not include. They can be used in CI as they are. In the release version, `vv run`, `vv soak`, `vv serve` and `vv mx install` need a license (see section 1).

With `--junit results.xml` the result is also written in the JUnit format that CI servers such as Jenkins and GitHub Actions read. Example settings are in `samples/ci/`.

With `--events events.jsonl` every event, including each message a device sent or received and each fault that fired, is written as one JSON object per line (simulation time, wall-clock time, device, kind, detail). Use it as evidence beside the tested program's own logs. Writing it does not change the trace hash.

**Repeats and evidence**: `--repeat N --evidence folder` runs the scenario N times from the start (fresh devices each time, and fresh copies of any program the scenario launches). Each run writes its report, JUnit file and `events.jsonl` to `folder/01`, `folder/02` and so on; `folder/summary.csv` and the console give the passed and failed counts, the failure rate, and how often each step failed for each reason (the intermittent failure rate). With `--junit` as well, a JUnit file with one test per run is written. `vv run` repeats simulation time exactly, so each run takes the next seed; `vv serve` repeats with the same seed.

`--evidence` on `vv serve` (with or without a repeat) collects evidence from the programs under test. After every cycle their threads, handles and memory go into `resources.csv`; for each failed cycle (the first three) a `failure-cycle-NNNN` folder gets the failure, a PNG of each window taken at the moment of failure, and the managed stacks read twice a second apart (`stacks-1.txt`, `stacks-2.txt`). A thread on the same line both times is stuck there. The programs are those started by the scenario's `launch` steps and those named with `--watch process-name` (or a process id). Stacks can be read only from .NET programs of the same bitness as VirtualVision (64-bit); otherwise the file says why. The program pauses briefly while its stacks are read.

`soak` pass criteria options: `--max-failure-rate`, `--max-heap-growth-mb`, `--max-handle-growth`. The defaults are a failure rate of 0, 50 MB of heap and 200 handles.

Command output follows the screen language setting.

## 4. Writing scenarios

On the **Scenario** tab, **Steps** builds a scenario without writing JSON. Start with **New scenario** or open a file; set the name and cycle rules on the left, add, move, duplicate and delete steps in the middle, and change the selected step's device and values on the right. Turn on **Edit setup steps** for the steps run once before the first cycle, such as homing. Changes in the form show in the **JSON** tab at once, and editing the JSON reloads the form. Editing in the form drops comments from the JSON, and the branches of a parallel step are edited in the JSON. The file format follows.

```json
{
  "schema": "vv.scenario/1",
  "name": "Inspect then transfer",
  "cycle": { "count": 100, "targetMs": 5200, "timeoutMs": 20000, "stepTimeoutMs": 8000 },
  "setup": [ { "type": "home", "id": "Home X", "device": "gantry", "axis": "X" } ],
  "steps": [
    { "type": "setTag", "id": "Part arrives", "device": "plc1", "tag": "Part.Present", "value": 1 },
    { "type": "trigger", "id": "Inspect", "device": "cam1", "expect": "ok" },
    { "type": "move", "id": "Transfer", "device": "gantry", "targets": { "X": 1200 }, "velocityMmPerS": 800, "accelerationMmPerS2": 3000 }
  ]
}
```

### Step types

| type | Fields | Behavior |
|---|---|---|
| `delay` | `ms` | Waits for a time |
| `setTag` | `device`, `tag`, `value` or `text` | Writes a PLC tag. `text` for a string tag |
| `waitTag` | `device`, `tag`, `equalsValue` or the conditions below | Waits for a tag value. Numeric conditions: `atLeast`, `atMost`, `notEquals`, `bitsSet` (every bit of the mask on), `bitsClear` (every bit off). String tag conditions: `equalsText`, `startsWith`, `contains`. With several conditions, all must hold. A step with no condition is a validation error |
| `trigger` | `device`, `expect` (optional: ok, ng) | Triggers the camera and waits for the frame. A different result is NG |
| `home` | `device`, `axis` | Homes an axis |
| `move` | `device`, `targets`, `velocityMmPerS`, `accelerationMmPerS2` | Moves. Several axes move in a straight line |
| `setIo` | `device`, `channel`, `output`, `level` | Sets an IO output |
| `waitIo` | `device`, `channel`, `output`, `level` | Waits for an IO level |
| `send` | `device`, `payload` | Sends text |
| `waitMessage` | `device`, `equals` or one of `startsWith`, `contains` and `matches`, `alsoCompletedBy` (optional), `absentForMs` (optional) | Waits for text. Messages that arrived earlier are not missed. `startsWith` takes a message beginning with that text (for example `CALC_DATA,...` carrying values), `contains` one that includes it, and `matches` one matching a regular expression (.NET syntax, for example `^LOT=[A-Z]\d{4}$`). With `absentForMs`, passes only if it does not arrive for that long |
| `inject` | `device`, `payload` | Simulates a message from the other side |
| `waitSignal` | `name` | Waits for `Report.Signal` from an external program |
| `fault` | `device`, `kind`, `probability`, `count`, `magnitude`, `text`, `onlyInCycle` | Injects a fault |
| `parallel` | `branches` | Runs branches together. The first failure cancels the rest |
| `launch` | `program`, `path`, `arguments`, `workingDirectory`, `environment`, `waitForWindow`, `dialogs` | Starts the program under test. Done once its main window shows (at once with `waitForWindow: false`) |
| `ui` | `program`, `action` (click, setText), `control`, `text` | Presses a button or fills a field of the program under test |
| `waitLog` | `program`, `contains`, `control` or `file`, `encoding`, `absentForMs` | Waits until the program under test logs a line containing the text. With `absentForMs`, passes only if no such line appears for that long |
| `stopProgram` | `program`, `force`, `waitMs` | Closes the program under test as a user would. Fails if it does not close and `force` is not set |

Common fields: `id` (name in reports), `timeoutMs`, `startsCycle`.

**PLC tag types**: in a virtual PLC's `tags`, `type` is one of `bool`, `int16`, `uint16`, `int32`, `float32` and `string`. A `string` is text kept in consecutive words, such as a model code, barcode or lot number, and needs `length` (characters). Example: `{ "name": "Model", "address": "D500", "type": "string", "length": 20 }`. Each word holds two ASCII characters, unused characters are filled with 0, and reading stops at the first 0. The character order inside a word is set by `byteOrder`: `low-first` by default for MELSEC (as MELSEC string instructions store it), `high-first` by default for Modbus (the usual Modbus register order). Modbus strings can use only `holding` or `input` registers. A MELSEC `bool` tag can be one bit of a word device: `"address": "D13200.1"` (bit 0 to F, hexadecimal), for programs whose PLC handshake lives in bits of D registers. String tags read as NaN through gRPC `ReadTags` and `WatchTags` and cannot be written over gRPC; scenarios and the screen handle them as text.

**Program steps**: `launch`, `ui`, `waitLog` and `stopProgram` start and operate the program being tested (the customer's vision or control program). They work through window messages without changing the program, so they suit programs built on standard Windows controls, such as WinForms and MFC. They handle a real process, so they run only in **real time** (`vv serve --mode realtime`, or a real-time run from the screen); `vv run` refuses them. Runs that use them are outside the same-seed, same-result guarantee.

- `control`: `name:txtIp` (WinForms control name, the most stable), `class:EDIT#2` (the second control whose window class contains EDIT), or a button's text (`Connect`, `text:Connect`; the `&` mnemonic is ignored).
- Relative `path` and `workingDirectory` are relative to the scenario file. The `file` of `waitLog` is relative to the program's working folder; use `"encoding": "ks_c_5601-1987"` for Korean ANSI logs.
- Like `waitMessage`, `waitLog` consumes the lines it reads: waiting for the same text twice needs it twice in the log. An on-screen log that drops old lines is still followed correctly.
- If the program under test ends by itself during a cycle (a crash), that cycle fails with the exit code.
- When the run ends, programs the scenario started are closed (a close request, then ended after 3 seconds).
- `environment` sets environment variables for the program under test only, to start it in a test mode without changing its settings, such as a camera SDK's emulation mode: `"environment": { "PYLON_CAMEMU": "1", "PATH": "C:\\sdk\\bin;%PATH%", "OLD_SETTING": null }`. `%NAME%` in a value is replaced with VirtualVision's own value, and `null` removes the variable. Every other variable is inherited from VirtualVision. The step form shows only how many there are; edit them in the JSON tab.
- `dialogs` answers windows that appear because equipment is missing, such as a camera SDK or license notice: `"dialogs": [ { "contains": "SetResourceName", "click": "No" } ]`. When a window other than the main one shows `contains`, its `click` button is pressed and `program.dialog` is recorded in the trace. The `&` of a mnemonic is ignored.

```json
"setup": [
  { "type": "launch", "program": "tracking", "path": "app/tracking_test_2D.exe", "timeoutMs": 60000 },
  { "type": "ui", "program": "tracking", "action": "setText", "control": "name:txtRobotIp", "text": "127.0.0.1" },
  { "type": "ui", "program": "tracking", "control": "STRING 연결" },
  { "type": "waitLog", "program": "tracking", "control": "name:txtLog", "contains": "SESSION=LOCKED" }
]
```

Use `startsCycle: true` for a start trigger such as waiting for a part. It waits without a time limit, and **cycle time is measured from the end of this step**.

`cycle` fields: `count`, `targetMs`, `timeoutMs`, `stepTimeoutMs`, `intervalMs`, `onFailure` (continue, stop). After a failure, devices in alarm are reset automatically before the next cycle.

`abortOn`: aborts the cycle when the given message arrives. Every pending wait is cancelled.

Failure reasons and device messages are recorded in Korean, so that the same seed reproduces the same run in every language; the screen, the console and HTML reports show them in English.

### Fault injection

| Driver | kind | magnitude / text |
|---|---|---|
| PLC | `modbus-delay` | Extra delay (ms) |
| PLC | `modbus-exception` | Exception code |
| PLC | `modbus-no-response`, `modbus-disconnect` | |
| PLC | `stuck-tag` | text: tag name |
| Mitsubishi PLC | `mc-delay`, `mc-error` | Extra delay (ms), end code |
| Mitsubishi PLC | `mc-no-response`, `mc-disconnect`, `stuck-tag` | |
| Camera | `drop-frame`, `wrong-result`, `reject-trigger` | |
| Camera | `frame-delay` | Extra delay (ms) |
| Motion | `servo-alarm`, `following-error`, `limit-trip` | Point of the move where it happens (0 to 1) |
| Motion | `home-failure` | |
| Motion | `settle-delay` | Extra delay (ms) |
| IO | `stuck-input` | Channel number |
| Text TCP | `drop-inbound` | |
| Text TCP | `inbound-delay` | Extra delay (ms) |
| Text TCP | `disconnect-after-send` | Time after sending a message before the connection drops (ms, 100 by default): the host going away mid-sequence |
| Text TCP | `no-auto-reply` | An automatic reply is not sent. text: the received message (all automatic replies when absent) |
| Text TCP | `auto-reply-delay` | Delay of an automatic reply (ms). text: the received message (all automatic replies when absent) |
| Text TCP | `split-outbound` | The next message sent is written in pieces of magnitude bytes (in half when 0), 50 ms apart. text: only that message |
| Text TCP | `merge-outbound` | The next message sent is written in one write with the message after it, or alone if none follows within magnitude ms (1000 when 0). text: only that message |

Common fields: `probability` (chance each time), `count` (number of times, unlimited when absent). Probabilities are seeded, so runs reproduce.

### Rules: devices that react by themselves

Rules are reactions that run all the time while the project runs, independent of any scenario. Use them to make a virtual PLC answer like a real one (a done bit after a request bit, a heartbeat, an echo) and to connect devices (a PLC bit triggers a camera, PLC registers move an axis). Scenarios are then left with the flow being tested.

**There is no editing screen yet.** Write them in `"rules"` of the project file (`.vvproj`). The file format is unchanged, so a project without rules is written as before.

```json
"rules": [
  { "id": "inspection done",
    "when": { "type": "tag", "device": "plc1", "tag": "Insp.Req", "equalsValue": 1 },
    "delayMs": 200,
    "then": [ { "type": "setTag", "device": "plc1", "tag": "Insp.Done", "value": 1 } ] },
  { "id": "heartbeat",
    "when": { "type": "every", "ms": 500 },
    "then": [ { "type": "addTag", "device": "plc1", "tag": "Heartbeat", "value": 1, "modulo": 32768 } ] },
  { "id": "positioning module",
    "when": { "type": "tag", "device": "plc1", "tag": "Axis.Start", "equalsValue": 1 },
    "then": [
      { "type": "move", "device": "gantry", "targetsFromTags": { "X": "plc1:Axis.TargetX", "Y": "plc1:Axis.TargetY" }, "velocityMmPerS": 500 },
      { "type": "setTag", "device": "plc1", "tag": "Axis.Done", "value": 1 } ] }
]
```

The third example works like a Mitsubishi positioning module (RD77 and similar): the PC writes target positions and a start bit to the PLC, the axis moves, and the done bit comes on when it arrives. No ladder runs; the PLC only behaves that way as the PC program sees it.

| when type | Fields | When |
|---|---|---|
| `tag` | `device`, `tag`, a condition (`equalsValue`, `atLeast`, `atMost`, `notEquals`, `bitsSet`, `bitsClear`; for a string tag `equalsText`, `startsWith`, `contains`) | When the condition turns from false to true; not again while it stays true. A condition already true when the run starts does not fire |
| `io` | `device`, `channel`, `output` (default false: an input), `level` (default true) | When that point changes to that level |
| `message` | `device`, one of `equals`, `startsWith`, `contains`, `matches` | When the text device receives a matching message |
| `every` | `ms` | Every `ms` after the run starts |

| then type | Fields | Action |
|---|---|---|
| `delay` | `ms` | Waits before the next action |
| `setTag` | `device`, `tag`, `value` or `text` | Writes a tag |
| `addTag` | `device`, `tag`, `value` (default 1), `modulo` (optional) | Adds to a numeric tag; with `modulo` the result wraps from 0 up to below it |
| `copyTag` | `device`, `tag`, `fromTag`, `fromDevice` (optional, the same device by default) | Copies another tag (numbers to numbers or text to text) |
| `setIo` | `device`, `channel`, `output` (default true), `level` (default true) | Writes IO |
| `send`, `inject` | `device`, `payload` | Sends a message, or handles one as received |
| `trigger` | `device` | Triggers the camera; the next action runs once the frame is ready |
| `home` | `device`, `axis` | Homes; the next action runs once done |
| `move` | `device`, `targets` or `targetsFromTags` (`"device:tag"`), `velocityMmPerS`, `accelerationMmPerS2` | Moves; the next action runs on arrival. `targetsFromTags` reads the tags when the move starts |

- `delayMs` is the time from the trigger to the first action. `"enabled": false` keeps a rule in the file but turns it off.
- Rules run in simulation time, so the same seed gives the same result. The trace records `rule.fire <id>`.
- When an action fails (a move refused, a trigger rejected and so on), the trace records a `rule.error` warning and the rest of that rule stops. The scenario cycle does not fail by itself, so check results with the scenario's `waitTag` and similar steps.
- Rules that keep firing one another without a delay are stopped at the 32nd and leave a `rule.error`.
- When a run starts, its rules' devices, tags, axes and channels are checked; if anything is wrong the run does not start and every problem is listed. Opening a project does not check them.

## 5. Connecting external programs

First start the simulation and let it wait.

```bash
vv serve samples/line-a/line-a.vvproj --scenario samples/line-a/external-program.scenario.json
```

On screen, starting in manual or auto mode opens the same connection points.

**When a program cannot connect**: select **Check connections** on the **External programs** tab at the bottom. Before a run it shows whether another program holds each port; during a run, whether each point is listening and the addresses of connected programs. It also tells you when an address is not this PC's, two devices share a port, programs on other PCs need a firewall rule, or MX Component calls go somewhere other than this project's PLC, with what to do. The check changes nothing. **Copy results** puts it on the clipboard for a problem report.

### Option A: the same protocol (no code changes)

A program that talked to a real PLC needs **only its IP address and port changed**. The sample project uses Modbus TCP at `127.0.0.1:1502` and text TCP at `127.0.0.1:30000`. For the Mitsubishi MC protocol (SLMP), use **PLC (Mitsubishi MELSEC)** from the palette; its default port is `5000`.

**Equipment that exchanges binary structs**: for programs that send a C struct as is (a C# `[StructLayout(Sequential)]` class, for example), give the text TCP connection point `"framing": "struct"` and the list of fields. Scenarios and logs write messages as `name=value;name=value`, and fields left out take their default. Received messages show in the same form. Numbers always show, except a field with a stated `default` holding that value; empty text is left out. A meaningful 0, such as message number 0, therefore still shows.

```json
"faces": [ { "protocol": "text-tcp", "settings": { "mode": "client", "port": 5000, "framing": "struct", "fields": [
  { "name": "messageIndex", "type": "int32" },
  { "name": "index1", "type": "int32", "default": "-1" },
  { "name": "recipeName", "type": "text", "length": 512 }
] } } ]
```

Field types: `int8`, `uint8`, `int16`, `uint16`, `int32`, `uint32`, `int64`, `float32`, `float64`, `text` (fixed byte length, trailing zeros removed) and `bytes` (hexadecimal). Numbers are little-endian unless `"bigEndian": true`. Text uses `"textEncoding"` (`utf-8` by default; `ks_c_5601-1987` for the Korean code page).

**Equipment that sends bare words**: for programs that send words such as `READY` with no line ending and handle each socket read as one command, write `"framing": "chunk"`. The bytes of one read become one message, and nothing is appended when sending. Two messages sent close together can arrive as one, just as the other program would see them. `"textEncoding"` sets the encoding.

**Automatic replies**: to have the device answer certain messages by itself, such as a peer that sends `PING` every half second and expects `PONG`, add `"replies"` to the device settings. Messages answered this way do not reach the scenario. The faults `no-auto-reply` and `auto-reply-delay` test a missing or late answer.

```json
"settings": { "replies": [ { "when": "PING", "send": "PONG" } ] }
```

### Connecting Contec DIO programs (no code change)

A program that drives an IO board through CONTEC API-DIO (`cdio.dll`) can use a virtual IO bank instead of the board. Put VirtualVision's `cdio.dll` in **a copy of the program's folder**. Windows uses a DLL in the program's folder first, so nothing outside it changes (no registry, no system DLL). A `cdio.dll` already in the folder is kept as `cdio.dll.vv-original` and put back on uninstall.

```bash
vv cdio install <program-folder> [--endpoint 127.0.0.1:50300]
vv cdio status <program-folder>
vv cdio uninstall <program-folder>
```

In the project, give an `io.virtual` device a `cdio` face. The name the program passes to `DioInit` must match `deviceName` (`*` accepts any).

```json
{ "id": "dio", "type": "io.virtual", "settings": { "inputs": 16, "outputs": 16 },
  "faces": [ { "protocol": "cdio", "settings": { "port": 50300, "deviceName": "DIO000" } } ] }
```

Change what the program reads with `setIo` (`output: false`) in the scenario, and wait for what it writes with `waitIo` (`output: true`). Bits and ports count from 0, eight bits to a port. The 32-bit or 64-bit DLL is chosen from the program's executable, or with `--arch`. In a development checkout, build the DLLs first with `tools/cdio/build.ps1`.

### Connecting an Intel RealSense program (no code changes)

A program that drives a camera through the Intel RealSense .NET wrapper (`Intel.RealSense.dll`) can receive image files instead of a camera. Put VirtualVision's `Intel.RealSense.dll` in **a copy of the program's folder**. The original wrapper is kept as `Intel.RealSense.dll.vv-original` and put back on uninstall. Nothing outside the folder changes.

```bash
vv realsense install <program-folder> --frames <image-folder> [--set key=value]...
vv realsense status <program-folder>
vv realsense uninstall <program-folder>
```

The program sees one camera (`deviceName`, `serial`). Color frames are the files in the image folder, in the order of the number at the start of each file name. Depth is not measured: it is a plane at `depthMm`, and when a YOLO segmentation label (`.txt`) with the image's name exists, its polygons are brought `objectHeightMm` nearer. Values `--set` can change:

| Key | Default | Meaning |
|---|---|---|
| `pattern` | `*.png` | Image file name pattern |
| `holdMs` | 3000 | How long each image is shown |
| `advanceOnTimeoutMs` | 0 | When not 0, the image changes after each frame request made with this timeout, instead of by time. Use it when a program's inspection grab and live preview use different timeouts, so each inspection gets the next image |
| `depthMm`, `objectHeightMm` | 800, 40 | Background distance and labeled object height (mm) |
| `fx` | 910 | Focal length in pixels at 1280 wide |
| `deviceName`, `serial` | `Intel RealSense D435I`, `VV0000000001` | Device name and serial the program sees |
| `labels` | `true` | `false` ignores the labels |

`realsense.vv.log` in the program's folder records which image each inspection received. The stand-in is for .NET Framework 4.8 programs.

### Connecting a DALSA Sapera camera program (no code changes)

A program that drives a camera through the Teledyne DALSA Sapera LT .NET classes (`DALSA.SaperaLT.SapClassBasic.dll`) can receive the images of a folder as camera frames, without a camera or frame grabber. Put VirtualVision's `DALSA.SaperaLT.SapClassBasic.dll` in **a copy of the program's folder**. The original DLL is kept as `DALSA.SaperaLT.SapClassBasic.dll.vv-original` and put back on uninstall.

```
vv sapera install <program-folder> --frames <image-folder> [--endpoint 127.0.0.1:30100] [--set key=value]...
vv sapera status <program-folder>
vv sapera uninstall <program-folder>
```

- Images are sent in name order, subfolders included, with numbers compared as numbers (`OK (2)` before `OK (10)`). bmp, png, jpg and tif are read and delivered as RGB8888 (BGRX) frames.
- **Triggers**: with `--endpoint`, the DLL connects to a VirtualVision text device at that address (`tcp.text`, server mode, line framing). Each `TRIGGER` sent with a scenario `send` step delivers the next image and is answered `FRAME 3/114 NG\3.bmp`, or `NOFRAME not grabbing` when the program is not grabbing. `TRIGGER 5` sends the fifth image, `TRIGGER NG\3.bmp` that file. This stands for the line's sensor trigger.
- The program's own software trigger (`SoftwareTrigger`) is not answered to VirtualVision; the `softwareTrigger` setting decides what it does.
- `sapera.vv.log` in the program's folder records which image each frame carried.

| Setting (`--set`) | Default | Meaning |
|---|---|---|
| `softwareTrigger` | `next` | The program's software trigger: `next` the next image, `repeat` the current one again (the first one before any, without moving on), `ignore` nothing. Use `repeat` for programs that take and discard a frame while starting |
| `autoTriggerMs` | `0` | Above 0, triggers by itself at this interval while grabbing (without VirtualVision) |
| `loop` | `true` | Starts again from the first image after the last. `false` answers `NOFRAME no image` |
| `pattern` | `*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff` | Files to read |
| `recursive` | `true` | Include subfolders |

**Limits**
- The DLL has the real one's name, version and public key, but not DALSA's signature. .NET Framework does not check the signatures of assemblies a full-trust program loads from its own folder, so it loads. On a PC where the Sapera DLL is in the GAC, the GAC copy wins and frames do not arrive (check whether `sapera.vv.log` appears).
- Implemented are the main members of the acquisition classes (SapLocation, SapAcquisition, SapAcqDevice, SapBuffer, SapBufferWithTrash, SapBufferRoi, SapTransfer, SapAcqToBuf, SapXferPair, SapColorConversion, SapProcessing, SapPerformance and others). A program calling a missing member stops there with a `MissingMethodException`.
- Camera feature values (`SetFeatureValue`) are recorded, not applied to the images. For 64-bit .NET Framework programs.
- Inspection libraries (VisionPro, ViDi and so on) are not replaced: their licenses and runtimes must be on the PC.

### Connecting a DVP2 camera program (no code changes)

Programs using the Do3think DVP2 SDK (`DVPCamera64.dll`, with the .NET wrapper `DVPCameraCS64.dll`) can receive file images through either a **real-camera connection** or a **virtual camera**. The original DLL is kept as `DVPCamera64.dll.vv-original` and restored on uninstall.

#### Configure real-camera image substitution on screen

1. Close the inspection program and open **Settings → DVP image substitution** in VirtualVision.
2. Select the executable folder containing the program and its original `DVPCamera64.dll`. Apply separately to the ColorMonitoring and MonoInspect executable folders.
3. Select the image folder and **Real camera + file image substitution**. The default size policy rejects images that differ from the camera ROI. The crop/black-pad option preserves pixel scale and aligns at the top left.
4. Choose looping and subfolder options, click **Apply**, and restart the inspection program. **Read status** reloads each program's settings. **Restore original SDK** removes substitution.

In `mode=real`, discovery, identity, connection, configuration, triggers, acquisition, buffer configuration, and frame counters are forwarded to the original SDK. Only real `STREAM_EVENT_PROCESSED` callbacks receive substitute pixels. Files follow natural numeric name order (2, 3, 10). Camera dimensions, frame ids, timestamps, exposure, and trigger ids are preserved. Multiple callbacks for one frame receive the same substitute image. Lighting keeps the inspection program's existing physical connection.

Missing, unreadable, differently sized, or exhausted non-looping images never fall back to actual camera pixels. The frame is withheld, a frame-lost event is raised, and `dvp.vv.log` records the failure. Real mode does not run synthetic acquisition clocks or accept virtual `TRIGGER`/`DISCONNECT` commands. The camera driver and the inspection program's VisionPro runtime, license, and VPP remain required.

The equivalent CLI setup is:

```
vv dvp install <program-folder> --frames <image-folder> --set mode=real --set sizePolicy=exact --set loop=true
```

The virtual behavior below applies only to CLI's default `mode=virtual` or the **Virtual camera + file images** screen option.

```
vv dvp install <program-folder> --frames <image-folder> [--endpoint 127.0.0.1:30200] [--set key=value]...
vv dvp status <program-folder>
vv dvp uninstall <program-folder>
```

- The program sees one camera. Its name, serial number and user ID come from the settings. If the program opens the camera by one of these, set it to the value in the program's own settings.
- Images are sent in name order, subfolders included, with numbers compared as numbers. bmp, png, jpg and tif are delivered in the requested Mono8, BGR24, or RGB24 format. The first image sets the sensor width and ROI height. `sizePolicy=fit` crops/black-pads from the top left; `exact` rejects different sizes.
- **Trigger**: with `--endpoint`, the stand-in connects to the VirtualVision text device at that address (`tcp.text`, server mode, line framing). While the program acquires with an external trigger (LINE1 to 8), a scenario `send` of `TRIGGER` delivers the next image, and the answer is `FRAME 3/6 name.bmp`. This stands for the sensor signal on the real line. `TRIGGER 5` sends the fifth image and `TRIGGER <file name>` sends that file.
- When no frame can be sent, the answer is `NOFRAME <reason>`: `camera offline`, `camera not open`, `not grabbing`, `frame trigger off`, `trigger source is software` or `no image`.
- When the program acquires with the trigger off, images keep coming every `continuousMs`. The program's own software trigger (`dvpTriggerFire`) follows the `softwareTrigger` setting.
- **Camera faults**: `DISCONNECT` takes the camera offline (lost-connection events, `dvpIsOnline` false, gone from the device list), `RECONNECT` brings it back, and `FRAMELOST` raises a frame-lost event. Each is answered like `OK DISCONNECT`. `STATUS` answers with the current state, such as `STATUS online=1 open=1 grabbing=1 trigger=line3 images=6 next=2`.
- Which image went out on which trigger, and every command received, is written to `dvp.vv.log` in the program folder.

Scenario example (the camera device `cam` is a `tcp.text` server at `127.0.0.1:30200`):

```jsonc
{ "type": "send", "id": "Sensor: TRIGGER", "device": "cam", "payload": "TRIGGER" },
{ "type": "waitMessage", "id": "Image acquired", "device": "cam", "startsWith": "FRAME", "timeoutMs": 10000 },
{ "type": "waitTag", "id": "Inspection starts (VISION_READY OFF)", "device": "plc", "tag": "VISION_READY", "equalsValue": 0, "timeoutMs": 5000 }
```

| Setting (`--set`) | Default | Meaning |
|---|---|---|
| `softwareTrigger` | `next` | The program's software trigger: `next` sends the next image, `repeat` the current one again, `ignore` nothing |
| `autoTriggerMs` | `0` | Above 0, triggers itself at this interval while acquiring with an external trigger (for use without VirtualVision) |
| `continuousMs` | `200` | Frame interval when acquiring with the trigger off |
| `loop` | `true` | Starts again from the first image after the last. With `false`, the answer is `NOFRAME no image` |
| `pattern` | `*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff` | Files to read |
| `recursive` | `true` | Include subfolders |
| `model`, `friendlyName`, `serial`, `originalSerial`, `userId` | `DSR8KM`, `DSR8KM-169.254.92.100`, `GL81600005255`, same as serial, `VirtualVision` | The camera details the program sees |

**Limits**
- For 64-bit programs. If the program looks for the camera on the real network by IP or MAC address, that fails whatever the stand-in does, so leave those settings empty for testing.
- Camera settings such as exposure, gain, line rate and ROI are stored and read back, but do not change the images. The trigger delay is applied.
- What is implemented are the functions used for acquisition: finding and opening the device, stream and event callbacks, starting and stopping acquisition, triggers, exposure, gain, ROI, line rate and enumerated settings. A program that calls a missing function stops there with `EntryPointNotFoundException`.
- Inspection libraries (VisionPro and so on) are not replaced. Their licenses and runtimes must be on the PC.
- To build from source, run `tools/dvp/build.ps1` on a PC with the Visual Studio C++ build tools. The output is `artifacts/dvp/x64/DVPCamera64.dll`.
- `dvpGetBufferConfig`, `dvpSetBufferConfig`, `dvpGetBufferQueueSizeDescr`, and `dvpGetFrameCount` are supported. The virtual FIFO keeps 1–64 pending requests and follows the configured drop-new/replace-old policy. Frames are limited to 512 MiB; buffer settings and output format change only while stopped. Real mode uses the vendor SDK's buffer configuration and counters.
- Built native DLLs are copied into `dvp/x64` in GUI/CLI build and `dotnet publish` output. `build/publish.ps1` rebuilds and packages the DVP DLL by default; `-SkipDvp` excludes it.

### Connecting MX Component programs (no code or setting changes)

Programs that use MX Component (`ActUtlType`, `ActProgType`, 64-bit `ActUtlType64`, `ActProgType64`) connect to the virtual PLC without being rebuilt. A replacement DLL with the same interfaces connects to the virtual PLC over the MC protocol.

**Nothing to install.** When the project has a virtual MELSEC PLC, MX Component calls go to that PLC while it runs (**▶ Start** in the app, or `vv serve`), and back to the real product when the run ends.

1. Run a project with a virtual PLC. Example: `vv serve samples/mx/mx-demo.vvproj` (port 5000). It says "MX Component calls go to the virtual PLC 127.0.0.1:5000 during this run".
2. Run the customer program as it is. `Open()` connects to the virtual PLC.
3. When the run ends, the connection is removed. MX Component's own registration is never touched, so it works as before.

How it works: the replacement is registered for the current user (no administrator rights); when the run ends the registration and the copied DLLs are removed and `mxshim.ini` is put back as it was. A connection left by VirtualVision ending abnormally is removed by the next run or when the app starts. A connection made by hand with `vv mx install` is left as it is. To turn automatic connection off, add `--no-mx` to `vv serve`.

When it cannot connect (free edition, replacement DLL missing, a program using the DLL, `--no-mx` and so on), the run goes on but shows the reason and a warning, and for that run a scenario's `launch` step does not start a program that uses MX Component: the step fails instead. Started anyway, the program would follow the real MX Component settings and **could reach a real PLC**. Programs are recognised by the MX Component class names (`ActUtlType`, `ActProgType`) in the program file and the DLLs in its folder. A program you start yourself cannot be stopped, so do not start MX Component programs while the warning is shown.

`vv mx install` is needed only in these cases:

| Case | Command |
|---|---|
| A customer program that runs as administrator (it does not see per-user registrations) | `vv mx install --all-users` from an administrator command prompt |
| Staying connected regardless of runs, or setting routes per station or host yourself | `vv mx install --station 1=127.0.0.1:5000`, then `vv mx uninstall` |

| Item | Details |
|---|---|
| Connection target | `mxshim.ini`. `ActUtlType` is looked up by logical station number (`[station]`), `ActProgType` by `ActHostAddress` (`[host]`); otherwise `[default] endpoint` is used. When `[station]` is filled in, a station not in the list fails with `0xF0000002`, as on real hardware |
| Programs running as administrator | They do not see a per-user registration. Install from an administrator command prompt with `--all-users` |
| Status | `vv mx status`. Calls and unsupported calls are logged to `%LocalAppData%\VirtualVision\logs\mxshim-<date>.log` |
| Supported | All device read and write functions (Block, Random, Get/Set, the `2` variants), K digit notation, bits of word devices (`D100.F`, in `GetDevice`/`SetDevice` only), `GetCpuType`, `EntryDeviceStatus`/`OnDeviceStatus`, controls placed on forms |
| Not supported (returns `0xF0000007`, logged) | Buffer memory (`ReadBuffer`, `U\G`), FX/FY/FD, long timers such as LTN, direct addressing (`J\`), `CheckDeviceString`, `GetCpuListOnEther` |
| Other differences | `SetCpuStatus` returns a CPU error code because the virtual PLC does not support remote RUN/STOP. The clock follows the PC clock. Octal X/Y of the FX series is not supported |

**Do not run this on a production PC.** While connected (during a run, or after `vv mx install`), every MX Component program on that PC connects to the virtual PLC instead of the real one.

`sdk/cpp/modbus_client.cpp` is a C++ example that uses only Winsock, no libraries. Build it in a Visual Studio developer prompt.

```bash
cl /EHsc /std:c++17 sdk/cpp/modbus_client.cpp ws2_32.lib
```

### Option B: gRPC

The default address is `http://127.0.0.1:50051`. The API is in `sdk/proto/virtualvision/v1/virtualvision.proto`.

**C#**

```bash
dotnet run --project sdk/csharp/samples/PickAndPlaceClient
```

**Python**

```bash
cd sdk/python && pip install -r requirements.txt && python generate.py && python pick_and_place.py
```

**C++** (needs gRPC installed with vcpkg. This sample has not been build-tested yet.)

```bash
cmake -S sdk/cpp -B build/cpp -DCMAKE_TOOLCHAIN_FILE=<vcpkg>/scripts/buildsystems/vcpkg.cmake
```

### Reproducible runs (Lockstep)

Start with `vv serve --mode lockstep` and join with `Simulation.JoinLockstep`: simulation time stops until your program answers each tick. Commands sent after receiving a tick and before answering it take effect before time moves on.

## 6. Moving from the previous version

```bash
vv import path/to/config.json imported
```

On the screen, use **Import** in the toolbar. Equipment becomes text TCP devices, and the fixed five-step sequence becomes a scenario file.

**Changed behavior**: Server mode now binds to the configured `Host`. The previous default was `127.0.0.1`, which other PCs cannot reach. If remote access is needed, set `0.0.0.0` or the specific IP address in the settings. These ports have no authentication, so take care when exposing them on a plant network.

## 7. File locations

| Contents | Location |
|---|---|
| Projects, scenarios | Wherever you save them (`.vvproj`, `.json`) |
| Logs | `%AppData%\VirtualVision\logs` (kept 14 days) |
| Crash reports | `%AppData%\VirtualVision\crash` |
| CAD converter | Package: `tools\cad\runtime` in the install folder. Source build: `%AppData%\VirtualVision\cad-python` |
| CAD conversion cache | `%AppData%\VirtualVision\cad-cache` |
| Settings | `%AppData%\VirtualVision\settings.json` (`bridgePort`, `language` and more) |
| License | `%ProgramData%\VirtualVision\license.vvlic` |
| Additional plugins | `%ProgramData%\VirtualVision\plugins`. Loaded only while exactly as an administrator approved them with `vv plugins trust` (changed files need a new approval). The approvals are in `plugins-allowed.json` |

Setting the `VIRTUALVISION_DATA` environment variable moves all of these into one folder.

## 8. Limits of the measurements

Windows is not a real-time operating system. Timing jitter in real-time mode is shown in the status bar and in reports; in testing it reached a few tens of milliseconds. Use tact time results to check logic and communication waits, not for hard real-time checks at PLC scan level.

The first cycle can include the time an external program takes to connect, so it helps to begin the scenario with `startsCycle` or a preparation step.
