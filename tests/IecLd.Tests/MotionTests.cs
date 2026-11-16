using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IecLd.Core;
using Xunit;
using static IecLd.Core.Ld;

namespace IecLd.Tests
{
    public class MotionTests
    {
        sealed class FakeMates : IMateDriver
        {
            public readonly Dictionary<string, double> Values = new Dictionary<string, double>();
            public int Commits;
            public bool TryRead(string mate, out double value) => Values.TryGetValue(mate, out value);
            public bool TryWrite(string mate, double value) { if (!Values.ContainsKey(mate)) return false; Values[mate] = value; return true; }
            public void Commit() => Commits++;
        }

        static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

        static string Resave(string iomap)
        {
            string copy = Path.Combine(TestPaths.Out, "resave.iomap.xml");
            MotionConfig.Load(iomap).Save(copy);
            return File.ReadAllText(copy).Replace("\r\n", "\n");
        }

        // Cylinder extends on Go; sensor AtEnd goes TRUE at 100 mm and latches Done.
        static (ScanLoop Loop, FakeMates Mates, List<string> Problems) Cell()
        {
            var p = Program("in Go,AtEnd: BOOL; out Extend,Done,Swing: BOOL",
                Rung(NO("Go"), Coil("Extend")), Rung(NO("AtEnd"), Set("Done")), Rung(NO("Done"), Coil("Swing")));
            var cfg = new MotionConfig();
            cfg.Outputs.Add(new OutputMapping { Variable = "Extend", Mate = "Dist1", Kind = ActuatorKind.Cylinder, Off = 20, On = 100, Rate = 0.4 });
            cfg.Outputs.Add(new OutputMapping { Variable = "Swing", Mate = "Angle1", Kind = ActuatorKind.Servo, Off = 0, On = 90, Rate = 180 });
            cfg.Sensors.Add(new SensorMapping { Variable = "AtEnd", Mate = "Dist1", Threshold = 100 });
            var mates = new FakeMates { Values = { ["Dist1"] = 20, ["Angle1"] = 0 } };
            var loop = new ScanLoop(new Engine(p), cfg, mates);
            return (loop, mates, loop.Bind());
        }

        // Stop -> Run in the panel: the engine is kept and bound again to the model as it is now.
        [Fact]
        public void Binding_a_kept_engine_again_resumes_its_state_from_the_current_mate_position()
        {
            var (loop, mates, _) = Cell();
            loop.Engine.Set("Go", true);
            for (int i = 0; i <= 8; i++) loop.Scan(Ms(i * 50));            // full stroke: AtEnd seen on the next scan
            loop.Scan(Ms(450));
            Assert.True(loop.Engine.GetBool("Done"));
            long scans = loop.Engine.ScanCount;

            mates.Values["Dist1"] = 60;                                     // moved by hand while stopped
            var again = new ScanLoop(loop.Engine, loop.Config, mates);
            Assert.Empty(again.Bind());
            again.Scan(Ms(500));
            Assert.Equal(scans + 1, again.Engine.ScanCount);
            Assert.True(again.Engine.GetBool("Go"));
            Assert.True(again.Engine.GetBool("Done"));                      // latch survived
            Assert.Equal(60, mates.Values["Dist1"]);                        // first scan after binding never moves
            again.Scan(Ms(550));
            Assert.Equal(70, mates.Values["Dist1"], 6);                     // continues from 60, no jump back to the old position
        }

        [Fact]
        public void Cylinder_interpolates_over_its_stroke_time_without_jumps()
        {
            var (loop, mates, problems) = Cell();
            Assert.Empty(problems);
            loop.Engine.Set("Go", true);
            var trace = new List<double>();
            for (int i = 0; i <= 10; i++) { loop.Scan(Ms(50 * i)); trace.Add(mates.Values["Dist1"]); }
            Assert.Equal(20, trace[0]);                                         // first scan: dt = 0
            Assert.All(trace.Zip(trace.Skip(1), (a, b) => b - a), step => Assert.InRange(step, 0, 10.0001));     // 80 mm / 0.4 s * 50 ms
            Assert.Equal(100, trace[8], 6);                                     // 8 scans = 0.4 s stroke
            Assert.Equal(100, trace[10], 6);
        }

