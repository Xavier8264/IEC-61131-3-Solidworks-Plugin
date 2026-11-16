# Sources

Every behavioural rule in `src/IecLd.Core` carries a rule ID in a code comment. This file says where
each rule comes from and how it was checked.

Status marks:

- `[OK]` - read in the cited source AND confirmed by a test (the differential harness or a unit test).
- `[!] UNVERIFIED` - not checked against the text of IEC 61131-3. I did not have the standard itself
  (it is paywalled). Everything below was taken from two open-source implementations and from the
  PLCopen schema, then confirmed by running them. Where an implementation and the standard could
  differ, the rule is marked.

## Reference material actually used

| ID | What | Where | Version |
|---|---|---|---|
| S1 | MatIEC (IEC 61131-3 compiler, `iec2c`) | WSL `~/iecref/matiec` | commit c316fe5 |
| S2 | Beremiz (IDE; `PLCGenerator.py` turns LD into ST) | WSL `~/iecref/beremiz` | 1.6.2, commit b857b7f |
| S3 | PLCopen TC6 XML schema v2.01 | `src/IecLd.Core/Schemas/tc6_xml_v201.xsd` | copy of S2 `plcopen/tc6_xml_v201.xsd`, md5 7a59b477ea461f4f2c0d08faae9faed0 |

- `[!] UNVERIFIED` S3 is the copy shipped with Beremiz. The download from plcopen.org returned 404, so
  the file was not compared with an official copy.
- S1 `lib/timer.txt` line 31 states that the library is "based on the FINAL DRAFT - IEC 61131-3,
  2nd Ed. (2001-12-10)". That is S1's claim; it was not checked against the standard.
- The file format is TC6 v2.01 (namespace `http://www.plcopen.org/xml/tc6_0201`), the format Beremiz
  reads and writes. It is not the newer IEC 61131-10 exchange format.

What "confirmed" means: `tests/IecLd.Tests/DifferentialTests.cs` writes 80 programs (20 named, 60
seeded random) as TC6 XML, has Beremiz generate ST from them, compiles the ST with `iec2c` and gcc,
runs both sides with the same inputs and compares every variable after every scan.

## Literals (Literal.cs)

| ID | Rule | Source | Status |
|---|---|---|---|
| L-1 | BOOL literals `TRUE`, `FALSE`, `1`, `0`; optional type prefix `BOOL#` | S1 `stage1_2/iec_flex.ll` | [OK] LiteralTests |
| L-2 | Integers: digits with single `_` separators (`integer`, line 765); bases `2#`, `8#`, `16#` (lines 775-778); typed prefix `INT#`, `DINT#`; range checked against the target type | S1 `iec_flex.ll` 765-778 | [OK] LiteralTests |
| L-3 | REAL needs a decimal point: `integer.integer[exponent]` (lines 795, 848). A plain integer such as `5` is rejected for REAL | S1 `iec_flex.ll` 795, 848 | [!] UNVERIFIED whether the standard lets an integer literal initialise a REAL; rejecting is the strict choice |
| L-4 | TIME: mandatory `T#` or `TIME#`, units `d h m s ms`, optional `_` between parts, fractional last part, optional `-` | S1 `iec_flex.ll` 856-888 | [OK] LiteralTests; differential (timer PT values) |
| L-5 | TIME units `us` and `ns` are accepted (resolution 100 ns) | none in S1 (its grammar stops at `ms`) | [!] UNVERIFIED; believed to be Ed.3 additions. Beremiz/MatIEC will not accept files that use them |

Known gap: S1 limits the unit ranges of multi-part durations (for example minutes 0-59 after an hours
part, lines 877-880). Literal.cs does not enforce this, so `T#1h_90m` loads here and fails in MatIEC.
`[!] UNVERIFIED` which of the two the standard requires.

## Function blocks (FunctionBlocks.cs)

Bodies are transcribed from the S1 standard library. Each one is covered by FbTests and by a named
differential case (`fb_ton`, `fb_tof`, `fb_tp`, `fb_ctu`, `fb_ctd`, `fb_ctud`, `fb_r_trig`,
`fb_f_trig`, `fb_sr`, `fb_rs`).

