# Tutorial: testing an MX Component equipment program without the equipment

Connect an equipment program that drives a Mitsubishi PLC through MX Component (C#, VB.NET and so on) to a virtual PLC without changing it, check how it behaves before the machine is built, and repeat the same test automatically after every change. It takes about 30 minutes.

**You need**: the VirtualVision release version with a paid or trial license (connecting MX Component and `vv serve` are paid features), the equipment program to test, and the PLC devices it uses (M, D and so on).

## 1. Make a virtual PLC

1. Open VirtualVision and select **New**.
2. Drag **PLC (Mitsubishi MELSEC)** from the palette onto the layout.
3. In **Settings (JSON)** on the right, list the devices the program reads and writes as tags, then select **Apply settings**.

```json
{
  "modelName": "R08CPU",
  "tags": [
    { "name": "Run", "address": "M100", "type": "bool" },
    { "name": "Speed", "address": "D100", "type": "int16" },
    { "name": "Count", "address": "D200", "type": "int32" }
  ]
}
```

4. It serves the MC protocol at `127.0.0.1:5000` by default. Save the project.

`samples/mx/mx-demo.vvproj` has the same setup if you prefer to open it.

## 2. Point the program at the virtual PLC

1. In VirtualVision, select **Manual** and **▶ Start**. While it runs, MX Component calls are routed to the virtual PLC automatically (shown in the status bar). The program is not rebuilt and there is nothing to install.
2. Run the equipment program as usual. Values it writes show under the PLC's **Current state**, and values you set by hand are what it reads.
3. If it cannot connect, select **Check connections** on the **External programs** tab at the bottom. It shows port clashes, MX Component routed somewhere else and similar problems, with what to do.

**■ Stop** removes the connection, and MX Component calls go to the real PLC again. MX Component itself is not changed. If the equipment program runs as administrator it does not see the automatic connection; connect it with `vv mx install --all-users` from an administrator command prompt, and remove that with `vv mx uninstall --all-users` when finished.

## 3. Write a test scenario

In **Auto** mode, on the **Scenario** tab, select **New scenario** and add steps under **Steps**. For example, to check that the program writes a speed when it gets the run signal:

| # | Step | Settings |
|---|---|---|
| 1 | Write PLC tag | device `plc1`, tag `Run`, value `1`, Starts the cycle on |
| 2 | Wait for PLC tag | tag `Speed`, value to wait for `100`, time limit `3000` |
| 3 | Write PLC tag | tag `Run`, value `0` |
| 4 | Wait for PLC tag | tag `Speed`, value to wait for `0` |

Change the tags and values to match the program's handshake. **▶ Run scenario** collects each cycle's result and cycle time on the **Tact time** tab.

## 4. Add faults

Add situations that are hard to create with real equipment to the same scenario. Add an **Inject fault** step for device `plc1` and pick a fault kind.

| Fault kind | Situation |
|---|---|
| `mc-disconnect` | The connection drops |
| `mc-no-response` | The PLC does not answer |
| `mc-delay` | Answers are late (magnitude = extra delay in ms) |
| `mc-error` | The PLC answers with an error (magnitude = end code) |

**Only in this cycle** set to `3` makes it happen in the third cycle only. Check that the program raises an alarm and recovers. With the same seed the fault happens at the same moment, so a failing run can be replayed exactly.

## 5. Test automatically after every change

Run the same scenario without the screen and keep the result in the format CI servers read.

```powershell
$serve = Start-Process vv -ArgumentList 'serve line.vvproj --scenario check.scenario.json --cycles 20 --seed 42 --junit out\check.xml --report out\check' -PassThru -NoNewWindow
.\MyEquipmentProgram.exe
$serve.WaitForExit()
exit $serve.ExitCode
```

Exit codes: 0 success, 1 a cycle failed, 2 input or license problem. Jenkins and GitHub Actions examples are in `samples/ci`.

## When something goes wrong

- **External programs > Check connections**: why a program cannot connect, and what to do
- **Help > Report a problem**: makes a diagnostics file and says where to send it
- "Connecting external programs" and "Fault injection" in the user guide
