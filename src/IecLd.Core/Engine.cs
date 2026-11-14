// LD solver. Evaluation model mirrors Beremiz PLCGenerator.py (ComputeProgram / GeneratePaths /
// ExtractModifier / AddTrigger) so that results can be compared scan by scan with Beremiz + MatIEC.
// See SOURCES.md EV-1..EV-9 for each rule.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace IecLd.Core
{
    public sealed class Engine
    {
        public readonly LdProgram Program;
        public TimeSpan Now { get; private set; }
        public long ScanCount { get; private set; }
        /// <summary>Power state per element id after the last scan (contacts: output; coils: input).</summary>
        public readonly Dictionary<int, bool> Power = new Dictionary<int, bool>();

        readonly Dictionary<string, object> vars = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Fb> fbs = new Dictionary<string, Fb>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, Element> byId = new Dictionary<int, Element>();
        readonly Dictionary<int, object> constants = new Dictionary<int, object>();     // InVariable literals
        readonly Dictionary<(int Owner, int Contact), bool> edgeMem = new Dictionary<(int, int), bool>();
        readonly HashSet<int> executed = new HashSet<int>();
        readonly List<Element> sinks = new List<Element>(), blocks = new List<Element>();

        sealed class Ctx { public int Owner; public Dictionary<int, bool> Edge = new Dictionary<int, bool>(); }

        static readonly Regex IdentRx = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // [!] UNVERIFIED: partial keyword list (see SOURCES.md V-1).
            "TRUE", "FALSE", "AND", "OR", "XOR", "NOT", "MOD", "IF", "THEN", "ELSE", "ELSIF", "END_IF", "CASE", "OF",
            "FOR", "TO", "BY", "DO", "WHILE", "REPEAT", "UNTIL", "EXIT", "RETURN", "VAR", "END_VAR", "PROGRAM",
            "FUNCTION", "FUNCTION_BLOCK", "CONFIGURATION", "RESOURCE", "TASK", "WITH", "ON", "AT", "RETAIN",
            "CONSTANT", "ARRAY", "STRUCT", "TYPE", "EN", "ENO", "BOOL", "SINT", "INT", "DINT", "LINT", "USINT",
            "UINT", "UDINT", "ULINT", "REAL", "LREAL", "TIME", "DATE", "TOD", "DT", "STRING", "WSTRING", "BYTE",
            "WORD", "DWORD", "LWORD",
        };

        public Engine(LdProgram program)
        {
            Program = program;
            var errors = Compile();
            if (errors.Count > 0) throw new LdException(errors);
            Reset();
        }

        /// <summary>All validation errors of a program (empty list = runnable).</summary>
        public static List<string> Validate(LdProgram program)
        {
            try { new Engine(program); return new List<string>(); }
            catch (LdException e) { return e.Errors.ToList(); }
        }

        /// <summary>Cold restart: variables to initial values, FB instances and edge memories cleared.</summary>
        public void Reset()
        {
            vars.Clear(); fbs.Clear(); edgeMem.Clear(); Power.Clear(); executed.Clear();
            Now = TimeSpan.Zero; ScanCount = 0;
            foreach (var v in Program.Variables)
            {
                if (v.IsFb) fbs[v.Name] = new Fb(FbLibrary.Types[v.TypeName]);
                else if (v.Initial == null) vars[v.Name] = Literal.Default(v.Type);
                else { Literal.TryParse(v.Initial, v.Type, out var init); vars[v.Name] = init; }
            }
        }

        public IEnumerable<string> VariableNames => Program.Variables.Where(v => !v.IsFb).Select(v => v.Name);
        public object Get(string name) => vars[name];
        public bool GetBool(string name) => (bool)vars[name];
        public Fb GetFb(string instance) => fbs[instance];

        public void Set(string name, object value)
        {
            var v = Program.FindVariable(name);
            if (v == null || v.IsFb) throw new LdException("[X] Unknown variable '" + name + "'");
            switch (v.Type)
            {
                case IecType.BOOL: vars[name] = Convert.ToBoolean(value); break;
                case IecType.INT: vars[name] = Convert.ToInt16(value); break;
                case IecType.DINT: vars[name] = Convert.ToInt32(value); break;
                case IecType.REAL: vars[name] = Convert.ToSingle(value); break;
                default: vars[name] = value is TimeSpan t ? t : TimeSpan.FromMilliseconds(Convert.ToDouble(value)); break;
            }
        }

        /// <summary>One scan. 'now' is the PLC clock used by the timers (monotonic).</summary>
        public void Scan(TimeSpan now)
        {
            Now = now;
            executed.Clear();
            // EV-1: coils and output variables first, in position order (top to bottom, left to right).
            foreach (var s in sinks)
            {
                var ctx = new Ctx { Owner = s.Id };
                if (s.Kind == ElementKind.Coil) SolveCoil(s, ctx);
                else if (s.In.Connections.Count > 0)
                    vars[s.Variable] = TypeOfVar(s.Variable) == IecType.BOOL ? EvalPower(s.In, ctx) : EvalOut(s.In.Connections[0], ctx);
            }
            // EV-2: blocks not reached from any coil / output variable run afterwards, in position order.
            foreach (var b in blocks) if (!executed.Contains(b.Id)) ExecBlock(b);
            ScanCount++;
        }

        void SolveCoil(Element coil, Ctx ctx)
        {
            if (coil.In.Connections.Count == 0) return;         // EV-3: unconnected coil is skipped
            bool p = EvalPower(coil.In, ctx);
            Power[coil.Id] = p;
            switch (coil.Modifier)                                // EV-4: coil types
            {
                case Modifier.Negated: vars[coil.Variable] = !p; break;
                case Modifier.Set: if (p) vars[coil.Variable] = true; break;
                case Modifier.Reset: if (p) vars[coil.Variable] = false; break;
                default: vars[coil.Variable] = p; break;
            }
        }

        // EV-5: several connections on one input = wired OR. Every branch is evaluated (no short
        // circuit) because edge memories and FB calls behind a branch must run every scan.
        bool EvalPower(Pin pin, Ctx ctx)
        {
            bool r = false;
            foreach (var c in pin.Connections) r |= (bool)EvalOut(c, ctx);
            return r;
        }

        object EvalOut(Connection c, Ctx ctx)
        {
            var src = byId[c.RefId];
            switch (src.Kind)
            {
                case ElementKind.LeftRail: return true;
                case ElementKind.Contact: return EvalContact(src, ctx);
                case ElementKind.Coil: return EvalPower(src.In, ctx);      // EV-6: a coil passes its input power on
                case ElementKind.InVariable:
                    return constants.TryGetValue(src.Id, out var k) ? k : vars[src.Variable];
                default:                                                      // Block
                    if (!executed.Contains(src.Id)) ExecBlock(src);          // EV-7: FB runs once per scan, on first use
                    return fbs[src.InstanceName].V[c.FormalParameter ?? src.Outputs[0].Name];
            }
        }

        bool EvalContact(Element e, Ctx ctx)
        {
            bool left = EvalPower(e.In, ctx);
            bool v = (bool)vars[e.Variable], cond;
            switch (e.Modifier)
            {
                case Modifier.None: cond = v; break;
                case Modifier.Negated: cond = !v; break;
                default:
                    // EV-8: P / N contacts behave as an R_TRIG / F_TRIG instance clocked by the variable,
                    // one instance per (consuming coil or block, contact), called every scan regardless
                    // of the left link. [!] UNVERIFIED vs the standard text: an N contact on a FALSE
                    // variable conducts on the first scan after a cold restart (F_TRIG behaviour).
                    if (!ctx.Edge.TryGetValue(e.Id, out cond))
                    {
                        bool clk = e.Modifier == Modifier.Rising ? v : !v;
                        edgeMem.TryGetValue((ctx.Owner, e.Id), out bool m);
                        cond = clk && !m;
                        edgeMem[(ctx.Owner, e.Id)] = clk;
                        ctx.Edge[e.Id] = cond;
                    }
                    break;
            }
            return Power[e.Id] = left && cond;
        }

        void ExecBlock(Element b)
        {
            executed.Add(b.Id);
            var fb = fbs[b.InstanceName];
            var ctx = new Ctx { Owner = b.Id };
            foreach (var pin in b.Inputs)
            {
                if (pin.Connections.Count == 0) continue;                    // unconnected input keeps its value
                fb.V[pin.Name] = PinType(fb.Type.Inputs, pin.Name) == IecType.BOOL ? EvalPower(pin, ctx) : EvalOut(pin.Connections[0], ctx);
            }
            fb.Exec(Now);
        }

        // ---------------------------------------------------------------- compile / validate

        IecType TypeOfVar(string name) => Program.FindVariable(name).Type;
        static IecType PinType((string Name, IecType Type)[] pins, string name) =>
            pins.First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Type;

        // EV-9: Beremiz SortInstances - same row when |dy| < 10, then by x; otherwise by y.
        static int Compare(Element a, Element b) =>
            Math.Abs(a.Y - b.Y) < 10 ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y);

        static void StableSort(List<Element> list)
        {
            for (int i = 1; i < list.Count; i++)
                for (int j = i; j > 0 && Compare(list[j - 1], list[j]) > 0; j--)
                    (list[j - 1], list[j]) = (list[j], list[j - 1]);
        }

        List<string> Compile()
        {
            var err = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in Program.Variables)
            {
                if (v.Name == null || !IdentRx.IsMatch(v.Name) || v.Name.Contains("__") || v.Name.EndsWith("_") || Reserved.Contains(v.Name)
                    || FbLibrary.Types.ContainsKey(v.Name))
                    err.Add("[X] Invalid variable name '" + v.Name + "'");
                else if (!seen.Add(v.Name)) err.Add("[X] Duplicate variable '" + v.Name + "'");
                if (v.IsFb)
                {
                    if (v.Class != VarClass.Local) err.Add("[X] FB instance '" + v.Name + "' must be declared in VAR");
                    if (v.Initial != null) err.Add("[X] FB instance '" + v.Name + "' cannot have an initial value");
                }
                else if (!Enum.TryParse(v.TypeName, true, out IecType t) || !Enum.IsDefined(typeof(IecType), t) || char.IsDigit(v.TypeName[0]))
                    err.Add("[X] Variable '" + v.Name + "': unsupported type '" + v.TypeName + "'");
                else if (v.Initial != null && !Literal.TryParse(v.Initial, t, out _))
                    err.Add("[X] Variable '" + v.Name + "': invalid " + t + " initial value '" + v.Initial + "'");
            }
            if (err.Count > 0) return err;

            foreach (var e in Program.Elements)
            {
                if (byId.ContainsKey(e.Id)) err.Add("[X] Duplicate localId " + e.Id);
                byId[e.Id] = e;
            }
            var usedInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in Program.Elements)
            {
                string at = e.Kind + " #" + e.Id;
                switch (e.Kind)
                {
                    case ElementKind.Contact:
                    case ElementKind.Coil:
                        var bv = Program.FindVariable(e.Variable ?? "");
                        if (bv == null || bv.IsFb || bv.Type != IecType.BOOL) err.Add("[X] " + at + ": '" + e.Variable + "' is not a declared BOOL variable");
                        else if (e.Kind == ElementKind.Coil && bv.Class == VarClass.Input) err.Add("[X] " + at + ": cannot write VAR_INPUT '" + e.Variable + "'");
                        bool okMod = e.Kind == ElementKind.Contact
                            ? e.Modifier != Modifier.Set && e.Modifier != Modifier.Reset
                            : e.Modifier != Modifier.Rising && e.Modifier != Modifier.Falling;
                        if (!okMod) err.Add("[X] " + at + ": modifier " + e.Modifier + " not supported");
                        if (e.Kind == ElementKind.Contact && e.In.Connections.Count == 0) err.Add("[X] " + at + " '" + e.Variable + "' must be connected");
                        CheckPin(e.In, IecType.BOOL, at, err);
                        if (e.Kind == ElementKind.Coil) sinks.Add(e);
                        break;
                    case ElementKind.RightRail:
                        foreach (var p in e.Inputs) CheckPin(p, IecType.BOOL, at, err);
                        break;
                    case ElementKind.OutVariable:
                        var ov = Program.FindVariable(e.Variable ?? "");
                        if (ov == null || ov.IsFb) err.Add("[X] " + at + ": '" + e.Variable + "' is not a declared variable");
                        else if (ov.Class == VarClass.Input) err.Add("[X] " + at + ": cannot write VAR_INPUT '" + e.Variable + "'");
                        else
                        {
                            if (ov.Type != IecType.BOOL && e.In.Connections.Count > 1) err.Add("[X] " + at + ": only one connection allowed on a non-BOOL value");
                            CheckPin(e.In, ov.Type, at, err);
                            sinks.Add(e);
                        }
                        break;
                    case ElementKind.Block:
                        if (!FbLibrary.Types.TryGetValue(e.TypeName ?? "", out var ft)) { err.Add("[X] " + at + ": unknown block type '" + e.TypeName + "'"); break; }
                        var iv = Program.FindVariable(e.InstanceName ?? "");
                        if (iv == null || !string.Equals(iv.TypeName, e.TypeName, StringComparison.OrdinalIgnoreCase))
                            err.Add("[X] " + at + ": instance '" + e.InstanceName + "' is not declared as " + e.TypeName);
                        else if (!usedInstances.Add(e.InstanceName)) err.Add("[X] " + at + ": instance '" + e.InstanceName + "' is used by more than one block");
                        foreach (var p in e.Inputs)
                        {
                            if (!ft.Inputs.Any(i => string.Equals(i.Name, p.Name, StringComparison.OrdinalIgnoreCase))) { err.Add("[X] " + at + ": unknown input '" + p.Name + "'"); continue; }
                            var pt = PinType(ft.Inputs, p.Name);
                            if (pt != IecType.BOOL && p.Connections.Count > 1) err.Add("[X] " + at + "." + p.Name + ": only one connection allowed on a non-BOOL value");
                            CheckPin(p, pt, at + "." + p.Name, err);
                        }
                        foreach (var p in e.Outputs)
                            if (!ft.Outputs.Any(o => string.Equals(o.Name, p.Name, StringComparison.OrdinalIgnoreCase))) err.Add("[X] " + at + ": unknown output '" + p.Name + "'");
                        if (e.Outputs.Count == 0) err.Add("[X] " + at + ": block has no outputs");
                        blocks.Add(e);
                        break;
                }
            }
            if (err.Count > 0) return err;
            // Feedback loops in the wiring cannot be solved by this engine.
            var state = new Dictionary<int, int>();
            foreach (var e in Program.Elements)
                if (HasCycle(e, state)) { err.Add("[X] Wiring loop through element #" + e.Id); break; }
            StableSort(sinks);
            StableSort(blocks);
            return err;
        }

        bool HasCycle(Element e, Dictionary<int, int> state)
        {
            if (state.TryGetValue(e.Id, out int s)) return s == 1;
            state[e.Id] = 1;
            foreach (var c in e.Inputs.SelectMany(p => p.Connections))
                if (HasCycle(byId[c.RefId], state)) return true;
            state[e.Id] = 2;
            return false;
        }

        void CheckPin(Pin pin, IecType want, string at, List<string> err)
        {
            foreach (var c in pin.Connections)
            {
                if (!byId.TryGetValue(c.RefId, out var src)) { err.Add("[X] " + at + ": connection to missing element #" + c.RefId); continue; }
                IecType? got = null;
                switch (src.Kind)
                {
                    case ElementKind.LeftRail:
                    case ElementKind.Contact:
                    case ElementKind.Coil:
                        got = IecType.BOOL; break;
                    case ElementKind.Block:
                        if (!FbLibrary.Types.TryGetValue(src.TypeName ?? "", out var ft)) break;       // reported at the block
                        string pn = c.FormalParameter ?? (src.Outputs.Count == 1 ? src.Outputs[0].Name : null);
                        var o = ft.Outputs.Where(x => string.Equals(x.Name, pn, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (o.Count == 0) err.Add("[X] " + at + ": block #" + src.Id + " has no output '" + c.FormalParameter + "'");
                        else got = o[0].Type;
                        break;
                    case ElementKind.InVariable:
                        var v = Program.FindVariable(src.Variable ?? "");
                        if (v != null && !v.IsFb) got = v.Type;
                        else if (v == null && Literal.TryParse(src.Variable, want, out var k))
                        {
                            if (constants.TryGetValue(src.Id, out var prev) && !prev.Equals(k)) err.Add("[X] InVariable #" + src.Id + " feeds pins of different types");
                            constants[src.Id] = k; got = want;
                        }
                        else err.Add("[X] " + at + ": '" + src.Variable + "' is neither a declared variable nor a valid " + want + " literal");
                        break;
                    default:
                        err.Add("[X] " + at + ": cannot take a connection from " + src.Kind + " #" + src.Id); break;
                }
                if (got != null && got != want) err.Add("[X] " + at + ": type mismatch, needs " + want + " but #" + src.Id + " provides " + got);
            }
        }
    }
}