| ID | Block | Source | Status |
|---|---|---|---|
| FB-1 | TON: state machine reset / timing / done; Q after PT; ET clamps at PT; IN low resets | S1 `lib/timer.txt` 158-207 | [OK] |
| FB-2 | TOF: Q holds for PT after IN falls; IN high cancels | S1 `lib/timer.txt` 242-289 | [OK] |
| FB-3 | TP: fixed-length pulse, not retriggerable; ET resets when IN is low after the pulse | S1 `lib/timer.txt` 77-123 | [OK] |
| FB-4 | CTU: `IF R THEN CV := 0; ELSIF CU_T.Q AND (CV < PV) THEN CV := CV+1; END_IF; Q := (CV >= PV);` | S1 `lib/counter.txt` 29-49 | [OK] |
| FB-5 | CTD: `IF LD THEN CV := PV; ELSIF CD_T.Q AND (CV > 0) THEN CV := CV-1; END_IF; Q := (CV <= 0);` | S1 `lib/counter.txt` 156-176 | [OK] |
| FB-6 | CTUD: R beats LD; simultaneous CU and CD edges cancel | S1 `lib/counter.txt` 278-312 | [OK] |
| FB-7 | R_TRIG: `Q := CLK AND NOT M; M := CLK;` | S1 `lib/edge_detection.txt` 20-26 | [OK] |
| FB-8 | F_TRIG: `Q := NOT CLK AND NOT M; M := NOT CLK;` | S1 `lib/edge_detection.txt` 28-34 | [OK] |
| FB-9 | SR, set dominant: `Q1 := S1 OR ((NOT R) AND Q1);` | S1 `lib/bistable.txt` 56-64 | [OK] |
| FB-10 | RS, reset dominant: `Q1 := (NOT R1) AND (S OR Q1);` | S1 `lib/bistable.txt` 76-84 | [OK] |

Notes:

- `[!] UNVERIFIED` CTU/CTD/CTUD count on an internal rising-edge detector (S1 behaviour). Whether
  the standard text specifies edge or level counting for these blocks was not checked.
- `[!] UNVERIFIED` FB-8 makes F_TRIG.Q TRUE on the very first call when CLK is FALSE (M starts FALSE).
  This follows from the S1 body and is what MatIEC executes; it surprises people.
- Timers measure time with the PLC clock passed to each scan. The timer state machines in S1 read
  `__CURRENT_TIME`; the harness drives both sides with the same simulated clock.
- PV and CV are INT. S1's typed variants (CTU_DINT and so on) are not implemented.

## LD evaluation (Engine.cs)

The engine mirrors how S2 turns an LD body into ST, because that is the reference the results are
compared with.

| ID | Rule | Source | Status |
|---|---|---|---|
| EV-1 | Coils and output variables are evaluated first, in position order; each pulls the logic wired to its input | S2 `PLCGenerator.py` `ComputeProgram` 950-1001 | [OK] differential `network_order` |
| EV-2 | Blocks not reached from any coil or output variable run afterwards, in position order | S2 `ComputeProgram` 982-1001 | [OK] differential `fb_without_coil` |
| EV-3 | A coil with nothing wired to it is skipped (its variable is left alone) | S2 `ComputeProgram` | [OK] by reading; no dedicated test |
| EV-4 | Coil forms: normal, negated, set, reset. Set / reset only act when power is TRUE | S2 `ExtractModifier` 1395-1412 | [OK] differential `coils_all` |
| EV-5 | Several wires into one pin are an OR. Every branch is evaluated (no short circuit) so edge memories and FBs behind a branch still run | S2 `GeneratePaths` 1292-1361, `FactorizePaths` 1055 | [OK] differential `parallel_branches`, `fb_in_branch` |
| EV-6 | A coil passes its input power to whatever is wired to its right side | S2 `GeneratePaths`, `CoilClass` branch 1359-1360 | [OK] by reading; random cases |
| EV-7 | An FB instance executes once per scan, when it is first needed | S2 `GenerateBlock` 1082 | [OK] differential `fb_*` |
| EV-8 | P / N contact = an R_TRIG / F_TRIG instance clocked by the contact's variable, one per (consuming coil or block, contact), called every scan regardless of power on its left | S2 `ExtractModifier` 1408-1411, `AddTrigger` 1414-1426 | [OK] differential `contacts_edges`. A mutation that suppressed the first-scan edge failed 17 cases |
| EV-9 | Position order: same row when the y difference is under 10, then by x; otherwise by y | S2 `SortInstances` 77-83 | [OK] RungTests.Layout_keeps_evaluation_rows_on_a_10px_lattice |

Deviations and open points:

- `[!] UNVERIFIED` EV-8: an N contact on a variable that is FALSE conducts on the first scan after a
  cold start (it inherits FB-8). This matches Beremiz + MatIEC. The standard's own wording for the
  negative-transition contact was not checked and may not have this first-scan pulse.
- `[!] UNVERIFIED` EV-8: the edge is detected on the variable alone, also while the left link is off.
  Same caveat.
- `[!] UNVERIFIED` EV-1: "top to bottom, left to right by element position" is the S2 rule. The
  standard's network evaluation rules were not checked against it.
- Not supported: explicit `executionOrderId`. S2 honours it (lines 986-988); this engine rejects such
  files on load rather than evaluate them in a different order.
