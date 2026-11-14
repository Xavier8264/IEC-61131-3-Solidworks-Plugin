// Draws the LD program from the element graph (IEC graphic symbols) with live power-flow
// highlighting, and handles selection. Editing itself is done by MainPanel on the rung trees.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using IecLd.Core;

namespace IecLd.AddIn
{
    public sealed class LadderView : ScrollableControl
    {
        public LdProgram Program;
        public List<Rung> Rungs = new List<Rung>();
        public Engine Engine;                   // null = not running, no highlighting
        public Rung SelectedRung { get; private set; }
        public Node SelectedNode { get; private set; }
        public event EventHandler SelectionChanged;
        public event EventHandler NodeActivated;            // double click

        static readonly Color Live = Color.FromArgb(0, 150, 0);
        readonly Dictionary<int, (Rung Rung, Node Node)> owner = new Dictionary<int, (Rung, Node)>();
        Dictionary<int, Element> byId = new Dictionary<int, Element>();
        readonly HashSet<(int, string)> consumed = new HashSet<(int, string)>();

        public LadderView()
        {
            DoubleBuffered = true; AutoScroll = true; BackColor = Color.White;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        /// <summary>Call after Program / Rungs changed (RungLayout.Build was run).</summary>
        public void Reload()
        {
            owner.Clear();
            byId = Program?.Elements.ToDictionary(e => e.Id) ?? new Dictionary<int, Element>();
            foreach (var r in Rungs)
                foreach (var n in RungLayout.Leaves(r.Logic).Concat(r.Coils))
                    if (n.ElementId != 0) owner[n.ElementId] = (r, n);
            // Operand / target variables belong to their block.
            foreach (var e in byId.Values)
            {
                if (e.Kind == ElementKind.OutVariable && e.In.Connections.Count == 1 && owner.TryGetValue(e.In.Connections[0].RefId, out var o)) owner[e.Id] = o;
                if (e.Kind == ElementKind.Block && owner.TryGetValue(e.Id, out var b))
                    foreach (var c in e.Inputs.SelectMany(p => p.Connections))
                        if (byId.TryGetValue(c.RefId, out var src) && src.Kind == ElementKind.InVariable) owner[src.Id] = b;
            }
            consumed.Clear();
            foreach (var c in byId.Values.SelectMany(e => e.Inputs).SelectMany(p => p.Connections)) consumed.Add((c.RefId, c.FormalParameter));
            if (SelectedRung != null && !Rungs.Contains(SelectedRung)) { SelectedRung = null; SelectedNode = null; }
            int w = byId.Values.Select(e => e.X + e.Width).DefaultIfEmpty(0).Max() + 40;
            int h = Rungs.Select(r => r.Bottom).DefaultIfEmpty(0).Max() + 40;
            AutoScrollMinSize = new Size(w, h);
            Invalidate();
        }

        public void Select(Rung rung, Node node)
        {
            SelectedRung = rung; SelectedNode = node;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            var pt = new Point(e.X - AutoScrollPosition.X, e.Y - AutoScrollPosition.Y);
            var hit = byId.Values.Where(x => x.Kind != ElementKind.LeftRail && x.Kind != ElementKind.RightRail && x.Kind != ElementKind.Comment)
                .FirstOrDefault(x => Rectangle.Inflate(new Rectangle(x.X, x.Y, x.Width, x.Height), 6, 10).Contains(pt));
            if (hit != null && owner.TryGetValue(hit.Id, out var o)) Select(o.Rung, o.Node);
            else Select(Rungs.FirstOrDefault(r => pt.Y >= r.Top && pt.Y < r.Bottom), null);
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (SelectedNode != null) NodeActivated?.Invoke(this, EventArgs.Empty);
            base.OnMouseDoubleClick(e);
        }

        // ------------------------------------------------------------------ live state

        bool? VarBool(string name)
        {
            if (Engine == null || name == null) return null;
            var v = Engine.Program.FindVariable(name);
            return v != null && !v.IsFb && v.Type == IecType.BOOL ? (bool?)Engine.GetBool(name) : null;
        }

        string VarText(string name)
        {
            if (Engine == null || name == null) return null;
            var v = Engine.Program.FindVariable(name);
            return v == null || v.IsFb ? null : Literal.Format(Engine.Get(name));
        }

        object PinValue(Element block, string pin)
        {
            if (Engine == null || block.InstanceName == null || Engine.Program.FindVariable(block.InstanceName) == null) return null;
            return Engine.GetFb(block.InstanceName).V.TryGetValue(pin ?? "", out var v) ? v : null;
        }

        // Is the wire leaving this source energised?
        bool Powered(Connection c)
        {
            if (Engine == null || !byId.TryGetValue(c.RefId, out var src)) return false;
            switch (src.Kind)
            {
                case ElementKind.LeftRail: return true;
                case ElementKind.Contact:
                case ElementKind.Coil: return Engine.Power.TryGetValue(src.Id, out bool p) && p;
                case ElementKind.Block: return PinValue(src, c.FormalParameter ?? src.Outputs.FirstOrDefault()?.Name) is bool b && b;
                case ElementKind.InVariable: return VarBool(src.Variable) == true;
                default: return false;
            }
        }

        // ------------------------------------------------------------------ painting

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Program == null) return;
            using (var live = new Pen(Live, 3))
            using (var idle = new Pen(Color.Black, 1))
            using (var sel = new Pen(Color.RoyalBlue, 1) { DashStyle = DashStyle.Dash })
            using (var selFill = new SolidBrush(Color.FromArgb(40, Color.RoyalBlue)))
            using (var center = new StringFormat { Alignment = StringAlignment.Center })
            using (var right = new StringFormat { Alignment = StringAlignment.Far })
            {
                // selection background
                if (SelectedRung != null)
                {
                    if (SelectedNode == null) g.FillRectangle(selFill, 0, SelectedRung.Top, 14, SelectedRung.Bottom - SelectedRung.Top);
                    else foreach (var el in byId.Values.Where(x => owner.TryGetValue(x.Id, out var o) && o.Node == SelectedNode))
                        {
                            var r = Rectangle.Inflate(new Rectangle(el.X, el.Y, el.Width, el.Height), 5, el.Kind == ElementKind.Block ? 5 : 12);
                            g.FillRectangle(selFill, r); g.DrawRectangle(sel, r);
                        }
                }
                for (int i = 0; i < Rungs.Count; i++)
                    g.DrawString((i + 1).ToString(), Font, Brushes.Gray, 1, Rungs[i].Top + 22);

                // wires: idle ones first, so a segment shared with a live wire (an OR join) shows the power flow
                var wires = new List<(Point[] Pts, bool On)>();
                foreach (var el in byId.Values)
                    foreach (var pin in el.Inputs)
                        foreach (var c in pin.Connections)
                        {
                            var pts = c.Points.Count >= 2 ? c.Points.Select(p => new Point(p.X, p.Y)).ToArray() : FallbackWire(el, pin, c);
                            if (pts != null) wires.Add((pts, Powered(c)));
                        }
                foreach (var w in wires.OrderBy(w => w.On)) g.DrawLines(w.On ? live : idle, w.Pts);

                foreach (var el in byId.Values)
                {
                    int x = el.X, y = el.Y, w = el.Width, h = el.Height, cy = y + (el.Inputs.FirstOrDefault()?.RelY ?? el.Outputs.FirstOrDefault()?.RelY ?? h / 2);
                    switch (el.Kind)
                    {
                        case ElementKind.LeftRail:
                        case ElementKind.RightRail:
                            using (var rail = new Pen(Engine != null && el.Kind == ElementKind.LeftRail ? Live : Color.Black, 3))
                                g.DrawLine(rail, x + 1, y, x + 1, y + h);
                            break;
                        case ElementKind.Contact:
                        {
                            bool on = Engine != null && Engine.Power.TryGetValue(el.Id, out bool p) && p;
                            using (var pen = new Pen(on ? Live : Color.Black, 2))
                            {
                                g.DrawLine(pen, x, y, x, y + h); g.DrawLine(pen, x + w, y, x + w, y + h);
                                if (el.Modifier == Modifier.Negated) g.DrawLine(pen, x + 4, y + h - 1, x + w - 4, y + 1);
                            }
                            string m = el.Modifier == Modifier.Rising ? "P" : el.Modifier == Modifier.Falling ? "N" : null;
                            if (m != null) g.DrawString(m, Font, Brushes.Black, new RectangleF(x, y + 1, w, h), center);
                            Label(g, el.Variable, x + w / 2, y - 15, VarBool(el.Variable), center);
                            break;
                        }
                        case ElementKind.Coil:
                        {
                            bool on = VarBool(el.Variable) == true;
                            using (var pen = new Pen(on ? Live : Color.Black, 2))
                            {
                                g.DrawArc(pen, x, y, 10, h, 90, 180); g.DrawArc(pen, x + w - 10, y, 10, h, 270, 180);
                                if (el.Modifier == Modifier.Negated) g.DrawLine(pen, x + 6, y + h - 1, x + w - 6, y + 1);
                            }
                            string m = el.Modifier == Modifier.Set ? "S" : el.Modifier == Modifier.Reset ? "R" : null;
                            if (m != null) g.DrawString(m, Font, Brushes.Black, new RectangleF(x, y + 1, w, h), center);
                            Label(g, el.Variable, x + w / 2, y - 15, VarBool(el.Variable), center);
                            break;
                        }
                        case ElementKind.Block:
                            g.FillRectangle(Brushes.WhiteSmoke, x, y, w, h);
                            g.DrawRectangle(Pens.Black, x, y, w, h);
                            g.DrawString(el.InstanceName, Font, Brushes.Black, new RectangleF(x - 20, y - 15, w + 40, 15), center);
                            using (var bold = new Font(Font, FontStyle.Bold))
                                g.DrawString(el.TypeName, bold, Brushes.Black, new RectangleF(x, y + 3, w, 15), center);
                            foreach (var pin in el.Inputs) g.DrawString(pin.Name, Font, Brushes.DimGray, x + 2, y + pin.RelY - 7);
                            foreach (var pin in el.Outputs)
                            {
                                g.DrawString(pin.Name, Font, Brushes.DimGray, new RectangleF(x, y + pin.RelY - 7, w - 2, 15), right);
                                var v = PinValue(el, pin.Name);     // live value of unwired non-BOOL outputs (wired ones show at the target)
                                if (v != null && !(v is bool) && !consumed.Contains((el.Id, pin.Name))) g.DrawString(Literal.Format(v), Font, Brushes.Green, x + w + 3, y + pin.RelY - 7);
                            }
                            break;
                        case ElementKind.InVariable:
                            g.DrawString(el.Variable, Font, Brushes.Black, new RectangleF(x, y, w, h), right);
                            break;
                        case ElementKind.OutVariable:
                            g.DrawString(el.Variable + (VarText(el.Variable) is string t ? " = " + t : ""), Font, Brushes.Black, x + 2, y);
                            break;
                        case ElementKind.Comment:
                            using (var italic = new Font(Font, FontStyle.Italic))
                                g.DrawString("(* " + el.Variable + " *)", italic, Brushes.Gray, x, y + 4);
                            break;
                    }
                }
                foreach (var r in Rungs.Where(r => r.Raw != null))
                    g.DrawString("[!] read-only network: " + r.RawReason, Font, Brushes.OrangeRed, 40, r.Top + 2);
            }
        }

        void Label(Graphics g, string text, int cx, int y, bool? state, StringFormat center)
        {
            using (var b = new SolidBrush(state == true ? Live : Color.Black))
                g.DrawString(text, Font, b, new RectangleF(cx - 45, y, 90, 15), center);
        }

        // Straight line for files that carry no wire points.
        Point[] FallbackWire(Element consumer, Pin pin, Connection c)
        {
            if (!byId.TryGetValue(c.RefId, out var src)) return null;
            var o = src.Outputs.FirstOrDefault(p => c.FormalParameter == null || string.Equals(p.Name, c.FormalParameter, StringComparison.OrdinalIgnoreCase));
            return new[] { new Point(consumer.X + pin.RelX, consumer.Y + pin.RelY), new Point(src.X + (o?.RelX ?? src.Width), src.Y + (o?.RelY ?? src.Height / 2)) };
        }
    }
}