        [Fact]
        public void Sensor_sets_input_when_mate_reaches_threshold_and_servo_follows()
        {
            var (loop, mates, _) = Cell();
            loop.Engine.Set("Go", true);
            for (int i = 0; i <= 8; i++) loop.Scan(Ms(50 * i));
            Assert.False(loop.Engine.GetBool("AtEnd"));                        // reached this scan, read on the next
            loop.Scan(Ms(450));
            Assert.True(loop.Engine.GetBool("AtEnd")); Assert.True(loop.Engine.GetBool("Done"));
            Assert.Equal(9, mates.Values["Angle1"], 6);                        // same scan: 180 deg/s * 50 ms
            for (int i = 11; i <= 30; i++) loop.Scan(Ms(50 * i));
            Assert.Equal(90, mates.Values["Angle1"], 6);
        }

        [Fact]
        public void Cylinder_retracts_when_output_drops_mid_stroke()
        {
            var (loop, mates, _) = Cell();
            loop.Engine.Set("Go", true);
            for (int i = 0; i <= 4; i++) loop.Scan(Ms(50 * i));
            Assert.Equal(60, mates.Values["Dist1"], 6);
            loop.Engine.Set("Go", false);
            loop.Scan(Ms(250)); Assert.Equal(50, mates.Values["Dist1"], 6);
        }

        [Fact]
        public void Rebuild_is_requested_only_when_something_moved()
        {
            var (loop, mates, _) = Cell();
            for (int i = 0; i < 5; i++) loop.Scan(Ms(50 * i));
            Assert.Equal(0, mates.Commits);
            loop.Engine.Set("Go", true);
            loop.Scan(Ms(250)); loop.Scan(Ms(300));
            Assert.Equal(2, mates.Commits);
        }

        [Fact]
        public void Motion_starts_from_the_current_mate_value()
        {
            var (loop, mates, _) = Cell();
            mates.Values["Dist1"] = 70; loop.Bind();
            loop.Engine.Set("Go", true);
            loop.Scan(Ms(0)); loop.Scan(Ms(50));
            Assert.Equal(80, mates.Values["Dist1"], 6);
        }

        [Fact]
        public void Missing_mates_and_bad_mappings_are_reported_and_left_out()
        {
            var (loop, mates, _) = Cell();
            mates.Values.Remove("Angle1");
            loop.Config.Outputs.Add(new OutputMapping { Variable = "Go", Mate = "Dist1" });
            loop.Config.Outputs.Add(new OutputMapping { Variable = "Done", Mate = "Dist1", Rate = 1 });
            loop.Config.Outputs[0].Rate = 0;
            loop.Config.Sensors.Add(new SensorMapping { Variable = "Extend", Mate = "Dist1" });
            var problems = loop.Bind();
            Assert.Contains(problems, m => m.Contains("'Angle1' not found"));
            Assert.Contains(problems, m => m.Contains("'Go': not a VAR_OUTPUT BOOL"));
            Assert.Contains(problems, m => m.Contains("stroke time (s) must be > 0"));
            Assert.Contains(problems, m => m.Contains("'Extend': not a VAR_INPUT BOOL"));
            loop.Scan(Ms(0)); loop.Scan(Ms(50));        // still runs with the remaining mappings
        }

        [Fact]
        public void Mate_vanishing_while_running_stops_with_a_clear_error()
        {
            var (loop, mates, _) = Cell();
            loop.Scan(Ms(0));
            mates.Values.Remove("Dist1");
            Assert.Contains("no longer available", Assert.Throws<LdException>(() => loop.Scan(Ms(50))).Message);
        }

        // Double-solenoid valve on one cylinder: A energises the extend coil, B the retract coil. 10 mm per 50 ms scan.
        static (ScanLoop Loop, FakeMates Mates) Valve(bool closedCentre)
        {
            var p = Program("in A,B: BOOL; out Ext,Ret: BOOL", Rung(NO("A"), Coil("Ext")), Rung(NO("B"), Coil("Ret")));
            var cfg = new MotionConfig();
            cfg.Outputs.Add(new OutputMapping { Variable = "Ext", Retract = "Ret", ClosedCentre = closedCentre, Mate = "Dist1", Kind = ActuatorKind.Cylinder, Off = 20, On = 100, Rate = 0.4 });
            var mates = new FakeMates { Values = { ["Dist1"] = 60 } };
            var loop = new ScanLoop(new Engine(p), cfg, mates);
            Assert.Empty(loop.Bind());
            return (loop, mates);
        }

