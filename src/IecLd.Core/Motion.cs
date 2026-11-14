// I/O mapping between PLC variables and assembly mates, and the scan cycle
// (read inputs -> solve -> write outputs -> rebuild). No SolidWorks dependency: mates are reached
// through IMateDriver. Units: degrees for angle mates, millimetres for distance mates.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace IecLd.Core
{
    public enum ActuatorKind { Servo, Cylinder }

    /// <summary>VAR_OUTPUT BOOL -> mate. Servo: angle mate, Rate = deg/s. Cylinder: distance mate, Rate = stroke time in s.</summary>
    public sealed class OutputMapping
    {
        [XmlAttribute] public string Variable;
        [XmlAttribute] public string Mate;
        [XmlAttribute] public ActuatorKind Kind;
        [XmlAttribute] public double Off;       // servo: home angle; cylinder: retracted distance
        [XmlAttribute] public double On;        // servo: target angle; cylinder: extended distance
        [XmlAttribute] public double Rate = 1;

        /// <summary>Speed in mate units per second.</summary>
        public double Speed => Kind == ActuatorKind.Servo ? Rate : Math.Abs(On - Off) / Rate;

        /// <summary>Next position after dt seconds: moves towards the commanded end at limited speed, never jumps.</summary>
        public double Step(double current, bool command, double dt)
        {
            double target = command ? On : Off, max = Speed * Math.Max(0, dt), d = target - current;
            return Math.Abs(d) <= max ? target : current + Math.Sign(d) * max;
        }
    }

    /// <summary>VAR_INPUT BOOL &lt;- mate: TRUE once the mate value has reached the threshold.</summary>
    public sealed class SensorMapping
    {
        [XmlAttribute] public string Variable;
        [XmlAttribute] public string Mate;
        [XmlAttribute] public double Threshold;
        [XmlAttribute] public bool Below;       // FALSE: TRUE when value >= threshold; TRUE: when value <= threshold
        public const double Tolerance = 1e-6;

        public bool Active(double value) => Below ? value <= Threshold + Tolerance : value >= Threshold - Tolerance;
    }

    [XmlRoot("iecLdIoMap")]
    public sealed class MotionConfig
    {
        [XmlElement("output")] public List<OutputMapping> Outputs = new List<OutputMapping>();
        [XmlElement("sensor")] public List<SensorMapping> Sensors = new List<SensorMapping>();

        /// <summary>Side-car file next to the TC6 program: program.xml -> program.iomap.xml.</summary>
        public static string PathFor(string programPath) => Path.ChangeExtension(programPath, ".iomap.xml");

        public void Save(string path)
        {
            using (var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(false)))
                new XmlSerializer(typeof(MotionConfig)).Serialize(w, this);
        }

        public static MotionConfig Load(string path)
        {
            using (var r = new StreamReader(path))
                return (MotionConfig)new XmlSerializer(typeof(MotionConfig)).Deserialize(r);
        }
    }

    public interface IMateDriver
    {
        /// <summary>Current value of a mate dimension (deg or mm). False when the mate does not exist.</summary>
        bool TryRead(string mate, out double value);
        bool TryWrite(string mate, double value);
        /// <summary>Apply pending writes to the model (rebuild).</summary>
        void Commit();
    }

    public sealed class ScanLoop
    {
        public readonly Engine Engine;
        public readonly MotionConfig Config;
        readonly IMateDriver driver;
        readonly List<OutputMapping> outputs = new List<OutputMapping>();
        readonly List<SensorMapping> sensors = new List<SensorMapping>();
        readonly Dictionary<OutputMapping, double> position = new Dictionary<OutputMapping, double>();
        TimeSpan last;
        bool first = true;

        public ScanLoop(Engine engine, MotionConfig config, IMateDriver driver)
        {
            Engine = engine; Config = config; this.driver = driver;
        }

        /// <summary>
        /// Check every mapping against the program and the model. Mappings with problems are left out
        /// of the loop (the PLC still runs); the returned messages say why.
        /// </summary>
        public List<string> Bind()
        {
            var problems = new List<string>();
            outputs.Clear(); sensors.Clear(); position.Clear(); first = true;
            var driven = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Config.Outputs)
            {
                var v = Engine.Program.FindVariable(o.Variable ?? "");
                if (v == null || v.IsFb || v.Type != IecType.BOOL || v.Class != VarClass.Output)
                    problems.Add("[X] Output map '" + o.Variable + "': not a VAR_OUTPUT BOOL");
                else if (string.IsNullOrWhiteSpace(o.Mate)) problems.Add("[!] Output '" + o.Variable + "': no mate selected");
                else if (o.Rate <= 0 || double.IsNaN(o.Rate) || double.IsInfinity(o.Rate))
                    problems.Add("[X] Output '" + o.Variable + "': " + (o.Kind == ActuatorKind.Servo ? "speed (deg/s)" : "stroke time (s)") + " must be > 0");
                else if (!driven.Add(o.Mate)) problems.Add("[X] Output '" + o.Variable + "': mate '" + o.Mate + "' is already driven by another output");
                else if (!driver.TryRead(o.Mate, out double now)) problems.Add("[X] Output '" + o.Variable + "': mate '" + o.Mate + "' not found in the active assembly");
                else { outputs.Add(o); position[o] = now; }
            }
            foreach (var s in Config.Sensors)
            {
                var v = Engine.Program.FindVariable(s.Variable ?? "");
                if (v == null || v.IsFb || v.Type != IecType.BOOL || v.Class != VarClass.Input)
                    problems.Add("[X] Sensor map '" + s.Variable + "': not a VAR_INPUT BOOL");
                else if (string.IsNullOrWhiteSpace(s.Mate)) problems.Add("[!] Sensor '" + s.Variable + "': no mate selected");
                else if (!driver.TryRead(s.Mate, out _)) problems.Add("[X] Sensor '" + s.Variable + "': mate '" + s.Mate + "' not found in the active assembly");
                else sensors.Add(s);
            }
            return problems;
        }

        public bool IsSensorDriven(string variable) => sensors.Any(s => string.Equals(s.Variable, variable, StringComparison.OrdinalIgnoreCase));
        public double PositionOf(OutputMapping o) => position.TryGetValue(o, out double p) ? p : double.NaN;

        /// <summary>One scan cycle at PLC time 'now'. Throws LdException when a bound mate has disappeared.</summary>
        public void Scan(TimeSpan now)
        {
            double dt = first ? 0 : (now - last).TotalSeconds;
            first = false; last = now;
            // 1. read inputs
            foreach (var s in sensors)
            {
                if (!driver.TryRead(s.Mate, out double value)) throw new LdException("[X] Mate '" + s.Mate + "' is no longer available");
                Engine.Set(s.Variable, s.Active(value));
            }
            // 2. solve
            Engine.Scan(now);
            // 3. write outputs (interpolated), 4. rebuild only when something moved
            bool moved = false;
            foreach (var o in outputs)
            {
                double next = o.Step(position[o], Engine.GetBool(o.Variable), dt);
                if (next == position[o]) continue;
                if (!driver.TryWrite(o.Mate, next)) throw new LdException("[X] Mate '" + o.Mate + "' is no longer available");
                position[o] = next; moved = true;
            }
            if (moved) driver.Commit();
        }
    }
}