- Not supported: feedback wires inside one network. S2 handles some of them; the engine reports
  "Wiring loop".

## Validation (Engine.cs Compile)

| ID | Rule | Source | Status |
|---|---|---|---|
| V-1 | Identifiers: letter or underscore first, no double underscore, no trailing underscore; not a keyword, type name or FB type name; case-insensitive uniqueness | S1 `iec_flex.ll` 756 (`identifier`) | [OK] for the pattern (EngineTests.Invalid_programs_are_rejected). [!] UNVERIFIED: the keyword list in Engine.cs is partial, so a name can pass here and be refused by MatIEC |

## TC6 XML (Tc6Xml.cs, Rung.cs)

| ID | Rule | Source | Status |
|---|---|---|---|
| X-1 | Every file written is validated against S3 first; a file that violates it is not written. Loading validates the same way | S3 | [OK] XmlTests.Every_corpus_file_validates_against_the_TC6_XSD, Save_refuses_to_write_a_file_that_violates_the_XSD, Load_fails_loudly_on_invalid_files |
| X-2 | Document skeleton: `fileHeader`, `contentHeader` with `coordinateInfo`, `types/pous/pou[pouType=program]`, `instances/configurations` with one resource, one task and one `pouInstance` | S3; S2 project files | [OK] DifferentialTests.Beremiz_round_trip_is_clean |
| X-3 | LD elements: `leftPowerRail`, `rightPowerRail`, `contact`, `coil`, `block`, `inVariable`, `outVariable`, `comment`. Wires are `connection refLocalId` on the consumer's `connectionPointIn`, with `formalParameter` naming the source block pin | S3 | [OK] XSD tests + Beremiz round trip |
| X-4 | Modifiers are the attributes `negated`, `edge` (`rising` / `falling`) and `storage` (`set` / `reset`). Only one may be active per element | S3; S2 `ExtractModifier` | [OK] differential; combination rejected in XmlTests.Load_rejects_features_outside_v1 |
| X-5 | The scan time is stored as the task `interval` (TIME literal) | S3; S2 | [OK] XmlTests.Scan_interval_and_dates_survive_a_round_trip |
| X-6 | Text form matches what lxml in S2 writes (2-space indent, `<a/>`, namespace declarations on the root), so a Beremiz load + save changes only `modificationDateTime` | S2 output | [OK] DifferentialTests.Beremiz_round_trip_is_clean (80 files) |

Anything in a file that the engine cannot honour (other POU types, other languages, qualifiers such as
RETAIN, located variables, in-out pins, pin modifiers, `executionOrderId`, unknown LD elements) is an
error on load. Nothing is silently dropped. See COMPLIANCE.md for the list.

- `[!] UNVERIFIED` The I/O map (`<program>.iomap.xml`) is this project's own side-car format. It is
  not part of TC6 or of IEC 61131-3. It is kept out of the TC6 file so that file stays portable.

## SOLIDWORKS API (IecLd.AddIn)

Checked by running against SOLIDWORKS 2026 SP4.1 (revision 34.4.1), not against documentation alone.

| Call | Used for | Status |
|---|---|---|
| `ISwAddin.ConnectToSW`, `ISldWorks.SetAddinCallbackInfo2`, `CreateTaskpaneView2`, `ITaskpaneView.AddControl` | load the add-in and show the panel | [OK] log line "add-in connected"; `SwProbe diag ping` answers from inside SOLIDWORKS |
| `IFeature.GetTypeName2() == "MateGroup"`, `GetFirstSubFeature`, `GetFirstDisplayDimension`, `IDisplayDimension.GetDimension2` | find mates that have a driving dimension | [OK] finds Distance1 and Angle1 in `tests/assets/cell.SLDASM` |
| `IDimension.GetSystemValue3` / `SetSystemValue3` (metres, radians), `IModelDocExtension.Rebuild(swUpdateMates)` (fallback `IModelDoc2.EditRebuild3`) | read and drive a mate | [OK] component transforms follow the written values (`SwProbe xforms`) and the viewport shows the new position without an explicit redraw (window captures at both stroke ends). Measured on `Cylinder Toggle.SLDASM` (2 parts, modelled threads) through `SwProbe host`: the call takes 12 ms against 85 ms for `EditRebuild3`; a whole moving scan including the repaint is 2 to 3 times shorter. `GraphicsRedraw2` / `WindowRedraw` after it cost as much as the full rebuild. `[!]` whole-scan time not measured in-process |

- `[!] UNVERIFIED` on any other SOLIDWORKS release, on mate types other than distance and angle
  (for example limit mates or width mates with a dimension), and on assemblies with configurations
  (values are written to the active configuration only).
