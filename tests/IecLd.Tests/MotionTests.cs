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

        [Fact]
        public void IoMap_file_round_trips()
        {
            var (loop, _, _) = Cell();
            string path = Path.Combine(TestPaths.Out, "cell.iomap.xml");
            Directory.CreateDirectory(TestPaths.Out);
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
