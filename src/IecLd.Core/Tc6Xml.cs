// PLCopen TC6 XML v2.01 reader / writer / XSD validator. This is the only native file format.
// Element and attribute names follow tc6_xml_v201.xsd; layout conventions follow Beremiz. See SOURCES.md X-1..X-6.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace IecLd.Core
{
    public static class Tc6Xml
    {
        public static readonly XNamespace Ns = "http://www.plcopen.org/xml/tc6_0201";
        static readonly XNamespace Xhtml = "http://www.w3.org/1999/xhtml";
        const string DateFmt = "yyyy-MM-ddTHH:mm:ss";
        static readonly Lazy<XmlSchemaSet> Schemas = new Lazy<XmlSchemaSet>(() =>
        {
            var set = new XmlSchemaSet();
            using (var s = typeof(Tc6Xml).Assembly.GetManifestResourceStream("tc6_xml_v201.xsd"))
                set.Add(XmlSchema.Read(s, (o, e) => throw new LdException("[X] TC6 XSD is broken: " + e.Message)));
            set.Compile();
            return set;
        });

        /// <summary>XSD validation errors of a TC6 document (empty = valid).</summary>
        public static List<string> ValidateXsd(string xml)
        {
            var errors = new List<string>();
            XDocument doc;
            try { doc = XDocument.Parse(xml, LoadOptions.SetLineInfo); }
            catch (XmlException e) { errors.Add("[X] Not well-formed XML: " + e.Message); return errors; }
            if (doc.Root.Name != Ns + "project") errors.Add("[X] Root element is not {" + Ns + "}project");
            doc.Validate(Schemas.Value, (o, e) => errors.Add("[X] XSD line " + e.Exception.LineNumber + ": " + e.Message));
            return errors;
        }

        public static void Save(LdProgram p, string path) => File.WriteAllText(path, Write(p), new UTF8Encoding(false));

        public static LdProgram Load(string path) => Read(File.ReadAllText(path, Encoding.UTF8));

        // ------------------------------------------------------------------ write

        /// <summary>Serialize and validate against the TC6 XSD. Throws LdException on any XSD error.</summary>
        public static string Write(LdProgram p)
        {
            var body = new XElement(Ns + "LD", p.Elements.Select(WriteElement));
            var iface = new XElement(Ns + "interface");
            XElement group = null; VarClass? cls = null;
            foreach (var v in p.Variables)
            {
                if (cls != v.Class)
                {
                    cls = v.Class;
                    iface.Add(group = new XElement(Ns + (v.Class == VarClass.Input ? "inputVars" : v.Class == VarClass.Output ? "outputVars" : "localVars")));
                }
                var x = new XElement(Ns + "variable", new XAttribute("name", v.Name ?? ""),
                    new XElement(Ns + "type", v.IsFb ? new XElement(Ns + "derived", new XAttribute("name", v.TypeName)) : new XElement(Ns + (v.TypeName ?? "").ToUpperInvariant())));
                if (v.Initial != null) x.Add(new XElement(Ns + "initialValue", new XElement(Ns + "simpleValue", new XAttribute("value", v.Initial))));
                group.Add(x);
            }
            XElement Scaling(string n) => new XElement(Ns + n, new XElement(Ns + "scaling", new XAttribute("x", 0), new XAttribute("y", 0)));
            var root = new XElement(Ns + "project",
                new XElement(Ns + "fileHeader", new XAttribute("companyName", "IecLd"), new XAttribute("productName", "IecLd"),
                    new XAttribute("productVersion", "1"), new XAttribute("creationDateTime", p.Created.ToString(DateFmt))),
                new XElement(Ns + "contentHeader", new XAttribute("name", p.Name), new XAttribute("modificationDateTime", p.Modified.ToString(DateFmt)),
                    new XElement(Ns + "coordinateInfo", Scaling("fbd"), Scaling("ld"), Scaling("sfc"))),
                new XElement(Ns + "types", new XElement(Ns + "dataTypes"),
                    new XElement(Ns + "pous", new XElement(Ns + "pou", new XAttribute("name", p.Name), new XAttribute("pouType", "program"),
                        iface, new XElement(Ns + "body", body)))),
                new XElement(Ns + "instances", new XElement(Ns + "configurations",
                    new XElement(Ns + "configuration", new XAttribute("name", "config"),
                        new XElement(Ns + "resource", new XAttribute("name", "resource1"),
                            new XElement(Ns + "task", new XAttribute("name", "task0"), new XAttribute("priority", 0),
                                new XAttribute("interval", Literal.Format(p.ScanInterval)),
                                new XElement(Ns + "pouInstance", new XAttribute("name", "instance0"), new XAttribute("typeName", p.Name))))))));
            var sb = new StringBuilder("<?xml version='1.0' encoding='utf-8'?>\n");
            Serialize(root, sb, 0, true);
            string xml = sb.ToString();
            var errors = ValidateXsd(xml);
            if (errors.Count > 0) throw new LdException(new[] { "[X] Refusing to write: output violates the TC6 XSD" }.Concat(errors));
            return xml;
        }

        static string B(bool b) => b ? "true" : "false";
        static XElement Pos(string name, int x, int y) => new XElement(Ns + name, new XAttribute("x", x), new XAttribute("y", y));

        static XElement PointIn(Pin pin) => new XElement(Ns + "connectionPointIn", Pos("relPosition", pin.RelX, pin.RelY),
            pin.Connections.Select(c => new XElement(Ns + "connection", new XAttribute("refLocalId", c.RefId),
                c.FormalParameter != null ? new XAttribute("formalParameter", c.FormalParameter) : null,
                c.Points.Select(pt => Pos("position", pt.X, pt.Y)))));

        static XElement PointOut(Pin pin, bool named) => new XElement(Ns + "connectionPointOut",
            named ? new XAttribute("formalParameter", pin.Name ?? "") : null, Pos("relPosition", pin.RelX, pin.RelY));

        static XElement WriteElement(Element e)
        {
            var size = new object[] { new XAttribute("localId", e.Id), new XAttribute("height", e.Height), new XAttribute("width", e.Width) };
            var pos = Pos("position", e.X, e.Y);
            switch (e.Kind)
            {
                case ElementKind.LeftRail:
                    return new XElement(Ns + "leftPowerRail", size, pos, e.Outputs.Select(o => PointOut(o, true)));
                case ElementKind.RightRail:
                    return new XElement(Ns + "rightPowerRail", size, pos, e.Inputs.Select(PointIn));
                case ElementKind.Contact:
                case ElementKind.Coil:
                    bool contact = e.Kind == ElementKind.Contact;
                    return new XElement(Ns + (contact ? "contact" : "coil"), size,
                        new XAttribute("negated", B(e.Modifier == Modifier.Negated)),
                        e.Modifier == Modifier.Rising ? new XAttribute("edge", "rising") : null,
                        e.Modifier == Modifier.Falling ? new XAttribute("edge", "falling") : null,
                        e.Modifier == Modifier.Set ? new XAttribute("storage", "set") : null,
                        e.Modifier == Modifier.Reset ? new XAttribute("storage", "reset") : null,
                        pos, PointIn(e.In), PointOut(e.Outputs[0], false), new XElement(Ns + "variable", e.Variable));
                case ElementKind.Block:
                    return new XElement(Ns + "block", size, new XAttribute("typeName", e.TypeName), new XAttribute("instanceName", e.InstanceName), pos,
                        new XElement(Ns + "inputVariables", e.Inputs.Select(i => new XElement(Ns + "variable", new XAttribute("formalParameter", i.Name), PointIn(i)))),
                        new XElement(Ns + "inOutVariables"),
                        new XElement(Ns + "outputVariables", e.Outputs.Select(o => new XElement(Ns + "variable", new XAttribute("formalParameter", o.Name), PointOut(o, false)))));
                case ElementKind.InVariable:
                    return new XElement(Ns + "inVariable", size, new XAttribute("negated", "false"), pos, PointOut(e.Outputs[0], false), new XElement(Ns + "expression", e.Variable));
                case ElementKind.OutVariable:
                    return new XElement(Ns + "outVariable", size, new XAttribute("negated", "false"), pos, PointIn(e.In), new XElement(Ns + "expression", e.Variable));
                default:
                    return new XElement(Ns + "comment", size, pos, new XElement(Ns + "content", new XElement(Xhtml + "p", new XCData(e.Variable ?? ""))));
            }
        }

        // Deterministic serializer in the same text form lxml (Beremiz) produces: 2-space indent, <a/>.
        static void Serialize(XElement e, StringBuilder sb, int depth, bool isRoot = false)
        {
            string name = e.Name.Namespace == Xhtml ? "xhtml:" + e.Name.LocalName : e.Name.LocalName;
            sb.Append(' ', depth * 2).Append('<').Append(name);
            if (isRoot)
                sb.Append(" xmlns:ns1=\"").Append(Ns).Append("\" xmlns:xhtml=\"").Append(Xhtml)
                  .Append("\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns=\"").Append(Ns).Append('"');
            foreach (var a in e.Attributes())
                sb.Append(' ').Append(a.Name.LocalName).Append("=\"").Append(Escape(a.Value, true)).Append('"');
            if (e.FirstNode is XCData cd) sb.Append("><![CDATA[").Append(cd.Value).Append("]]></").Append(name).Append(">\n");
            else if (e.HasElements)
            {
                sb.Append(">\n");
                foreach (var c in e.Elements()) Serialize(c, sb, depth + 1);
                sb.Append(' ', depth * 2).Append("</").Append(name).Append(">\n");
            }
            else if (e.Value.Length > 0) sb.Append('>').Append(Escape(e.Value, false)).Append("</").Append(name).Append(">\n");
            else sb.Append("/>\n");
        }

        static string Escape(string s, bool attr)
        {
            s = s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            return attr ? s.Replace("\"", "&quot;") : s;
        }

        // ------------------------------------------------------------------ read

        /// <summary>Parse a TC6 document. Fails loudly (LdException) on XSD errors and on anything outside the v1 feature set.</summary>
        public static LdProgram Read(string xml)
        {
            var errors = ValidateXsd(xml);
            if (errors.Count > 0) throw new LdException(new[] { "[X] File violates the TC6 XSD" }.Concat(errors));
            var root = XDocument.Parse(xml).Root;
            var p = new LdProgram();
            p.Created = Date(root.Element(Ns + "fileHeader").Attribute("creationDateTime"));
            p.Modified = Date(root.Element(Ns + "contentHeader").Attribute("modificationDateTime"));
            var types = root.Element(Ns + "types");
            if (types.Element(Ns + "dataTypes").HasElements) errors.Add("[X] User data types are not supported");
            var pous = types.Element(Ns + "pous").Elements(Ns + "pou").ToList();
            if (pous.Count != 1 || (string)pous[0].Attribute("pouType") != "program")
                throw new LdException("[X] v1 supports exactly one POU of type PROGRAM (found " + pous.Count + " POU)");
            var pou = pous[0];
            p.Name = (string)pou.Attribute("name");
            foreach (var group in pou.Element(Ns + "interface")?.Elements() ?? Enumerable.Empty<XElement>())
            {
                VarClass cls;
                switch (group.Name.LocalName)
                {
                    case "inputVars": cls = VarClass.Input; break;
                    case "outputVars": cls = VarClass.Output; break;
                    case "localVars": cls = VarClass.Local; break;
                    default: errors.Add("[X] Interface section <" + group.Name.LocalName + "> is not supported"); continue;
                }
                foreach (var a in group.Attributes().Where(a => a.Name.LocalName != "name" && a.Value == "true"))
                    errors.Add("[X] Variable qualifier '" + a.Name.LocalName + "' is not supported");
                foreach (var v in group.Elements(Ns + "variable"))
                {
                    var t = v.Element(Ns + "type").Elements().First();
                    var init = v.Element(Ns + "initialValue");
                    if (v.Attribute("address") != null) errors.Add("[X] Located variable '" + (string)v.Attribute("name") + "' (AT) is not supported");
                    if (init != null && init.Element(Ns + "simpleValue") == null) errors.Add("[X] Variable '" + (string)v.Attribute("name") + "': only simple initial values are supported");
                    p.Variables.Add(new Variable
                    {
                        Name = (string)v.Attribute("name"), Class = cls,
                        TypeName = t.Name.LocalName == "derived" ? (string)t.Attribute("name") : t.Name.LocalName,
                        Initial = (string)init?.Element(Ns + "simpleValue")?.Attribute("value"),
                    });
                }
            }
            var bodies = pou.Elements(Ns + "body").ToList();
            var ld = bodies.Count == 1 ? bodies[0].Element(Ns + "LD") : null;
            if (ld == null) throw new LdException("[X] The PROGRAM body must be a single LD body");
            foreach (var x in ld.Elements())
            {
                var e = ReadElement(x, errors);
                if (e != null) p.Elements.Add(e);
            }
            string interval = (string)root.Element(Ns + "instances")?.Descendants(Ns + "task").FirstOrDefault()?.Attribute("interval");
            if (interval != null && Literal.TryParse(interval, IecType.TIME, out var ts) && (TimeSpan)ts > TimeSpan.Zero) p.ScanInterval = (TimeSpan)ts;
            if (errors.Count > 0) throw new LdException(errors);
            return p;
        }

        static DateTime Date(XAttribute a) => DateTime.Parse(a.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        static int Int(XAttribute a) => a == null ? 0 : (int)decimal.Parse(a.Value, CultureInfo.InvariantCulture);

        static Pin ReadPin(XElement point, string name)
        {
            var pin = new Pin { Name = name };
            if (point == null) return pin;
            var rel = point.Element(Ns + "relPosition");
            pin.RelX = Int(rel?.Attribute("x")); pin.RelY = Int(rel?.Attribute("y"));
            foreach (var c in point.Elements(Ns + "connection"))
                pin.Connections.Add(new Connection
                {
                    RefId = Int(c.Attribute("refLocalId")), FormalParameter = (string)c.Attribute("formalParameter"),
                    Points = c.Elements(Ns + "position").Select(q => (Int(q.Attribute("x")), Int(q.Attribute("y")))).ToList(),
                });
            return pin;
        }

        static Element ReadElement(XElement x, List<string> errors)
        {
            var pos = x.Element(Ns + "position");
            var e = new Element
            {
                Id = Int(x.Attribute("localId")), Width = Int(x.Attribute("width")), Height = Int(x.Attribute("height")),
                X = Int(pos?.Attribute("x")), Y = Int(pos?.Attribute("y")),
            };
            string at = x.Name.LocalName + " #" + e.Id;
            // Beremiz treats "all executionOrderId = 0" as unset; any other explicit order is outside v1.
            if (Int(x.Attribute("executionOrderId")) != 0) errors.Add("[X] " + at + ": explicit executionOrderId is not supported");
            bool negated = (string)x.Attribute("negated") == "true";
            string edge = (string)x.Attribute("edge") ?? "none", storage = (string)x.Attribute("storage") ?? "none";
            switch (x.Name.LocalName)
            {
                case "leftPowerRail":
                    e.Kind = ElementKind.LeftRail;
                    e.Outputs = x.Elements(Ns + "connectionPointOut").Select(o => ReadPin(o, (string)o.Attribute("formalParameter"))).ToList();
                    break;
                case "rightPowerRail":
                    e.Kind = ElementKind.RightRail;
                    e.Inputs = x.Elements(Ns + "connectionPointIn").Select(i => ReadPin(i, null)).ToList();
                    break;
                case "contact":
                case "coil":
                    e.Kind = x.Name.LocalName == "contact" ? ElementKind.Contact : ElementKind.Coil;
                    e.Variable = ((string)x.Element(Ns + "variable") ?? "").Trim();
                    int mods = (negated ? 1 : 0) + (edge != "none" ? 1 : 0) + (storage != "none" ? 1 : 0);
                    if (mods > 1) errors.Add("[X] " + at + ": combined negated/edge/storage modifiers are not supported");
                    e.Modifier = negated ? Modifier.Negated : edge == "rising" ? Modifier.Rising : edge == "falling" ? Modifier.Falling
                        : storage == "set" ? Modifier.Set : storage == "reset" ? Modifier.Reset : Modifier.None;
                    e.Inputs.Add(ReadPin(x.Element(Ns + "connectionPointIn"), null));
                    e.Outputs.Add(ReadPin(x.Element(Ns + "connectionPointOut"), null));
                    break;
                case "block":
                    e.Kind = ElementKind.Block;
                    e.TypeName = (string)x.Attribute("typeName"); e.InstanceName = (string)x.Attribute("instanceName");
                    if (x.Element(Ns + "inOutVariables").HasElements) errors.Add("[X] " + at + ": in-out pins are not supported");
                    foreach (var v in x.Element(Ns + "inputVariables").Elements(Ns + "variable").Concat(x.Element(Ns + "outputVariables").Elements(Ns + "variable")))
                    {
                        if (v.Attributes().Any(a => (a.Name.LocalName == "negated" && a.Value == "true") || ((a.Name.LocalName == "edge" || a.Name.LocalName == "storage") && a.Value != "none")))
                            errors.Add("[X] " + at + ": pin modifiers (negated/edge/storage) are not supported");
                        if (v.Parent.Name.LocalName == "inputVariables") e.Inputs.Add(ReadPin(v.Element(Ns + "connectionPointIn"), (string)v.Attribute("formalParameter")));
                        else e.Outputs.Add(ReadPin(v.Element(Ns + "connectionPointOut"), (string)v.Attribute("formalParameter")));
                    }
                    break;
                case "inVariable":
                case "outVariable":
                    e.Kind = x.Name.LocalName == "inVariable" ? ElementKind.InVariable : ElementKind.OutVariable;
                    e.Variable = ((string)x.Element(Ns + "expression") ?? "").Trim();
                    if (negated || edge != "none" || storage != "none") errors.Add("[X] " + at + ": modifiers are not supported");
                    if (e.Kind == ElementKind.OutVariable) e.Inputs.Add(ReadPin(x.Element(Ns + "connectionPointIn"), null));
                    else e.Outputs.Add(ReadPin(x.Element(Ns + "connectionPointOut"), null));
                    break;
                case "comment":
                    e.Kind = ElementKind.Comment;
                    e.Variable = x.Element(Ns + "content")?.Value ?? "";
                    break;
                default:
                    errors.Add("[X] LD element <" + x.Name.LocalName + "> is not supported in v1");
                    return null;
            }
            return e;
        }
    }
}