        static double Next(ScanLoop loop, FakeMates mates, ref int t, bool a, bool b)
        {
            loop.Engine.Set("A", a); loop.Engine.Set("B", b);
            loop.Scan(Ms(t += 50));
            return mates.Values["Dist1"];
        }

        [Fact]
        public void Double_solenoid_detented_valve_keeps_its_last_position()
        {
            var (loop, mates) = Valve(false);
            int t = -50;
            Assert.Equal(60, Next(loop, mates, ref t, false, false));       // cold start, no coil yet: holds mid-stroke
            Assert.Equal(60, Next(loop, mates, ref t, false, false));
            Assert.Equal(70, Next(loop, mates, ref t, true, false), 6);     // extend coil
            Assert.Equal(80, Next(loop, mates, ref t, false, false), 6);    // coil off: the stroke completes
            Assert.Equal(70, Next(loop, mates, ref t, false, true), 6);     // retract coil
            Assert.Equal(60, Next(loop, mates, ref t, true, true), 6);      // both on: the spool stays where it was
            Assert.Equal(70, Next(loop, mates, ref t, true, false), 6);

            var again = new ScanLoop(loop.Engine, loop.Config, mates);      // Stop -> Run keeps the valve position
            Assert.Empty(again.Bind());
            again.Scan(Ms(t += 50));                                        // first scan after binding never moves
            loop.Engine.Set("A", false);
            again.Scan(Ms(t += 50));
            Assert.Equal(80, mates.Values["Dist1"], 6);
        }

        [Fact]
        public void Double_solenoid_closed_centre_valve_stops_with_both_coils_off()
        {
            var (loop, mates) = Valve(true);
            int t = -50;
            Assert.Equal(60, Next(loop, mates, ref t, true, false));        // first scan: dt = 0
            Assert.Equal(70, Next(loop, mates, ref t, true, false), 6);
            Assert.Equal(70, Next(loop, mates, ref t, false, false), 6);    // both off: stops where it is
            Assert.Equal(60, Next(loop, mates, ref t, false, true), 6);
            Assert.Equal(60, Next(loop, mates, ref t, true, true), 6);      // both on: stops
        }

        [Fact]
        public void Double_solenoid_mapping_errors_are_reported()
        {
            var (loop, _) = Valve(false);
            loop.Config.Outputs[0].Retract = "A";
            Assert.Contains(loop.Bind(), m => m.Contains("retract coil 'A' must be another VAR_OUTPUT BOOL"));
            loop.Config.Outputs[0].Retract = "Ext";
            Assert.Contains(loop.Bind(), m => m.Contains("retract coil 'Ext' must be another VAR_OUTPUT BOOL"));
        }

        [Fact]
        public void Window_sensor_is_true_only_while_the_mate_is_inside_and_is_never_stepped_over()
        {
            var (loop, mates, _) = Cell();                                  // 10 mm per scan: 20, 30, ... 100
            var mid = loop.Config.Sensors[0];
            mid.Threshold = 60; mid.Window = 4;                             // 58 .. 62
            Assert.Empty(loop.Bind());
            loop.Engine.Set("Go", true);
            var on = new List<double>();
            for (int i = 0; i <= 10; i++) { loop.Scan(Ms(50 * i)); if (loop.Engine.GetBool("AtEnd")) on.Add(mates.Values["Dist1"]); }
            Assert.Single(on);                                              // TRUE for the one scan that read 60 mm

            mid.Threshold = 55;                                             // 53 .. 57: the 10 mm steps jump right over it
            mates.Values["Dist1"] = 20; loop.Engine.Reset(); Assert.Empty(loop.Bind());
            loop.Engine.Set("Go", true);
            int count = 0;
            for (int i = 0; i <= 10; i++) { loop.Scan(Ms(50 * i)); if (loop.Engine.GetBool("AtEnd")) count++; }
            Assert.Equal(1, count);
        }

