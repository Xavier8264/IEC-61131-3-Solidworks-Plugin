using System;
using System.IO;
using IecLd.Core;
using Xunit;
using static IecLd.Core.Ld;

namespace IecLd.Tests
{
    public class SmokeTests
    {
        [Fact]
        public void Emit_sample_for_reference_experiments()
        {
            var p = Program("in Start,Stop,Cnt,Rst: BOOL; out Motor,Lamp,Done: BOOL; out Elapsed: TIME; out Count: INT; var T1: TON; var C1: CTU",
                Rung(S(Par(NO("Start"), NO("Motor")), NC("Stop")), Coil("Motor")),
                Rung(S(NO("Motor"), FB("TON", "T1", "PT=T#200ms", "ET=Elapsed")), Coil("Lamp")),
                Rung(S(P("Cnt"), FB("CTU", "C1", "R=Rst;PV=3", "CV=Count")), Coil("Done")));
            var e = new Engine(p);
            string dir = Path.Combine(TestPaths.Out, "smoke");
            Directory.CreateDirectory(dir);
            Tc6Xml.Save(p, Path.Combine(dir, "sample.xml"));
            e.Set("Start", true);
            e.Scan(TimeSpan.Zero);
            Assert.True(e.GetBool("Motor"));
        }
    }

    static class TestPaths
    {
        public static string Root
        {
            get
            {
                var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
                while (d != null && !File.Exists(Path.Combine(d.FullName, "IecLd.sln"))) d = d.Parent;
                return d?.FullName ?? throw new InvalidOperationException("IecLd.sln not found");
            }
        }
        public static string Out => Path.Combine(Root, "tests", "out");
    }
}
