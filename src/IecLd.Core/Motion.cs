// I/O mapping between PLC variables and assembly mates, and the scan cycle
// (read inputs -> solve -> write outputs -> update the model). No SolidWorks dependency: mates are reached
// through IMateDriver. Units: degrees for angle mates, millimetres for distance mates.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace IecLd.Core
{
    public enum ActuatorKind { Servo, Cylinder }

    /// <summary>
    /// VAR_OUTPUT BOOL -> mate. Servo: angle mate, Rate = deg/s. Cylinder: distance mate, Rate = stroke time in s.
    /// Without Retract the output is a single-solenoid, spring-return valve: TRUE moves towards On, FALSE towards Off.
    /// With Retract it is a double-solenoid valve: Variable moves towards On, Retract towards Off. With both coils
    /// off or both on, a detented 5/2 valve keeps its last position (the stroke completes) and a closed-centre
    /// 5/3 valve (ClosedCentre) stops the motion where it is.
    /// </summary>
    public sealed class OutputMapping
    {
        [XmlAttribute] public string Variable;
        [XmlAttribute] public string Mate;
        [XmlAttribute] public ActuatorKind Kind;
        [XmlAttribute] public double Off;       // servo: home angle; cylinder: retracted distance
        [XmlAttribute] public double On;        // servo: target angle; cylinder: extended distance
        [XmlAttribute] public double Rate = 1;
        [XmlAttribute] public string Retract;   // second VAR_OUTPUT BOOL of a double-solenoid valve; empty = single solenoid
        [XmlAttribute, DefaultValue(false)] public bool ClosedCentre;

        /// <summary>Valve state, not saved: +1 towards On, -1 towards Off, 0 hold. Survives Stop -> Run; a cold start clears it.</summary>
        [XmlIgnore] public int Spool;

        public bool DoubleSolenoid => !string.IsNullOrWhiteSpace(Retract);

        /// <summary>Speed in mate units per second.</summary>
        public double Speed => Kind == ActuatorKind.Servo ? Rate : Math.Abs(On - Off) / Rate;

        /// <summary>Shift the valve from its coils and return the direction of motion (+1, -1, 0).</summary>
        public int Command(bool on, bool retract)
        {
            if (!DoubleSolenoid || on != retract) Spool = on ? 1 : -1;
            else if (ClosedCentre) Spool = 0;
            return Spool;
        }

        /// <summary>Next position after dt seconds: moves towards the commanded end at limited speed, never jumps.</summary>
        public double Step(double current, int direction, double dt)
        {
            if (direction == 0) return current;
            double target = direction > 0 ? On : Off, max = Speed * Math.Max(0, dt), d = target - current;
            return Math.Abs(d) <= max ? target : current + Math.Sign(d) * max;
        }
    }

    /// <summary>
    /// VAR_INPUT BOOL &lt;- mate. Window = 0: TRUE once the mate value has reached the threshold (end switch).
    /// Window &gt; 0: TRUE only while the value is within Threshold +/- Window / 2 (mid-stroke reed switch).
    /// Hysteresis: once TRUE, the sensor stays TRUE until the value is that much further outside.
    /// </summary>
    public sealed class SensorMapping
    {
        [XmlAttribute] public string Variable;
        [XmlAttribute] public string Mate;
        [XmlAttribute] public double Threshold;
        [XmlAttribute] public bool Below;       // FALSE: TRUE when value >= threshold; TRUE: when value <= threshold. Ignored with a window
        [XmlAttribute, DefaultValue(0.0)] public double Window;
        [XmlAttribute, DefaultValue(0.0)] public double Hysteresis;
        public const double Tolerance = 1e-6;

        /// <summary>
        /// State for a mate that moved from 'from' to 'to' since the last scan; 'was' is the last state.
        /// A window that the mate jumped right across within one scan still reads TRUE for that scan,
        /// so a narrow switch is never skipped by the size of the motion step.
        /// </summary>
        public bool Active(double from, double to, bool was)
        {
            double h = Tolerance + (was ? Hysteresis : 0);
            if (Window <= 0) return Below ? to <= Threshold + h : to >= Threshold - h;
            double lo = Threshold - Window / 2 - h, hi = Threshold + Window / 2 + h;
            return to >= lo && to <= hi || Math.Min(from, to) < lo && Math.Max(from, to) > hi;
        }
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
        /// <summary>Apply pending writes to the model (solve the mates again).</summary>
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
        readonly Dictionary<SensorMapping, (double Value, bool On)> seen = new Dictionary<SensorMapping, (double, bool)>();

        /// <summary>Fault injection: mates in this set do not move, whatever their output says (jammed cylinder, stalled servo).</summary>
        public ISet<string> Jammed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            outputs.Clear(); sensors.Clear(); position.Clear(); seen.Clear(); first = true;
            bool OutBool(string name)
            {
                var x = Engine.Program.FindVariable(name ?? "");
                return x != null && !x.IsFb && x.Type == IecType.BOOL && x.Class == VarClass.Output;
            }
            var driven = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Config.Outputs)
            {
                if (!OutBool(o.Variable)) problems.Add("[X] Output map '" + o.Variable + "': not a VAR_OUTPUT BOOL");
                else if (o.DoubleSolenoid && (!OutBool(o.Retract) || string.Equals(o.Retract, o.Variable, StringComparison.OrdinalIgnoreCase)))
                    problems.Add("[X] Output '" + o.Variable + "': retract coil '" + o.Retract + "' must be another VAR_OUTPUT BOOL");
                else if (string.IsNullOrWhiteSpace(o.Mate)) problems.Add("[!] Output '" + o.Variable + "': no mate selected");
                else if (o.Rate <= 0 || double.IsNaN(o.Rate) || double.IsInfinity(o.Rate))
                    problems.Add("[X] Output '" + o.Variable + "': " + (o.Kind == ActuatorKind.Servo ? "speed (deg/s)" : "stroke time (s)") + " must be > 0");
                else if (!driven.Add(o.Mate)) problems.Add("[X] Output '" + o.Variable + "': mate '" + o.Mate + "' is already driven by another output (for a double-solenoid valve put the second coil in Retract)");
                else if (!driver.TryRead(o.Mate, out double now)) problems.Add("[X] Output '" + o.Variable + "': mate '" + o.Mate + "' not found in the active assembly");
                else { outputs.Add(o); position[o] = now; }
            }
            foreach (var s in Config.Sensors)
            {
                var v = Engine.Program.FindVariable(s.Variable ?? "");
                if (v == null || v.IsFb || v.Type != IecType.BOOL || v.Class != VarClass.Input)
                    problems.Add("[X] Sensor map '" + s.Variable + "': not a VAR_INPUT BOOL");
                else if (string.IsNullOrWhiteSpace(s.Mate)) problems.Add("[!] Sensor '" + s.Variable + "': no mate selected");
                else if (!(s.Window >= 0) || !(s.Hysteresis >= 0)) problems.Add("[X] Sensor '" + s.Variable + "': window and hysteresis must be >= 0");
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
                bool on = seen.TryGetValue(s, out var last) ? s.Active(last.Value, value, last.On) : s.Active(value, value, false);
                seen[s] = (value, on);
                Engine.Set(s.Variable, on);
            }
            // 2. solve
            Engine.Scan(now);
            // 3. write outputs (interpolated), 4. update the model only when something moved
            bool moved = false;
            foreach (var o in outputs)
            {
                int direction = o.Command(Engine.GetBool(o.Variable), o.DoubleSolenoid && Engine.GetBool(o.Retract));
                if (Jammed.Contains(o.Mate)) continue;      // the valve shifts, the mechanism does not
                double next = o.Step(position[o], direction, dt);
                if (next == position[o]) continue;
                if (!driver.TryWrite(o.Mate, next)) throw new LdException("[X] Mate '" + o.Mate + "' is no longer available");
                position[o] = next; moved = true;
            }
            if (moved) driver.Commit();
        }
    }
}