        [Fact]
        public void Sensor_hysteresis_holds_the_state_until_the_mate_is_clear()
        {
            var (loop, mates, _) = Cell();
            loop.Config.Sensors[0].Hysteresis = 15;                         // on at 100 mm, off below 85 mm
            Assert.Empty(loop.Bind());
            loop.Engine.Set("Go", true);
            for (int i = 0; i <= 9; i++) loop.Scan(Ms(50 * i));
            Assert.True(loop.Engine.GetBool("AtEnd"));
            loop.Engine.Set("Go", false);
            loop.Scan(Ms(500)); loop.Scan(Ms(550));                         // second scan reads 90 mm
            Assert.True(loop.Engine.GetBool("AtEnd"));
            loop.Scan(Ms(600));                                             // reads 80 mm
            Assert.False(loop.Engine.GetBool("AtEnd"));

            var s = new SensorMapping { Threshold = 50, Window = 10, Hysteresis = 2 };
            Assert.False(s.Active(56, 56, false)); Assert.True(s.Active(56, 56, true)); Assert.False(s.Active(58, 58, true));
            loop.Config.Sensors[0].Hysteresis = -1;
            Assert.Contains(loop.Bind(), m => m.Contains("window and hysteresis must be >= 0"));
        }

        [Fact]
        public void Jammed_mate_does_not_move_and_resumes_when_released()
        {
            var (loop, mates, _) = Cell();
            loop.Engine.Set("Go", true);
            for (int i = 0; i <= 2; i++) loop.Scan(Ms(50 * i));
            Assert.Equal(40, mates.Values["Dist1"], 6);
            int commits = mates.Commits;
            loop.Jammed.Add("dist1");                                       // mate names are not case-sensitive
            loop.Scan(Ms(150)); loop.Scan(Ms(200));
            Assert.Equal(40, mates.Values["Dist1"], 6);
            Assert.Equal(commits, mates.Commits);
            Assert.True(loop.Engine.GetBool("Extend"));                     // the PLC still commands it
            loop.Jammed.Clear();
            loop.Scan(Ms(250));
            Assert.Equal(50, mates.Values["Dist1"], 6);
        }

        [Fact]
        public void IoMap_file_round_trips()
        {
            var (loop, _, _) = Cell();
            string path = Path.Combine(TestPaths.Out, "cell.iomap.xml");
            Directory.CreateDirectory(TestPaths.Out);
            loop.Config.Save(path);
            Assert.DoesNotContain("Retract", File.ReadAllText(path));       // unused options are not written: older files stay byte-identical
            Assert.DoesNotContain("Window", File.ReadAllText(path));
            Assert.Equal(File.ReadAllText(Path.Combine(TestPaths.Root, "tests", "assets", "cell_demo.iomap.xml")).Replace("\r\n", "\n"),
                Resave(Path.Combine(TestPaths.Root, "tests", "assets", "cell_demo.iomap.xml")));
            var (valve, _) = Valve(true);
            valve.Config.Sensors.Add(new SensorMapping { Variable = "A", Mate = "Dist1", Threshold = 60, Window = 4, Hysteresis = 0.5 });
            valve.Config.Save(path);
            var v = MotionConfig.Load(path);
            Assert.Equal("Ret", v.Outputs[0].Retract); Assert.True(v.Outputs[0].ClosedCentre);
            Assert.Equal(4, v.Sensors[0].Window); Assert.Equal(0.5, v.Sensors[0].Hysteresis);
            loop.Config.Save(path);
            var again = MotionConfig.Load(path);
            Assert.Equal(2, again.Outputs.Count);
            Assert.Equal(ActuatorKind.Cylinder, again.Outputs[0].Kind);
            Assert.Equal(0.4, again.Outputs[0].Rate);
            Assert.Equal("AtEnd", again.Sensors.Single().Variable);
            Assert.Equal("x.iomap.xml", Path.GetFileName(MotionConfig.PathFor(@"C:\a\x.xml")));
        }
    }
}
