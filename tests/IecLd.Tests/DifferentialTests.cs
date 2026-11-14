using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace IecLd.Tests
{
    /// <summary>Writes every corpus case, then runs the reference tool chain once for all of them.</summary>
    public sealed class ReferenceRun
    {
        public readonly string Dir = Path.Combine(TestPaths.Out, "diff");
        public readonly string Log;

        public ReferenceRun()
        {
            Directory.CreateDirectory(Dir);
            foreach (var stale in Directory.GetFiles(Dir, "*.ref.csv").Concat(Directory.GetFiles(Dir, "*.rt*.xml")))
                File.WriteAllText(stale, "");       // never compare against output of an earlier run
            foreach (var c in Corpus.All()) Reference.WriteCase(c, Dir);
            // Only these run: the folder may still hold cases of an earlier, larger run (IECLD_RANDOM).
            File.WriteAllText(Path.Combine(Dir, "cases.txt"), string.Concat(Corpus.All().Select(c => c.Name + "\n")));
            Log = Reference.RunReference(Dir);
            File.WriteAllText(Path.Combine(Dir, "reference.log"), Log);
        }
    }

    public class DifferentialTests : IClassFixture<ReferenceRun>
    {
        readonly ReferenceRun run;
        public DifferentialTests(ReferenceRun run) { this.run = run; }

        public static IEnumerable<object[]> Names() => Corpus.All().Select(c => new object[] { c.Name });

        [Fact]
        public void Reference_toolchain_ran_all_cases()
        {
            Assert.True(run.Log.Contains(Corpus.All().Count + " case(s), 0 failed"), "[X] reference run failed:\n" + run.Log);
        }

        [Theory]
        [MemberData(nameof(Names))]
        public void Engine_matches_reference_scan_by_scan(string name)
        {
            var problems = Reference.Compare(run.Dir, name);
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        [Theory]
        [MemberData(nameof(Names))]
        public void Beremiz_round_trip_is_clean(string name)
        {
            var problems = Reference.CompareRoundTrip(run.Dir, name);
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }
    }
}
