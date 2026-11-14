// IecLd.Core - LD program model. Mirrors the PLCopen TC6 v2.01 graph (elements + connections).
// Sources for every semantic rule: see SOURCES.md.
using System;
using System.Collections.Generic;
using System.Linq;

namespace IecLd.Core
{
    public enum IecType { BOOL, INT, DINT, REAL, TIME }
    public enum VarClass { Local, Input, Output }           // VAR, VAR_INPUT, VAR_OUTPUT
    public enum ElementKind { LeftRail, RightRail, Contact, Coil, Block, InVariable, OutVariable, Comment }
    // Contact: None (normally open), Negated (normally closed), Rising (P), Falling (N).
    // Coil: None, Negated, Set (S), Reset (R).
    public enum Modifier { None, Negated, Rising, Falling, Set, Reset }

    public sealed class LdException : Exception
    {
        public IReadOnlyList<string> Errors { get; }
        public LdException(IEnumerable<string> errors) : base(string.Join(Environment.NewLine, errors)) { Errors = errors.ToList(); }
        public LdException(string error) : this(new[] { error }) { }
    }

    public sealed class Variable
    {
        public string Name;
        public VarClass Class;
        public string TypeName;     // elementary type name or standard FB type name
        public string Initial;      // IEC literal text, or null
        public bool IsFb => TypeName != null && FbLibrary.Types.ContainsKey(TypeName);
        public IecType Type => (IecType)Enum.Parse(typeof(IecType), TypeName, true);
    }

    public sealed class Connection
    {
        public int RefId;                 // source element localId
        public string FormalParameter;    // source block output pin, or null
        public List<(int X, int Y)> Points = new List<(int, int)>();   // wire, consumer pin -> source pin
    }

    public sealed class Pin
    {
        public string Name;               // block formal parameter, or null for single-pin elements
        public int RelX, RelY;            // connection point relative to element position
        public List<Connection> Connections = new List<Connection>();
    }

    public sealed class Element
    {
        public int Id;
        public ElementKind Kind;
        public int X, Y, Width, Height;
        public string Variable;           // contact/coil variable; in/outVariable expression; comment text
        public Modifier Modifier;
        public string TypeName, InstanceName;                 // Block only
        public List<Pin> Inputs = new List<Pin>();
        public List<Pin> Outputs = new List<Pin>();           // Connections unused on outputs
        public Pin In => Inputs.Count > 0 ? Inputs[0] : null;
    }

    public sealed class LdProgram
    {
        public string Name = "main";
        public TimeSpan ScanInterval = TimeSpan.FromMilliseconds(50);
        public DateTime Created = new DateTime(2026, 1, 1), Modified = new DateTime(2026, 1, 1);
        public List<Variable> Variables = new List<Variable>();
        public List<Element> Elements = new List<Element>();

        public Variable FindVariable(string name) =>
            Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
        public Element FindElement(int id) => Elements.FirstOrDefault(e => e.Id == id);
    }
}
