// Rung tree (series / parallel) used by the editor, with conversion to and from the TC6 element graph.
// Build() lays elements out on a 10 px lattice so the position-based evaluation order (EV-9) is unambiguous.
using System;
using System.Collections.Generic;
using System.Linq;

namespace IecLd.Core
{
    public abstract class Node { public int ElementId; }
    public sealed class ContactNode : Node { public string Variable; public Modifier Modifier; }
    public sealed class CoilNode : Node { public string Variable; public Modifier Modifier; }
    public sealed class SeriesNode : Node { public List<Node> Items = new List<Node>(); }
    public sealed class ParallelNode : Node { public List<SeriesNode> Branches = new List<SeriesNode>(); }

    /// <summary>FB in the power path: first input is fed by the rung, first output continues it.</summary>
    public sealed class BlockNode : Node
    {
        public string TypeName, InstanceName;
        public Dictionary<string, string> Inputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);    // pin -> variable or literal
        public Dictionary<string, string> Outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // pin -> variable
    }

    public sealed class Rung
    {
        public string Comment;
        public SeriesNode Logic = new SeriesNode();
        public List<CoilNode> Coils = new List<CoilNode>();
        /// <summary>Non-null for a network that is not a plain series/parallel rung: kept as is, read-only in the editor.</summary>
        public List<Element> Raw;
        public string RawReason;
        /// <summary>Vertical extent in the last Build() layout (for hit testing).</summary>
        public int Top, Bottom;
    }

    public static class RungLayout
    {
        const int RailX = 20, X0 = 40, Cell = 70, Row = 50, PinPitch = 20, BlockW = 70, VarW = 70;

        // ------------------------------------------------------------------ tree -> graph

        /// <summary>Regenerate program.Elements from rungs (ids, positions and wires are reassigned).</summary>
        public static void Build(LdProgram p, IList<Rung> rungs)
        {
            var b = new Builder();
            int y = 60;
            // Pass 1: widest logic decides the common coil column.
            int coilX = X0 + Math.Max(Cell, rungs.Where(r => r.Raw == null).Select(r => Measure(r.Logic)).DefaultIfEmpty(0).Max());
            foreach (var r in rungs)
            {
                r.Top = y - 30;
                if (!string.IsNullOrEmpty(r.Comment))
                {
                    b.Add(new Element { Kind = ElementKind.Comment, X = X0, Y = y - 20, Width = 400, Height = 24, Variable = r.Comment });
                    y += 30;
                }
                y += r.Raw != null ? b.AddRaw(r.Raw, y) : b.AddRung(r, y, coilX);
                r.Bottom = y;
                y += 30;
            }
            p.Elements = b.Elements;
        }

        static int Measure(Node n)
        {
            switch (n)
            {
                case SeriesNode s: return s.Items.Sum(Measure);
                case ParallelNode par: return par.Branches.Max(Measure);
                case BlockNode blk: return (blk.Inputs.Count > 0 ? 100 : 20) + BlockW + (blk.Outputs.Count > 0 ? 100 : 20);
                default: return Cell;
            }
        }

        sealed class Builder
        {
            public List<Element> Elements = new List<Element>();
            readonly Dictionary<(int, string), (int X, int Y)> outPoint = new Dictionary<(int, string), (int, int)>();

            public Element Add(Element e) { e.Id = Elements.Count + 1; Elements.Add(e); return e; }

            Connection Wire(Connection src, int cx, int cy, int joinX)
            {
                var (sx, sy) = outPoint[(src.RefId, src.FormalParameter ?? "")];
                var c = new Connection { RefId = src.RefId, FormalParameter = src.FormalParameter };
                c.Points.Add((cx, cy));
                if (sy != cy) { c.Points.Add((joinX, cy)); c.Points.Add((joinX, sy)); }
                c.Points.Add((sx, sy));
                return c;
            }

            Pin PinIn(Element e, string name, int relY, IEnumerable<Connection> sources, int joinX)
            {
                var pin = new Pin { Name = name, RelX = 0, RelY = relY };
                pin.Connections.AddRange(sources.Select(s => Wire(s, e.X, e.Y + relY, joinX)));
                e.Inputs.Add(pin);
                return pin;
            }

            Connection PinOut(Element e, string name, int relY)
            {
                e.Outputs.Add(new Pin { Name = name, RelX = e.Width, RelY = relY });
                outPoint[(e.Id, name ?? "")] = (e.X + e.Width, e.Y + relY);
                return new Connection { RefId = e.Id, FormalParameter = name };
            }

            public int AddRung(Rung r, int y, int coilX)
            {
                var rail = Add(new Element { Kind = ElementKind.LeftRail, X = RailX, Y = y - 20, Width = 3 });
                var power = new List<Connection> { PinOut(rail, "", 20) };
                power[0].FormalParameter = null;
                outPoint[(rail.Id, "")] = (RailX + 3, y);
                int depth = Row;
                Place(r.Logic, X0, y, power, out var outs, out int d);
                depth = Math.Max(Math.Max(depth, d), r.Coils.Count * Row);
                rail.Height = Math.Max(40, depth);
                if (r.Coils.Count > 0)
                {
                    var right = Add(new Element { Kind = ElementKind.RightRail, X = coilX + Cell, Y = y - 20, Width = 3, Height = rail.Height });
                    for (int i = 0; i < r.Coils.Count; i++)
                    {
                        var cn = r.Coils[i];
                        int cy = y + i * Row;
                        var coil = Add(new Element { Kind = ElementKind.Coil, X = coilX + 25, Y = cy - 8, Width = 21, Height = 15, Variable = cn.Variable, Modifier = cn.Modifier });
                        cn.ElementId = coil.Id;
                        PinIn(coil, null, 8, outs, coilX + 8);
                        PinIn(right, null, 20 + i * Row, new[] { PinOut(coil, null, 8) }, right.X - 8);
                    }
                }
                return depth;
            }

            // Places n with its power line at y; inputs feed it; returns its outputs, width and depth.
            int Place(Node n, int x, int y, List<Connection> inputs, out List<Connection> outputs, out int depth)
            {
                switch (n)
                {
                    case SeriesNode s:
                        int w = 0; depth = Row; outputs = inputs;
                        foreach (var item in s.Items)
                        {
                            w += Place(item, x + w, y, outputs, out outputs, out int d);
                            depth = Math.Max(depth, d);
                        }
                        return w;
                    case ParallelNode par:
                        if (par.Branches.Count < 2 || par.Branches.Any(br => br.Items.Count == 0))
                            throw new LdException("[X] A parallel branch needs at least two non-empty branches");
                        int width = 0; depth = 0; outputs = new List<Connection>();
                        foreach (var br in par.Branches)
                        {
                            width = Math.Max(width, Place(br, x, y + depth, inputs, out var o, out int d));
                            outputs.AddRange(o);
                            depth += d;
                        }
                        return width;
                    case ContactNode c:
                        var ce = Add(new Element { Kind = ElementKind.Contact, X = x + 25, Y = y - 8, Width = 21, Height = 15, Variable = c.Variable, Modifier = c.Modifier });
                        c.ElementId = ce.Id;
                        PinIn(ce, null, 8, inputs, x + 8);
                        outputs = new List<Connection> { PinOut(ce, null, 8) };
                        depth = Row;
                        return Cell;
                    case BlockNode blk:
                        if (!FbLibrary.Types.TryGetValue(blk.TypeName ?? "", out var ft)) throw new LdException("[X] Unknown block type '" + blk.TypeName + "'");
                        int bx = x + (blk.Inputs.Count > 0 ? 100 : 20), rows = Math.Max(ft.Inputs.Length, ft.Outputs.Length);
                        // Operand variables first so their ids exist before the block is wired.
                        var operands = new Dictionary<string, Connection>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 1; i < ft.Inputs.Length; i++)
                            if (blk.Inputs.TryGetValue(ft.Inputs[i].Name, out string operand) && !string.IsNullOrWhiteSpace(operand))
                            {
                                var iv = Add(new Element { Kind = ElementKind.InVariable, X = x + 16, Y = y + i * PinPitch - 8, Width = VarW, Height = 16, Variable = operand.Trim() });
                                operands[ft.Inputs[i].Name] = PinOut(iv, null, 8);
                            }
                        var be = Add(new Element { Kind = ElementKind.Block, X = bx, Y = y - 30, Width = BlockW, Height = 30 + rows * PinPitch, TypeName = ft.Name, InstanceName = blk.InstanceName });
                        blk.ElementId = be.Id;
                        for (int i = 0; i < ft.Inputs.Length; i++)
                            PinIn(be, ft.Inputs[i].Name, 30 + i * PinPitch,
                                i == 0 ? inputs : operands.TryGetValue(ft.Inputs[i].Name, out var oc) ? new List<Connection> { oc } : new List<Connection>(), x + 8);
                        outputs = new List<Connection>();
                        for (int i = 0; i < ft.Outputs.Length; i++)
                        {
                            var po = PinOut(be, ft.Outputs[i].Name, 30 + i * PinPitch);
                            if (i == 0) outputs.Add(po);
                            else if (blk.Outputs.TryGetValue(ft.Outputs[i].Name, out string target) && !string.IsNullOrWhiteSpace(target))
                            {
                                var ov = Add(new Element { Kind = ElementKind.OutVariable, X = bx + BlockW + 20, Y = y + i * PinPitch - 8, Width = VarW, Height = 16, Variable = target.Trim() });
                                PinIn(ov, null, 8, new[] { po }, ov.X - 8);
                            }
                        }
                        depth = Math.Max(Row, rows * PinPitch + 20);
                        return Measure(blk);
                    default:
                        throw new LdException("[X] Unexpected node " + n?.GetType().Name);
                }
            }

            // Foreign network: copy with new ids, moved so that its top is at y.
            public int AddRaw(List<Element> raw, int y)
            {
                int top = raw.Min(e => e.Y), dy = y - 20 - top, bottom = raw.Max(e => e.Y + e.Height);
                var map = new Dictionary<int, int>();
                for (int i = 0; i < raw.Count; i++) map[raw[i].Id] = Elements.Count + 1 + i;
                Pin Copy(Pin p) => new Pin
                {
                    Name = p.Name, RelX = p.RelX, RelY = p.RelY,
                    Connections = p.Connections.Select(c => new Connection
                    {
                        RefId = map.TryGetValue(c.RefId, out int id) ? id : c.RefId, FormalParameter = c.FormalParameter,
                        Points = c.Points.Select(q => (q.X, q.Y + dy)).ToList(),
                    }).ToList(),
                };
                foreach (var e in raw)
                    Add(new Element
                    {
                        Kind = e.Kind, X = e.X, Y = e.Y + dy, Width = e.Width, Height = e.Height, Variable = e.Variable, Modifier = e.Modifier,
                        TypeName = e.TypeName, InstanceName = e.InstanceName, Inputs = e.Inputs.Select(Copy).ToList(), Outputs = e.Outputs.Select(Copy).ToList(),
                    });
                return Math.Max(Row, bottom - top);
            }
        }

        // ------------------------------------------------------------------ tree editing

        static SeriesNode ParentOf(SeriesNode root, Node target)
        {
            if (root.Items.Contains(target)) return root;
            foreach (var item in root.Items)
            {
                var found = item is SeriesNode s ? ParentOf(s, target)
                    : item is ParallelNode p ? p.Branches.Select(b => ParentOf(b, target)).FirstOrDefault(x => x != null) : null;
                if (found != null) return found;
            }
            return null;
        }

        static ParallelNode ParallelOwning(Node root, SeriesNode branch)
        {
            switch (root)
            {
                case ParallelNode p:
                    return p.Branches.Contains(branch) ? p : p.Branches.Select(b => ParallelOwning(b, branch)).FirstOrDefault(x => x != null);
                case SeriesNode s:
                    return s.Items.Select(i => ParallelOwning(i, branch)).FirstOrDefault(x => x != null);
                default: return null;
            }
        }

        /// <summary>Insert node in series right after 'after' (or at the end of the rung logic).</summary>
        public static void InsertAfter(Rung rung, Node after, Node node)
        {
            var parent = after == null ? null : ParentOf(rung.Logic, after);
            if (parent == null) rung.Logic.Items.Add(node);
            else parent.Items.Insert(parent.Items.IndexOf(after) + 1, node);
        }

        /// <summary>Put node in parallel with 'around' (adds a branch when 'around' already is a whole branch).</summary>
        public static void AddBranch(Rung rung, Node around, Node node)
        {
            var parent = around == null ? null : ParentOf(rung.Logic, around);
            if (parent == null) { InsertAfter(rung, null, node); return; }
            var owner = parent.Items.Count == 1 ? ParallelOwning(rung.Logic, parent) : null;
            if (owner != null) owner.Branches.Insert(owner.Branches.IndexOf(parent) + 1, new SeriesNode { Items = { node } });
            else parent.Items[parent.Items.IndexOf(around)] = new ParallelNode
                { Branches = { new SeriesNode { Items = { around } }, new SeriesNode { Items = { node } } } };
        }

        /// <summary>Remove a contact, block or coil and tidy up emptied branches.</summary>
        public static void Remove(Rung rung, Node node)
        {
            if (node is CoilNode coil) { rung.Coils.Remove(coil); return; }
            ParentOf(rung.Logic, node)?.Items.Remove(node);
            Normalize(rung.Logic);
        }

        static void Normalize(SeriesNode s)
        {
            for (int i = s.Items.Count - 1; i >= 0; i--)
            {
                if (s.Items[i] is SeriesNode inner) { Normalize(inner); s.Items.RemoveAt(i); s.Items.InsertRange(i, inner.Items); }
                else if (s.Items[i] is ParallelNode p)
                {
                    p.Branches.ForEach(Normalize);
                    p.Branches.RemoveAll(b => b.Items.Count == 0);
                    if (p.Branches.Count == 0) s.Items.RemoveAt(i);
                    else if (p.Branches.Count == 1) { s.Items.RemoveAt(i); s.Items.InsertRange(i, p.Branches[0].Items); }
                }
            }
        }

        // ------------------------------------------------------------------ graph -> tree

        /// <summary>Split program.Elements into networks (connected groups, top to bottom) and rebuild the rung trees.</summary>
        public static List<Rung> Decompose(LdProgram p)
        {
            var byId = p.Elements.ToDictionary(e => e.Id);
            // Union-find over connections.
            var parent = p.Elements.ToDictionary(e => e.Id, e => e.Id);
            int Find(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }
            foreach (var e in p.Elements)
                foreach (var c in e.Inputs.SelectMany(i => i.Connections))
                    if (byId.ContainsKey(c.RefId)) parent[Find(e.Id)] = Find(c.RefId);
            var groups = p.Elements.Where(e => e.Kind != ElementKind.Comment).GroupBy(e => Find(e.Id))
                .Select(g => g.ToList()).OrderBy(g => g.Min(e => e.Y)).ThenBy(g => g.Min(e => e.X)).ToList();
            var rungs = groups.Select(g => ToRung(g, byId)).ToList();
            // A comment belongs to the first network that starts at or below it.
            foreach (var c in p.Elements.Where(e => e.Kind == ElementKind.Comment).OrderBy(e => e.Y))
            {
                int i = groups.FindIndex(g => g.Min(e => e.Y) >= c.Y);
                if (i < 0) i = groups.Count - 1;
                if (i >= 0) rungs[i].Comment = string.IsNullOrEmpty(rungs[i].Comment) ? c.Variable : rungs[i].Comment + "\n" + c.Variable;
            }
            return rungs;
        }

        sealed class NotSeriesParallel : Exception { public NotSeriesParallel(string why) : base(why) { } }

        static Rung ToRung(List<Element> group, Dictionary<int, Element> byId)
        {
            try
            {
                var used = new HashSet<int>();                  // elements covered by the tree
                void Use(Element e) => used.Add(e.Id);
                // consumers of each (element, pin)
                var consumers = group.SelectMany(e => e.Inputs.SelectMany(i => i.Connections.Select(c => (Src: c.RefId, Param: c.FormalParameter, Dst: e))))
                    .ToLookup(t => t.Src);

                List<Node> FromPin(Pin pin)
                {
                    if (pin.Connections.Count == 0) throw new NotSeriesParallel("unconnected input");
                    return Merge(pin.Connections.Select(FromConn).ToList());
                }
                List<Node> FromConn(Connection c)
                {
                    var src = byId[c.RefId];
                    switch (src.Kind)
                    {
                        case ElementKind.LeftRail: Use(src); return new List<Node>();
                        case ElementKind.Contact:
                            var list = FromPin(src.In);
                            Use(src);
                            list.Add(new ContactNode { ElementId = src.Id, Variable = src.Variable, Modifier = src.Modifier });
                            return list;
                        case ElementKind.Block:
                            return FromBlock(src, c.FormalParameter);
                        default: throw new NotSeriesParallel(src.Kind + " in the power path");
                    }
                }
                List<Node> FromBlock(Element b, string param)
                {
                    if (!FbLibrary.Types.TryGetValue(b.TypeName ?? "", out var ft)) throw new NotSeriesParallel("unknown block type");
                    if (param != null && !string.Equals(param, ft.Outputs[0].Name, StringComparison.OrdinalIgnoreCase))
                        throw new NotSeriesParallel("power taken from block output " + param);
                    var first = b.Inputs.FirstOrDefault(i => string.Equals(i.Name, ft.Inputs[0].Name, StringComparison.OrdinalIgnoreCase));
                    if (first == null) throw new NotSeriesParallel("block input " + ft.Inputs[0].Name + " missing");
                    var list = FromPin(first);
                    Use(b);
                    var node = new BlockNode { ElementId = b.Id, TypeName = ft.Name, InstanceName = b.InstanceName };
                    foreach (var pin in b.Inputs.Where(i => i != first && i.Connections.Count > 0))
                    {
                        var src = pin.Connections.Count == 1 ? byId[pin.Connections[0].RefId] : null;
                        if (src == null || src.Kind != ElementKind.InVariable) throw new NotSeriesParallel("block input " + pin.Name + " is wired to logic");
                        Use(src);
                        node.Inputs[pin.Name] = src.Variable;
                    }
                    foreach (var t in consumers[b.Id].Where(t => t.Param != null && !string.Equals(t.Param, ft.Outputs[0].Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (t.Dst.Kind != ElementKind.OutVariable || node.Outputs.ContainsKey(t.Param)) throw new NotSeriesParallel("block output " + t.Param + " wiring");
                        Use(t.Dst);
                        node.Outputs[t.Param] = t.Dst.Variable;
                    }
                    list.Add(node);
                    return list;
                }

                var rung = new Rung();
                var coils = group.Where(e => e.Kind == ElementKind.Coil).OrderBy(e => e.Y).ThenBy(e => e.X).ToList();
                if (group.Count(e => e.Kind == ElementKind.LeftRail) != 1) throw new NotSeriesParallel("needs exactly one left power rail");
                string key = null;
                foreach (var coil in coils)
                {
                    var logic = new SeriesNode { Items = FromPin(coil.In) };
                    if (key == null) { key = Key(logic); rung.Logic = logic; }
                    else if (Key(logic) != key) throw new NotSeriesParallel("coils with different logic in one network");
                    Use(coil);
                    rung.Coils.Add(new CoilNode { ElementId = coil.Id, Variable = coil.Variable, Modifier = coil.Modifier });
                    foreach (var t in consumers[coil.Id])
                    {
                        if (t.Dst.Kind != ElementKind.RightRail) throw new NotSeriesParallel("coil feeding other elements");
                        Use(t.Dst);
                    }
                }
                if (coils.Count == 0)
                {
                    // Rung ending in a block whose first output is unused.
                    var last = group.Where(e => e.Kind == ElementKind.Block && FbLibrary.Types.TryGetValue(e.TypeName ?? "", out var ft)
                        && !consumers[e.Id].Any(t => t.Param == null || string.Equals(t.Param, ft.Outputs[0].Name, StringComparison.OrdinalIgnoreCase))).ToList();
                    if (last.Count != 1) throw new NotSeriesParallel("no coil");
                    rung.Logic = new SeriesNode { Items = FromBlock(last[0], null) };
                }
                if (Leaves(rung.Logic).GroupBy(n => n.ElementId).Any(g => g.Count() > 1)) throw new NotSeriesParallel("not a series/parallel structure");
                if (group.Any(e => !used.Contains(e.Id))) throw new NotSeriesParallel("elements outside the rung structure");
                return rung;
            }
            catch (NotSeriesParallel e)
            {
                return new Rung { Raw = group, RawReason = e.Message };
            }
        }

        // Parallel join of series lists, factoring a common (identical element) prefix.
        static List<Node> Merge(List<List<Node>> lists)
        {
            if (lists.Count == 1) return lists[0];
            if (lists.Any(l => l.Count == 0))
            {
                if (lists.All(l => l.Count == 0)) return lists[0];
                throw new NotSeriesParallel("bypass wire around elements");
            }
            var groups = lists.GroupBy(l => Key(l[0])).ToList();
            if (groups.Count == 1)
            {
                var rest = Merge(lists.Select(l => l.Skip(1).ToList()).ToList());
                rest.Insert(0, lists[0][0]);
                return rest;
            }
            var par = new ParallelNode();
            foreach (var g in groups)
                par.Branches.Add(new SeriesNode { Items = Merge(g.ToList()) });
            return new List<Node> { par };
        }

        public static IEnumerable<Node> Leaves(Node n)
        {
            switch (n)
            {
                case SeriesNode s: return s.Items.SelectMany(Leaves);
                case ParallelNode p: return p.Branches.SelectMany(Leaves);
                default: return new[] { n };
            }
        }

        static string Key(Node n)
        {
            switch (n)
            {
                case SeriesNode s: return "S(" + string.Join(",", s.Items.Select(Key)) + ")";
                case ParallelNode p: return "P(" + string.Join(",", p.Branches.Select(Key)) + ")";
                default: return n.ElementId.ToString();
            }
        }
    }
}
