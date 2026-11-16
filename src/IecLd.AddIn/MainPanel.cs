// Task pane: LD editor, tag table, I/O mapping and the scan loop.
// Threading: the panel is created by SOLIDWORKS on its UI thread and the scan loop is driven by a
// System.Windows.Forms.Timer, so every SOLIDWORKS API call is made on the UI thread. Calls that
// arrive from elsewhere (Diag over COM) are marshalled with Invoke.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using IecLd.Core;
using SolidWorks.Interop.sldworks;
using Environment = System.Environment;

namespace IecLd.AddIn
{
    [ComVisible(true)]
    [Guid("4337BBC6-B483-46FA-AB4F-1AFF70EC55BA")]
    [ProgId(ProgId)]
    public class MainPanel : UserControl
    {
        public const string ProgId = "IecLd.AddIn.Panel";
        const int LargeAssembly = 200;          // components; above this a per-scan mate update is likely too slow
        const int OutNow = 8, SensorNow = 6;    // column of the live value in the two I/O map grids

        ISldWorks app;
        SwMateDriver driver;
        LdProgram program;
        List<Rung> rungs = new List<Rung>();
        MotionConfig config = new MotionConfig();
        string path;
        Engine engine;
        ScanLoop loop;
        bool running, attached, inTick, updating;
        int overruns;
        TimeSpan plcTime;
        readonly HashSet<string> jammed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // fault injection, not saved
        readonly Stopwatch wall = new Stopwatch();
        readonly Timer timer = new Timer();

        readonly LadderView ladder = new LadderView { Dock = DockStyle.Fill };
        readonly DataGridView tags = Grid(), outMap = Grid(), sensorMap = Grid(), pinGrid = Grid();
        readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, WordWrap = false, Font = new Font("Consolas", 8.5f) };
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        readonly ToolStripLabel status = new ToolStripLabel("STOP");
        readonly ToolStripTextBox scanBox = new ToolStripTextBox { AutoSize = false, Width = 40, Text = "50", ToolTipText = "Scan time in ms" };
        readonly ToolStripButton realTime = new ToolStripButton("RT") { CheckOnClick = true, ToolTipText = "PLC clock follows wall time (off: each scan advances exactly one scan time)" };
        readonly Label propLabel = new Label { Dock = DockStyle.Top, Height = 18, Text = "Select a rung or an element" };
        readonly ComboBox varBox = new ComboBox { Width = 130 }, kindBox = new ComboBox { Width = 130, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly TextBox commentBox = new TextBox { Width = 270 };
        readonly Label mapInfo = new Label { AutoSize = true, Text = "" };

        static readonly string[] ContactKinds = { "--| |--  normally open", "--|/|--  normally closed", "--|P|--  positive transition", "--|N|--  negative transition" };
        static readonly Modifier[] ContactMods = { Modifier.None, Modifier.Negated, Modifier.Rising, Modifier.Falling };
        static readonly string[] CoilKinds = { "--( )--  coil", "--(/)--  negated coil", "--(S)--  set coil", "--(R)--  reset coil" };
        static readonly Modifier[] CoilMods = { Modifier.None, Modifier.Negated, Modifier.Set, Modifier.Reset };
        static readonly string[] Classes = { "VAR", "VAR_INPUT", "VAR_OUTPUT" };

        static DataGridView Grid() => new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToResizeRows = false, RowHeadersWidth = 22, BackgroundColor = SystemColors.Window,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EditMode = DataGridViewEditMode.EditOnEnter,
        };

        public MainPanel()
        {
            var main = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
            main.Items.AddRange(new ToolStripItem[]
            {
                Btn("New", (s, e) => NewProgram()), Btn("Open", (s, e) => OpenDialog()), Btn("Save", (s, e) => Save(false)), Btn("Save As", (s, e) => Save(true)),
                new ToolStripSeparator(),
                Btn("Run", (s, e) => Run()), Btn("Stop", (s, e) => Stop("[OK] Stopped")), Btn("Step", (s, e) => Step(), "Single scan"),
                new ToolStripSeparator(), new ToolStripLabel("ms"), scanBox, realTime, new ToolStripSeparator(), status,
            });

            var edit = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
            var fb = new ToolStripDropDownButton("+FB") { ToolTipText = "Insert a standard function block after the selection" };
            foreach (string t in FbLibrary.Types.Keys) fb.DropDownItems.Add(t, null, (s, e) => AddBlock(((ToolStripItem)s).Text));
            edit.Items.AddRange(new ToolStripItem[]
            {
                Btn("+Rung", (s, e) => AddRung(), "New network below the selected one"),
                Btn("+Contact", (s, e) => AddContact(false), "Contact in series after the selection"),
                Btn("+Branch", (s, e) => AddContact(true), "Contact in parallel with the selection"),
                Btn("+Coil", (s, e) => AddCoil(), "Add a coil to the selected rung"), fb,
                Btn("Delete", (s, e) => DeleteSelection()), Btn("Up", (s, e) => MoveRung(-1)), Btn("Down", (s, e) => MoveRung(1)),
            });

            var props = new Panel { Dock = DockStyle.Bottom, Height = 150, BorderStyle = BorderStyle.FixedSingle };
            var line = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 28, WrapContents = false };
            line.Controls.AddRange(new Control[] { varBox, kindBox, commentBox });
            pinGrid.AllowUserToAddRows = false; pinGrid.AllowUserToDeleteRows = false;
            pinGrid.Columns.Add(TextCol("Pin", true)); pinGrid.Columns.Add(TextCol("Dir", true)); pinGrid.Columns.Add(TextCol("Variable / literal", false));
            props.Controls.Add(pinGrid); props.Controls.Add(line); props.Controls.Add(propLabel);

