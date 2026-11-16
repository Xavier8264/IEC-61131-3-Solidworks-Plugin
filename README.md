# IEC 61131-3 Ladder Diagram add-in for SOLIDWORKS

Write IEC 61131-3 Ladder Diagram (LD) programs in a SOLIDWORKS task pane and run them against an
assembly: PLC outputs drive mates, mates feed PLC inputs (virtual commissioning). The only file format
is PLCopen TC6 XML v2.01, the format Beremiz reads and writes.

- [COMPLIANCE.md](COMPLIANCE.md) - what is supported, the tests that prove each item, what is not.
- [SOURCES.md](SOURCES.md) - where each rule comes from; unverified points are marked `[!]`.

## Layout

| Path | Contents |
|---|---|
| `src/IecLd.Core` | No SOLIDWORKS dependency. `Model.cs` (program graph), `Literal.cs`, `FunctionBlocks.cs`, `Engine.cs` (solver), `Tc6Xml.cs` (reader / writer / XSD check), `Rung.cs` (rung tree <-> TC6 graph, layout, edit helpers), `Motion.cs` (I/O map, scan cycle) |
| `src/IecLd.AddIn` | `SwAddin.cs` (ISwAddin, COM registration), `MainPanel.cs` (task pane), `LadderView.cs` (drawing, power flow), `SwMateDriver.cs` (mate read / write) |
| `tests/IecLd.Tests` | xUnit tests, including the differential harness |
| `tests/assets` | `cell.SLDASM` + `block.SLDPRT` (mates Distance1, Angle1) and `cell_demo.xml` + `cell_demo.iomap.xml` |
| `tools/reference/ref_run.py` | Runs Beremiz + MatIEC + gcc inside WSL for the differential tests |
| `tools/SwProbe` | Console tool that drives the add-in or the panel without clicking |
| `tools/register.ps1` | Build, copy to `deploy\`, register (elevated) |

## Build and test

Requirements: Windows, SOLIDWORKS 2026 (built and tested on SP4.1), .NET SDK (10.0.404 used; projects
target .NET Framework 4.8), and for the differential tests WSL Ubuntu with `~/iecref/matiec` (built,
commit c316fe5) and `~/iecref/beremiz` (commit b857b7f) plus gcc, bison, flex, python3-lxml.

```
dotnet build
dotnet test          # about 30 s; also rewrites COMPLIANCE.md
```

## Install

From an elevated PowerShell, with SOLIDWORKS closed:

```
powershell -File tools\register.ps1            # build Release, copy to .\deploy, regasm /codebase
powershell -File tools\register.ps1 -Unregister
```

Start SOLIDWORKS. The add-in is listed under Tools > Add-Ins as "IEC 61131-3 LD" and loads at
startup. Its log is `%TEMP%\IecLd.AddIn.log`.

A loaded add-in DLL stays locked until SOLIDWORKS exits. To iterate without restarting, use
`SwProbe host` (below): it runs the same panel in a plain window, attached to the running session.

## Use

1. Open an assembly. Mates with a driving dimension (distance, angle) can be mapped.
2. Tab "Tags": declare variables (VAR_INPUT / VAR_OUTPUT / VAR; BOOL, INT, DINT, REAL, TIME, or an FB
   type for an instance).
3. Tab "Ladder": +Rung (adds a placeholder rung `X1 -> Y1`; the next +Contact goes in series after `X1`),
   +Contact, +Branch, +Coil, +FB. Select an element to set its variable, its
   kind (NO / NC / P / N; coil / negated / set / reset) and FB pin operands.
4. Tab "I/O map": actuators (VAR_OUTPUT BOOL -> mate; Servo = angle, Off / On in deg, rate in deg/s;
   Cylinder = distance, Off / On in mm, stroke time in s) and sensors (VAR_INPUT BOOL <- TRUE when
   the mate value reaches a threshold).
   - Valves: with "Retract" empty the output is a single-solenoid, spring-return valve (FALSE moves
     back to Off). With a second output in "Retract" it is a double-solenoid valve: one coil moves
     towards On, the other towards Off. With both coils off (or both on) a detented 5/2 valve keeps
     its last position, so a pulse completes the stroke; tick "5/3" for a closed-centre valve that
     stops where it is. After a cold start a double-solenoid valve holds until a coil is energised.
   - Sensors: "Window" > 0 makes a mid-stroke switch that is TRUE only while the mate is within
     Threshold +/- Window / 2. If one motion step jumps right across the window it still reads TRUE
     for that scan. "Hyst" keeps a sensor TRUE until the mate is that much further outside.
   - Fault injection: double-click "Now" on an actuator row to jam the mate (shown as `JAM`). It
     stays where it is whatever its output says, so watchdog rungs can be tested on the model.
     Double-click again to release. Jams are not saved and are cleared by New and Open.
5. Run / Stop / Step. Scan time in ms. "RT" off: each scan advances the PLC clock by exactly one scan
   time (repeatable). "RT" on: the PLC clock follows wall time. Stop keeps the PLC state, and Run or
   Step continue from it. New, Open and any edit of the rungs, tags or I/O map start cold again.
6. While running, double-click the Value of a VAR_INPUT BOOL on the Tags tab to toggle it.
7. Save writes `<name>.xml` (TC6, XSD-checked before writing) and `<name>.iomap.xml`.

Scan cycle: read sensors from mates -> solve the ladder -> move each mapped mate towards its commanded
end at limited speed -> solve the mates once if anything moved. Only the mates are solved, not the
part features (the call takes 12 ms on a 2-part assembly with modelled threads, where a full
rebuild took 85 ms; SOLIDWORKS still has to repaint the view). Heavy models and assemblies with
many mates can still run slower than real time; the log says so after three slow scans in a row.

## SwProbe

```
SwProbe load <deploy\IecLd.AddIn.dll>     load the registered add-in into the running session
SwProbe diag <cmd> [arg]                  call the add-in inside SOLIDWORKS
SwProbe host [--nosw] <cmd> <arg> ...     same commands against the panel in a plain window
SwProbe opendoc <file> | closedocs | xforms | exit
SwProbe demo <file.xml>                   write the demo program + I/O map for tests\assets\cell.SLDASM
```

Commands: `ping`, `mates`, `write Mate=value`, `open <xml>`, `set Var=1,Var2=0`, `scan <n>`, `run`,
`stop`, `status`, `log`, `jam Mate=1|0`, plus the editor commands `edit`, `select`, `var`, `kind`,
`save`, `tab`, and in host mode `shot <png>`, `wait <ms>`, `show`. Run SwProbe without arguments for
the usage text.

`scan` prints one line per scan; `t=` is the PLC time that scan executed at (the first is `t=0`).
`save <xml>` writes a copy and leaves the panel's current file unchanged.

SwProbe must run at the same privilege level as SOLIDWORKS. A normal shell cannot see a SOLIDWORKS
that was started elevated ("No running SOLIDWORKS session").

## Stages and how each was verified

| Stage | Automatic evidence | Manual check |
|---|---|---|
| (a) Core + XSD | `dotnet test`: literals, FBs, engine, XML, rung tests | none needed |
| (b) Differential | 80 programs match Beremiz + MatIEC + gcc scan by scan; Beremiz load/save round trip changes only `modificationDateTime` | open `tests\out\diff\<case>.xml` in Beremiz and look at it |
| (c) Add-in loads | log line "add-in connected"; `SwProbe diag ping` answers from inside SOLIDWORKS | Tools > Add-Ins lists "IEC 61131-3 LD"; the task pane tab with the contact icon shows the panel |
| (d) Mate read / write | `diag mates`, `diag write`; component transforms follow (`SwProbe xforms`); missing mate, part active and no document give `[!]` / `[X]` messages, no crash | pick mates in the I/O map tab on your own assembly |
| (e) UI | scripted edit / save / reload through `SwProbe host`; screenshots in `tests\out\ui` | build a rung by clicking; check the layout in the docked pane at your screen scaling |
| (f) Scan loop | `diag scan` and `diag run` on `cell_demo.xml`: Distance1 20 -> 100 mm in 8 scans of 10 mm, then Angle1 30 -> 90 deg in steps of 4.5 deg; closing the assembly mid-run stops the PLC with a message | watch it: open `tests\assets\cell.SLDASM`, Open `cell_demo.xml`, Run, toggle `Go` on the Tags tab |

## Limits worth knowing

- One PROGRAM, LD only, the FBs TON TOF TP CTU CTD CTUD R_TRIG F_TRIG SR RS. Full list in COMPLIANCE.md.
- Semantics follow Beremiz + MatIEC, not the text of the standard (not available). SOURCES.md marks
  each point where that could matter, for example the first-scan pulse of an N contact.
- Mates are driven by writing the mate dimension and solving the mates. There is no physics and no
  collision detection.
- One actuator per mate, two positions (Off / On). No proportional or multi-position moves.
- Tested on one SOLIDWORKS release and two small assemblies.