            var ladderTab = new TabPage("Ladder");
            ladderTab.Controls.Add(ladder); ladderTab.Controls.Add(props); ladderTab.Controls.Add(edit);

            tags.Columns.Add(TextCol("Name", false)); tags.Columns.Add(ComboCol("Class", Classes));
            tags.Columns.Add(ComboCol("Type", Enum.GetNames(typeof(IecType)).Concat(FbLibrary.Types.Keys).ToArray()));
            tags.Columns.Add(TextCol("Initial", false)); tags.Columns.Add(TextCol("Value", true));
            var tagsTab = new TabPage("Tags"); tagsTab.Controls.Add(tags);
            tagsTab.Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 30, Text = "While running: double-click the Value of a VAR_INPUT BOOL to toggle it." });

            outMap.Columns.Add(ComboCol("Output", new string[0])); outMap.Columns.Add(ComboCol("Mate", new string[0]));
            outMap.Columns.Add(ComboCol("Kind", Enum.GetNames(typeof(ActuatorKind))));
            outMap.Columns.Add(TextCol("Off", false)); outMap.Columns.Add(TextCol("On", false)); outMap.Columns.Add(TextCol("Rate", false));
            outMap.Columns.Add(ComboCol("Retract", new string[0]));
            outMap.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "5/3", ToolTipText = "Double-solenoid valve with both coils off. Unchecked: detented 5/2, the last stroke completes. Checked: closed-centre 5/3, motion stops where it is" });
            outMap.Columns.Add(TextCol("Now", true));
            outMap.Columns[3].ToolTipText = "Servo: home angle (deg). Cylinder: retracted distance (mm)";
            outMap.Columns[4].ToolTipText = "Servo: target angle (deg). Cylinder: extended distance (mm)";
            outMap.Columns[5].ToolTipText = "Servo: speed (deg/s). Cylinder: stroke time (s)";
            outMap.Columns[6].ToolTipText = "Empty: single solenoid, spring return (output FALSE moves to Off). Set: second coil of a double-solenoid valve, moves to Off";
            outMap.Columns[OutNow].ToolTipText = "Double-click to jam / release the mate (fault injection)";
            sensorMap.Columns.Add(ComboCol("Input", new string[0])); sensorMap.Columns.Add(ComboCol("Mate", new string[0]));
            sensorMap.Columns.Add(TextCol("Threshold", false));
            sensorMap.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Below", ToolTipText = "Unchecked: TRUE when value >= threshold. Checked: TRUE when value <= threshold. Ignored with a window" });
            sensorMap.Columns.Add(TextCol("Window", false)); sensorMap.Columns.Add(TextCol("Hyst", false));
            sensorMap.Columns[4].ToolTipText = "0: end switch. > 0: TRUE only while the mate is within Threshold +/- Window / 2 (mid-stroke switch)";
            sensorMap.Columns[5].ToolTipText = "Once TRUE, stays TRUE until the mate is this much further outside (deg / mm)";
            sensorMap.Columns.Add(TextCol("Now", true));
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            split.Panel1.Controls.Add(outMap);
            split.Panel1.Controls.Add(new Label { Dock = DockStyle.Top, Height = 46, Text = "Actuators: VAR_OUTPUT BOOL -> mate. Servo = angle mate (Off/On deg, Rate deg/s). Cylinder = distance mate (Off/On mm, Rate = stroke time s). Retract = second coil of a double-solenoid valve. Double-click Now to jam / release a mate." });
            split.Panel2.Controls.Add(sensorMap);
            split.Panel2.Controls.Add(new Label { Dock = DockStyle.Top, Height = 32, Text = "Sensors: VAR_INPUT BOOL <- TRUE when the mate reaches the threshold, or with Window > 0 only while it is within Threshold +/- Window / 2 (deg / mm)." });
            var mapBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30 };
            var refresh = new Button { Text = "Refresh mates", AutoSize = true };
            refresh.Click += (s, e) => RefreshMapChoices(true);
            mapBar.Controls.Add(refresh); mapBar.Controls.Add(mapInfo);
            var mapTab = new TabPage("I/O Map"); mapTab.Controls.Add(split); mapTab.Controls.Add(mapBar);

            var logTab = new TabPage("Log"); logTab.Controls.Add(log);
            tabs.TabPages.AddRange(new[] { ladderTab, tagsTab, mapTab, logTab });
            Controls.Add(tabs); Controls.Add(main);
            MinimumSize = new Size(300, 300);

            ladder.SelectionChanged += (s, e) => ShowProps();
            varBox.SelectionChangeCommitted += (s, e) => BeginInvoke((Action)ApplyVariable);
            varBox.Leave += (s, e) => ApplyVariable();
            varBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { ApplyVariable(); e.SuppressKeyPress = true; } };
            kindBox.SelectionChangeCommitted += (s, e) => ApplyKind();
            commentBox.Leave += (s, e) => ApplyComment();
            pinGrid.CellEndEdit += (s, e) => ApplyPins();
            tags.CellEndEdit += (s, e) => TagsEdited();
            tags.UserDeletedRow += (s, e) => TagsEdited();
            tags.CellDoubleClick += (s, e) => ToggleInput(e.RowIndex, e.ColumnIndex);
            outMap.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && e.ColumnIndex == OutNow && !outMap.Rows[e.RowIndex].IsNewRow) ToggleJam(outMap.Rows[e.RowIndex].Cells[1].Value as string); };
            foreach (var g in new[] { tags, outMap, sensorMap, pinGrid }) g.DataError += (s, e) => e.ThrowException = false;
            foreach (var g in new[] { outMap, sensorMap })
            {
                g.CellEndEdit += (s, e) => MapEdited();
                g.UserDeletedRow += (s, e) => MapEdited();
            }
            timer.Tick += (s, e) => Tick();
            NewProgram();
        }

        static ToolStripButton Btn(string text, EventHandler click, string tip = null)
        {
            var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = tip ?? text };
            b.Click += click;
            return b;
        }
        static DataGridViewTextBoxColumn TextCol(string header, bool readOnly) => new DataGridViewTextBoxColumn { HeaderText = header, ReadOnly = readOnly, SortMode = DataGridViewColumnSortMode.NotSortable };
        static DataGridViewComboBoxColumn ComboCol(string header, string[] items)
        {
            var c = new DataGridViewComboBoxColumn { HeaderText = header, FlatStyle = FlatStyle.Flat };
            c.Items.AddRange(items);
            return c;
        }

        public void Init(ISldWorks sw)
        {
            app = sw; driver = new SwMateDriver(sw);
            Log("[OK] IEC 61131-3 LD add-in connected to SOLIDWORKS " + sw.RevisionNumber());
        }

        public void Shutdown()
        {
            timer.Stop(); running = false;
        }

        void Log(string text)
        {
            foreach (string l in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                log.AppendText(DateTime.Now.ToString("HH:mm:ss") + " " + l + Environment.NewLine);
            SwAddin.Log(text);
        }

        // ------------------------------------------------------------------ document

        void NewProgram()
        {
            if (running) Stop("[OK] Stopped");
            program = new LdProgram { Created = Now(), Modified = Now(), Variables = Ld.Vars("in X1: BOOL; out Y1: BOOL") };
            rungs = new List<Rung> { Ld.Rung(Ld.NO("X1"), Ld.Coil("Y1")) };
            config = new MotionConfig(); path = null; jammed.Clear();
            LoadIntoUi();
        }

        static DateTime Now() { var n = DateTime.Now; return new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute, n.Second); }

        void OpenDialog()
        {
            using (var d = new OpenFileDialog { Filter = "PLCopen TC6 XML (*.xml)|*.xml" })
                if (d.ShowDialog(this) == DialogResult.OK) OpenFile(d.FileName);
        }

        bool OpenFile(string file)
        {
            if (running) Stop("[OK] Stopped");
            try
            {
                var p = Tc6Xml.Load(file);
                program = p; rungs = RungLayout.Decompose(p); path = file;
                string map = MotionConfig.PathFor(file);
                config = File.Exists(map) ? MotionConfig.Load(map) : new MotionConfig();
                jammed.Clear();
                LoadIntoUi();
                Log("[OK] Opened " + file + (File.Exists(map) ? " (+ I/O map)" : ""));
                foreach (var r in rungs.Where(r => r.Raw != null)) Log("[!] Network kept read-only: " + r.RawReason);
                return true;
            }
            catch (Exception e) when (e is LdException || e is IOException || e is InvalidOperationException || e is UnauthorizedAccessException)
            {
                Fail("[X] Cannot open " + file + Environment.NewLine + e.Message);
                return false;
            }
        }

        void Save(bool saveAs)
        {
            ReadTags(); ReadMap();
            if (path == null || saveAs)
                using (var d = new SaveFileDialog { Filter = "PLCopen TC6 XML (*.xml)|*.xml", FileName = Path.GetFileName(path ?? "program.xml") })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    path = d.FileName;
                }
            try
            {
                program.Modified = Now();
                if (int.TryParse(scanBox.Text, out int ms) && ms > 0) program.ScanInterval = TimeSpan.FromMilliseconds(ms);
                Tc6Xml.Save(program, path);              // validates against the TC6 XSD, throws on any error
                config.Save(MotionConfig.PathFor(path));
                Log("[OK] Saved " + path + " (XSD valid) and " + Path.GetFileName(MotionConfig.PathFor(path)));
                foreach (string err in Engine.Validate(program)) Log("[!] Saved with program error: " + err);
            }
            catch (Exception e) when (e is LdException || e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
            {
                Fail("[X] NOT saved: " + e.Message);
            }
        }

        void Fail(string message)
        {
            Log(message);
            tabs.SelectedIndex = 3;
            if (Visible && Handle != IntPtr.Zero && !diagMode) MessageBox.Show(this, message, "IEC 61131-3 LD", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        void LoadIntoUi()
        {
            scanBox.Text = ((int)program.ScanInterval.TotalMilliseconds).ToString();
            FillTags();
            RefreshMapChoices(false);
            FillMap();
            Rebuild();
        }

        // Re-layout after any edit. Invalidates a previous run.
        void Rebuild()
        {
            try { RungLayout.Build(program, rungs); }
            catch (LdException e) { Log(e.Message); }
            Discard();
            ladder.Program = program; ladder.Rungs = rungs;
            ladder.Reload();
            int errors = Engine.Validate(program).Count;
            if (!running) status.Text = errors == 0 ? "STOP" : "STOP  [X] " + errors + " error(s), see Log on Run";
            ShowProps();
        }

        // Throw the run state away: the next Run or Step compiles the program again and starts cold.
        void Discard()
        {
            engine = null; loop = null; ladder.Engine = null;
            if (!running) status.Text = "STOP";
            ladder.Invalidate();
        }

        bool CanEdit()
        {
            if (running) Log("[!] Stop the PLC before editing");
            return !running;
        }

        // ------------------------------------------------------------------ ladder editing

        string DeclareIfNew(string name, VarClass cls, string type)
        {
            name = (name ?? "").Trim();
            if (name.Length > 0 && program.FindVariable(name) == null && !Literal.TryParse(name, IecType.BOOL, out _))
            {
                program.Variables.Add(new Variable { Name = name, Class = cls, TypeName = type });
                FillTags(); RefreshMapChoices(false);
            }
            return name;
        }

        string DefaultBool(bool writable)
        {
            var v = program.Variables.FirstOrDefault(x => !x.IsFb && x.TypeName.Equals("BOOL", StringComparison.OrdinalIgnoreCase) && (writable ? x.Class == VarClass.Output : true));
            return v?.Name ?? DeclareIfNew(writable ? "Y1" : "X1", writable ? VarClass.Output : VarClass.Input, "BOOL");
        }

        Rung EditableRung()
        {
            var r = ladder.SelectedRung;
            if (r == null) Log("[!] Select a rung first");
            else if (r.Raw != null) { Log("[!] This network is read-only (" + r.RawReason + ")"); return null; }
            return r;
        }

        void AddRung()
        {
            if (!CanEdit()) return;
            var r = Ld.Rung(Ld.NO(DefaultBool(false)), Ld.Coil(DefaultBool(true)));
            rungs.Insert(ladder.SelectedRung == null ? rungs.Count : rungs.IndexOf(ladder.SelectedRung) + 1, r);
            Rebuild(); ladder.Select(r, null);
        }

        void AddContact(bool parallel)
        {
            if (!CanEdit()) return;
            var r = EditableRung(); if (r == null) return;
            var n = Ld.NO(DefaultBool(false));
            var sel = ladder.SelectedNode is CoilNode ? null : ladder.SelectedNode;
            if (parallel && sel == null) { Log("[!] Select the contact or block to branch around"); return; }
            if (parallel) RungLayout.AddBranch(r, sel, n); else RungLayout.InsertAfter(r, sel, n);
            Rebuild(); ladder.Select(r, n);
        }

        void AddCoil()
        {
            if (!CanEdit()) return;
            var r = EditableRung(); if (r == null) return;
            var c = Ld.Coil(DefaultBool(true));
            r.Coils.Add(c);
            Rebuild(); ladder.Select(r, c);
        }

        void AddBlock(string type)
        {
            if (!CanEdit()) return;
            var r = EditableRung(); if (r == null) return;
            int i = 1;
            while (program.FindVariable(type.Replace("_", "") + i) != null) i++;
            var b = Ld.FB(type, type.Replace("_", "") + i);
            program.Variables.Add(new Variable { Name = b.InstanceName, Class = VarClass.Local, TypeName = type });
            RungLayout.InsertAfter(r, ladder.SelectedNode is CoilNode ? null : ladder.SelectedNode, b);
            FillTags(); Rebuild(); ladder.Select(r, b);
        }

        void DeleteSelection()
        {
            if (!CanEdit() || ladder.SelectedRung == null) return;
            var r = ladder.SelectedRung;
            if (ladder.SelectedNode == null) rungs.Remove(r);
            else if (r.Raw == null)
            {
                RungLayout.Remove(r, ladder.SelectedNode);
                if (ladder.SelectedNode is BlockNode b) { program.Variables.RemoveAll(v => v.IsFb && v.Name == b.InstanceName); FillTags(); }
            }
            Rebuild(); ladder.Select(rungs.Contains(r) ? r : null, null);
        }

        void MoveRung(int delta)
        {
            if (!CanEdit() || ladder.SelectedRung == null) return;
            var r = ladder.SelectedRung;
            int i = rungs.IndexOf(r), j = i + delta;
            if (j < 0 || j >= rungs.Count) return;
            rungs.RemoveAt(i); rungs.Insert(j, r);
            Rebuild(); ladder.Select(r, null);
        }

        void ShowProps()
        {
            updating = true;
            var r = ladder.SelectedRung; var n = ladder.SelectedNode;
            varBox.Visible = kindBox.Visible = n is ContactNode || n is CoilNode;
            commentBox.Visible = r != null && n == null && r.Raw == null;
            pinGrid.Visible = n is BlockNode;
            varBox.Enabled = kindBox.Enabled = commentBox.Enabled = !running; pinGrid.ReadOnly = running;
            if (r == null) propLabel.Text = "Select a rung or an element";
            else if (n == null)
            {
                propLabel.Text = "Rung " + (rungs.IndexOf(r) + 1) + (r.Raw != null ? "  [!] read-only: " + r.RawReason : "  - comment:");
                commentBox.Text = r.Comment ?? "";
            }
            else if (n is BlockNode b)
            {
                propLabel.Text = "Block " + b.TypeName + "  instance " + b.InstanceName;
                var ft = FbLibrary.Types[b.TypeName];
                pinGrid.Rows.Clear();
                foreach (var p in ft.Inputs.Skip(1)) pinGrid.Rows.Add(p.Name, "IN " + p.Type, b.Inputs.TryGetValue(p.Name, out string v) ? v : "");
                foreach (var p in ft.Outputs.Skip(1)) pinGrid.Rows.Add(p.Name, "OUT " + p.Type, b.Outputs.TryGetValue(p.Name, out string v) ? v : "");
                pinGrid.Columns[0].ReadOnly = pinGrid.Columns[1].ReadOnly = true;
            }
            else
            {
                bool coil = n is CoilNode;
                propLabel.Text = coil ? "Coil" : "Contact";
                varBox.Items.Clear();
                varBox.Items.AddRange(program.Variables.Where(v => !v.IsFb && v.TypeName.Equals("BOOL", StringComparison.OrdinalIgnoreCase) && !(coil && v.Class == VarClass.Input)).Select(v => (object)v.Name).ToArray());
                varBox.Text = coil ? ((CoilNode)n).Variable : ((ContactNode)n).Variable;
                kindBox.Items.Clear(); kindBox.Items.AddRange(coil ? CoilKinds : ContactKinds);
                kindBox.SelectedIndex = Math.Max(0, Array.IndexOf(coil ? CoilMods : ContactMods, coil ? ((CoilNode)n).Modifier : ((ContactNode)n).Modifier));
            }
            updating = false;
        }

        void ApplyVariable()
        {
            if (updating || running) return;
            var n = ladder.SelectedNode;
            string text = varBox.Text.Trim();
            if (n is ContactNode c && c.Variable != text && text.Length > 0) { c.Variable = DeclareIfNew(text, VarClass.Input, "BOOL"); Rebuild(); }
            else if (n is CoilNode k && k.Variable != text && text.Length > 0) { k.Variable = DeclareIfNew(text, VarClass.Output, "BOOL"); Rebuild(); }
        }

        void ApplyKind()
        {
            if (updating || running || kindBox.SelectedIndex < 0) return;
            if (ladder.SelectedNode is ContactNode c) c.Modifier = ContactMods[kindBox.SelectedIndex];
            else if (ladder.SelectedNode is CoilNode k) k.Modifier = CoilMods[kindBox.SelectedIndex];
            Rebuild();
        }

        void ApplyComment()
        {
            if (updating || running || ladder.SelectedRung == null || ladder.SelectedNode != null) return;
            if ((ladder.SelectedRung.Comment ?? "") == commentBox.Text) return;
            ladder.SelectedRung.Comment = commentBox.Text;
            Rebuild();
        }

        void ApplyPins()
        {
            if (updating || running || !(ladder.SelectedNode is BlockNode b)) return;
            var ft = FbLibrary.Types[b.TypeName];
            b.Inputs.Clear(); b.Outputs.Clear();
            foreach (DataGridViewRow row in pinGrid.Rows)
            {
                string pin = (string)row.Cells[0].Value, operand = (row.Cells[2].Value as string ?? "").Trim();
                if (operand.Length == 0) continue;
                if (((string)row.Cells[1].Value).StartsWith("IN")) b.Inputs[pin] = operand;
                else b.Outputs[pin] = DeclareIfNew(operand, VarClass.Output, ft.Outputs.First(o => o.Name == pin).Type.ToString());
            }
            BeginInvoke((Action)Rebuild);       // not inside the grid's own edit callback
        }

        // ------------------------------------------------------------------ tags

        void FillTags()
        {
            updating = true;
            tags.Rows.Clear();
            foreach (var v in program.Variables)
                tags.Rows.Add(v.Name, Classes[(int)v.Class], v.IsFb ? FbLibrary.Types[v.TypeName].Name : v.TypeName.ToUpperInvariant(), v.Initial ?? "", "");
            updating = false;
        }

        void ReadTags()
        {
            var list = new List<Variable>();
            foreach (DataGridViewRow row in tags.Rows)
            {
                string name = (row.Cells[0].Value as string ?? "").Trim();
                if (row.IsNewRow || name.Length == 0) continue;
                string init = (row.Cells[3].Value as string ?? "").Trim();
                list.Add(new Variable
                {
                    Name = name, Class = (VarClass)Math.Max(0, Array.IndexOf(Classes, row.Cells[1].Value as string)),
                    TypeName = row.Cells[2].Value as string ?? "BOOL", Initial = init.Length == 0 ? null : init,
                });
            }
            program.Variables = list;
        }

        void TagsEdited()
        {
            if (updating) return;
            if (running) { Log("[!] Stop the PLC before editing tags"); BeginInvoke((Action)FillTags); return; }
            ReadTags();
            RefreshMapChoices(false);
            BeginInvoke((Action)Rebuild);
        }

        void ToggleInput(int row, int col)
        {
            if (engine == null || row < 0 || col != 4 || tags.Rows[row].IsNewRow) return;
            var v = program.FindVariable(tags.Rows[row].Cells[0].Value as string ?? "");
            if (v == null || v.IsFb || v.Class != VarClass.Input || v.Type != IecType.BOOL) return;
            if (loop != null && loop.IsSensorDriven(v.Name)) { Log("[!] " + v.Name + " is driven by a sensor mapping"); return; }
            engine.Set(v.Name, !engine.GetBool(v.Name));
            RefreshLive();
        }

        // ------------------------------------------------------------------ I/O map

        static void SetItems(DataGridViewComboBoxColumn col, IEnumerable<string> items, IEnumerable<string> inUse)
        {
            col.Items.Clear();
            col.Items.Add("");
            col.Items.AddRange(items.Concat(inUse).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray<object>());
        }

        void RefreshMapChoices(bool report)
        {
            if (running) return;
            string reason = driver == null ? "[!] Not connected to SOLIDWORKS" : driver.Attach();
            attached = reason == null; loop = null;      // the next Run or Step binds again
            var mates = attached ? driver.MateNames.ToList() : new List<string>();
            mapInfo.Text = attached ? driver.Title + ": " + mates.Count + " dimension mate(s), " + driver.ComponentCount + " component(s)" : reason;
            if (report) Log(attached ? "[OK] " + mapInfo.Text : reason);
            IEnumerable<string> Bools(VarClass c) => program.Variables.Where(v => !v.IsFb && v.Class == c && v.TypeName.Equals("BOOL", StringComparison.OrdinalIgnoreCase)).Select(v => v.Name);
            SetItems((DataGridViewComboBoxColumn)outMap.Columns[0], Bools(VarClass.Output), config.Outputs.Select(o => o.Variable));
            SetItems((DataGridViewComboBoxColumn)outMap.Columns[1], mates, config.Outputs.Select(o => o.Mate));
            SetItems((DataGridViewComboBoxColumn)outMap.Columns[6], Bools(VarClass.Output), config.Outputs.Select(o => o.Retract));
            SetItems((DataGridViewComboBoxColumn)sensorMap.Columns[0], Bools(VarClass.Input), config.Sensors.Select(s => s.Variable));
            SetItems((DataGridViewComboBoxColumn)sensorMap.Columns[1], mates, config.Sensors.Select(s => s.Mate));
        }

        static string Num(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
        static double Num(object cell) => double.TryParse((cell as string ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;

        void FillMap()
        {
            updating = true;
            outMap.Rows.Clear(); sensorMap.Rows.Clear();
            foreach (var o in config.Outputs) outMap.Rows.Add(o.Variable ?? "", o.Mate ?? "", o.Kind.ToString(), Num(o.Off), Num(o.On), Num(o.Rate), o.Retract ?? "", o.ClosedCentre, "");
            foreach (var s in config.Sensors) sensorMap.Rows.Add(s.Variable ?? "", s.Mate ?? "", Num(s.Threshold), s.Below, Num(s.Window), Num(s.Hysteresis), "");
            updating = false;
        }

        void ReadMap()
        {
            if (updating) return;
            if (running) { Log("[!] Stop the PLC before editing the I/O map"); return; }
            config.Outputs.Clear(); config.Sensors.Clear();
            foreach (DataGridViewRow r in outMap.Rows)
                if (!r.IsNewRow && !string.IsNullOrEmpty(r.Cells[0].Value as string))
                    config.Outputs.Add(new OutputMapping
                    {
                        Variable = (string)r.Cells[0].Value, Mate = r.Cells[1].Value as string,
                        Kind = Enum.TryParse(r.Cells[2].Value as string, out ActuatorKind k) ? k : ActuatorKind.Servo,
                        Off = Num(r.Cells[3].Value), On = Num(r.Cells[4].Value), Rate = Num(r.Cells[5].Value),
                        Retract = string.IsNullOrWhiteSpace(r.Cells[6].Value as string) ? null : (string)r.Cells[6].Value,
                        ClosedCentre = r.Cells[7].Value is bool c && c,
                    });
            foreach (DataGridViewRow r in sensorMap.Rows)
                if (!r.IsNewRow && !string.IsNullOrEmpty(r.Cells[0].Value as string))
                    config.Sensors.Add(new SensorMapping
                    {
                        Variable = (string)r.Cells[0].Value, Mate = r.Cells[1].Value as string,
                        Threshold = Num(r.Cells[2].Value), Below = r.Cells[3].Value is bool b && b,
                        Window = Num(r.Cells[4].Value), Hysteresis = Num(r.Cells[5].Value),
                    });
        }

        // Fault injection: a jammed mate ignores its output until it is released. Works stopped or running.
        void ToggleJam(string mate)
        {
            if (string.IsNullOrEmpty(mate)) return;
            bool jam = jammed.Add(mate);
            if (!jam) jammed.Remove(mate);
            Log(jam ? "[!] Mate '" + mate + "' jammed: it stays where it is, whatever its output says" : "[OK] Mate '" + mate + "' released");
            ShowNow();
        }

        void ShowNow()
        {
            foreach (DataGridViewRow row in outMap.Rows)
            {
                if (row.IsNewRow) continue;
                string mate = row.Cells[1].Value as string;
                row.Cells[OutNow].Value = (attached && driver.TryRead(mate, out double d) ? Num(d) : "") + (mate != null && jammed.Contains(mate) ? " JAM" : "");
            }
            foreach (DataGridViewRow row in sensorMap.Rows)
                if (!row.IsNewRow && attached && driver.TryRead(row.Cells[1].Value as string, out double d)) row.Cells[SensorNow].Value = Num(d);
        }

        void MapEdited()
        {
            ReadMap();
            if (!updating && !running) Discard();
        }

        // ------------------------------------------------------------------ scan loop

        // Compile the program (cold start) and bind the I/O map. False = cannot run (reasons are in the log).
        bool Prepare()
        {
            ReadTags(); ReadMap();
            try { RungLayout.Build(program, rungs); engine = new Engine(program); }
            catch (LdException e) { Discard(); Fail("[X] Program has errors, not started:" + Environment.NewLine + e.Message); return false; }
            plcTime = TimeSpan.Zero;
            foreach (var o in config.Outputs) o.Spool = 0;      // cold start: valves hold until a coil is energised
            ladder.Program = program; ladder.Rungs = rungs; ladder.Engine = engine; ladder.Reload();
            Bind();
            return true;
        }

        // Attach to the active assembly and bind the I/O map to it. The engine state is kept; the mates
        // are read again, so motion continues from where the model is now.
        void Bind()
        {
            if (!int.TryParse(scanBox.Text, out int ms) || ms < 1) { ms = 50; scanBox.Text = "50"; Log("[!] Invalid scan time -> 50 ms"); }
            program.ScanInterval = TimeSpan.FromMilliseconds(ms);
            string reason = driver == null ? "[!] Not connected to SOLIDWORKS" : driver.Attach();
            attached = reason == null;
            if (!attached) Log(reason + " -> PLC runs without motion");
            loop = new ScanLoop(engine, attached ? config : new MotionConfig(), attached ? (IMateDriver)driver : new NoMates()) { Jammed = jammed };
            foreach (string p in loop.Bind()) Log(p + " -> mapping ignored");
            foreach (string m in jammed) Log("[!] Mate '" + m + "' is jammed (fault injection)");
            if (attached && driver.ComponentCount > LargeAssembly)
                Log("[!] Large assembly (" + driver.ComponentCount + " components): every scan that moves a mate solves the mates again. Expect scan overruns; raise the scan time or use a simplified configuration.");
            overruns = 0;
        }

        // An engine and a binding are in place. Compiles only when there is no engine: nothing has run yet,
        // or an edit, Open or New discarded it. Otherwise the state Stop kept is resumed.
        bool Ready(bool rebind)
        {
            if (engine == null) return Prepare();
            if (rebind || loop == null) Bind();
            return true;
        }

        int ScanMs => (int)program.ScanInterval.TotalMilliseconds;

        void Run()
        {
            if (running || !Ready(true)) return;
            running = true;
            timer.Interval = ScanMs;
            wall.Restart();
            timer.Start();
            Log("[OK] Run: scan " + ScanMs + " ms, " + (realTime.Checked ? "wall clock" : "simulated clock"));
            ShowProps();
        }

        void Stop(string message)
        {
            timer.Stop();
            bool was = running; running = false;
            if (was || !message.StartsWith("[OK]")) Log(message);
            status.Text = "STOP" + (engine != null ? "  (state kept, scan " + engine.ScanCount + ")" : "");
            ShowProps();
        }

        void Step()
        {
            if (running || !Ready(false)) return;
            ScanOnce();
        }

        void Tick()
        {
            if (inTick || !running) return;      // a slow rebuild must not stack up timer ticks
            inTick = true;
            var sw = Stopwatch.StartNew();
            try { ScanOnce(); }
            finally { inTick = false; }
            // Next scan one scan time after this one started. Setting Interval restarts the timer, so after an
            // overrun the message loop still gets a gap instead of a timer message that is always pending.
            if (running) timer.Interval = Math.Max(1, ScanMs - (int)sw.ElapsedMilliseconds);
        }

        void ScanOnce()
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (attached && !driver.StillActive()) { Discard(); Stop("[!] The assembly is no longer the active document -> stopped"); return; }
                loop.Scan(plcTime);
                plcTime += running && realTime.Checked ? wall.Elapsed : program.ScanInterval;
                wall.Restart();
                RefreshLive();
                long took = sw.ElapsedMilliseconds;
                status.Text = (running ? "RUN" : "STEP") + "  scan " + engine.ScanCount + "  t=" + plcTime.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s  " + took + " ms";
                // One slow scan (the first mate update after Run) is not a trend: warn at three in a row, once.
                if (!running || took <= ScanMs) { if (overruns < 3) overruns = 0; }
                else if (++overruns == 3)
                {
                    Log("[!] Scan + mate update took " + took + " ms, longer than the " + ScanMs + " ms scan time. Solving the mates is the bottleneck: "
                        + (realTime.Checked ? "motion steps get larger." : "the simulation runs slower than real time.") + " Raise the scan time or simplify the assembly.");
                }
            }
            catch (LdException e) { loop = null; Stop(e.Message); }      // loop = null: bind again before the next scan
            catch (COMException e) { loop = null; Stop("[X] SOLIDWORKS API error: " + e.Message); }
        }

        void RefreshLive()
        {
            ladder.Invalidate();
            if (engine == null) return;
            foreach (DataGridViewRow row in tags.Rows)
            {
                var v = row.IsNewRow ? null : program.FindVariable(row.Cells[0].Value as string ?? "");
                if (v != null && !v.IsFb) row.Cells[4].Value = Literal.Format(engine.Get(v.Name));
            }
            if (attached && loop != null) ShowNow();
        }

        // ------------------------------------------------------------------ diagnostics (tools/SwProbe)

        bool diagMode;

        public string Diag(string command, string arg)
        {
            if (InvokeRequired) return (string)Invoke((Func<string, string, string>)Diag, command, arg);
            diagMode = true;
            int logStart = log.TextLength;
            string NewLog() => log.Text.Substring(Math.Min(logStart, log.TextLength));
            try
            {
                switch (command)
                {
                    case "ping":
                        return "[OK] add-in alive; SOLIDWORKS " + app.RevisionNumber() + "; panel handle " + (IsHandleCreated ? "created" : "pending");
                    case "mates":
                    {
                        if (driver == null) return "[!] Not connected to SOLIDWORKS";
                        string reason = driver.Attach();
                        if (reason != null) return reason;
                        return "[OK] " + driver.Title + " (" + driver.ComponentCount + " components)\n" + string.Join("\n", driver.MateNames.Select(m =>
                            m + " = " + (driver.TryRead(m, out double v) ? Num(v) : "?") + (driver.IsAngle(m) ? " deg" : " mm")));
                    }
                    case "write":       // "Mate=value"
                    {
                        if (driver == null) return "[!] Not connected to SOLIDWORKS";
                        string reason = driver.Attach();
                        if (reason != null) return reason;
                        var kv = arg.Split('=');
                        if (!driver.TryWrite(kv[0], Num(kv[1]))) return "[X] mate '" + kv[0] + "' not found or value rejected";
                        var sw = Stopwatch.StartNew();
                        driver.Commit();
                        return driver.TryRead(kv[0], out double back) ? "[OK] " + kv[0] + " = " + Num(back) + " after mate update (" + sw.ElapsedMilliseconds + " ms)" : "[X] read back failed";
                    }
                    case "open":
                        return OpenFile(arg) ? "[OK] opened\n" + NewLog() : NewLog();
                    case "set":         // "Var=1,Var2=0"
                        if (!Ready(false)) return NewLog();
                        foreach (var kv in arg.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=')))
                            engine.Set(kv[0], kv[1] == "1");
                        return "[OK] set " + arg + "\n" + NewLog();
                    case "scan":        // synchronous scans: returns one line per scan with all variables and mapped mates
                    {
                        if (!Ready(false)) return NewLog();
                        var sb = new StringBuilder();
                        for (int i = int.Parse(arg); i > 0; i--)
                        {
                            var t = plcTime;                                // the PLC time this scan executes at
                            ScanOnce();
                            if (engine == null || loop == null) break;      // stopped by an error, the reason is in the log
                            sb.Append("t=").Append(t.TotalMilliseconds).Append(' ').Append(string.Join(" ", engine.VariableNames.Select(n => n + "=" + Literal.Format(engine.Get(n)))));
                            foreach (var o in config.Outputs) sb.Append(' ').Append(o.Mate).Append('=').Append(attached && driver.TryRead(o.Mate, out double v) ? Num(v) : "?");
                            sb.Append('\n');
                        }
                        return sb + NewLog();
                    }
                    case "run": Run(); return (running ? "[OK] running\n" : "[X] not running\n") + NewLog();
                    case "stop": Stop("[OK] Stopped"); return "[OK] " + status.Text;
                    case "status": return status.Text + "\n" + NewLog();
                    case "log": return log.Text;
                    case "tab": tabs.SelectedIndex = int.Parse(arg); return "[OK] tab " + arg;
                    case "select":      // "rung" or "rung,leafIndex" (leaves, then coils)
                    {
                        var ix = arg.Split(',').Select(int.Parse).ToArray();
                        var nodes = RungLayout.Leaves(rungs[ix[0]].Logic).Concat(rungs[ix[0]].Coils).ToList();
                        ladder.Select(rungs[ix[0]], ix.Length > 1 ? nodes[ix[1]] : null);
                        return "[OK] selected " + propLabel.Text;
                    }
                    case "edit":        // rung, contact, branch, coil, delete, up, down, or an FB type name
                        switch (arg)
                        {
                            case "rung": AddRung(); break;
                            case "contact": AddContact(false); break;
                            case "branch": AddContact(true); break;
                            case "coil": AddCoil(); break;
                            case "delete": DeleteSelection(); break;
                            case "up": MoveRung(-1); break;
                            case "down": MoveRung(1); break;
                            default: AddBlock(arg); break;
                        }
                        return "[OK] " + rungs.Count + " rung(s), " + program.Elements.Count + " element(s)\n" + NewLog();
                    case "var": varBox.Text = arg; ApplyVariable(); return "[OK] " + arg + "\n" + NewLog();
                    case "kind": kindBox.SelectedIndex = int.Parse(arg); ApplyKind(); return "[OK] kind " + arg;
                    case "save":        // writes a copy: the panel's current file stays what it was
                    {
                        string keep = path;
                        path = arg; Save(false); path = keep;
                        return NewLog();
                    }
                    case "jam":         // "Mate=1" jams, "Mate=0" releases
                    {
                        var kv = arg.Split('=');
                        if (jammed.Contains(kv[0]) != (kv[1] == "1")) ToggleJam(kv[0]);
                        return "[OK] jammed: " + string.Join(", ", jammed) + "\n" + NewLog();
                    }
                    default: return "[X] unknown command " + command;
                }
            }
            catch (Exception e) { return "[X] " + e; }
            finally { diagMode = false; }
        }
    }
}
