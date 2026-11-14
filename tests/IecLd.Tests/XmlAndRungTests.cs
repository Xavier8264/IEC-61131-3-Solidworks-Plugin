using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IecLd.Core;
using Xunit;
using static IecLd.Core.Ld;

namespace IecLd.Tests
{
    public class LiteralTests
    {
        [Theory]
        [InlineData("TRUE", IecType.BOOL, true)]
        [InlineData("false", IecType.BOOL, false)]
        [InlineData("BOOL#1", IecType.BOOL, true)]
        [InlineData("-12", IecType.INT, (short)-12)]
        [InlineData("1_000", IecType.INT, (short)1000)]
        [InlineData("16#FF", IecType.INT, (short)255)]
        [InlineData("2#1010", IecType.DINT, 10)]
        [InlineData("8#17", IecType.DINT, 15)]
        [InlineData("DINT#70000", IecType.DINT, 70000)]
        [InlineData("1.5", IecType.REAL, 1.5f)]
        [InlineData("-2.5E-1", IecType.REAL, -0.25f)]
        public void Valid_literals(string text, IecType type, object expected)
        {
            Assert.True(Literal.TryParse(text, type, out var v));
            Assert.Equal(expected, v);
        }

        [Theory]
        [InlineData("T#500ms", 500.0)]
        [InlineData("t#1s", 1000.0)]
        [InlineData("TIME#1m30s", 90000.0)]
        [InlineData("T#1h_2m_3s_4ms", 3723004.0)]
        [InlineData("T#1.5s", 1500.0)]
        [InlineData("T#1d", 86400000.0)]
        [InlineData("T#-250ms", -250.0)]
        public void Valid_time_literals(string text, double ms)
        {
            Assert.True(Literal.TryParse(text, IecType.TIME, out var v));
            Assert.Equal(TimeSpan.FromMilliseconds(ms), v);
        }

        [Theory]
        [InlineData("2", IecType.BOOL)]
        [InlineData("40000", IecType.INT)]
        [InlineData("1.0", IecType.INT)]
        [InlineData("INT#5", IecType.DINT)]
        [InlineData("5", IecType.REAL)]
        [InlineData("500ms", IecType.TIME)]
        [InlineData("T#5", IecType.TIME)]
        [InlineData("T#5x", IecType.TIME)]
        [InlineData("", IecType.INT)]
        public void Invalid_literals(string text, IecType type) => Assert.False(Literal.TryParse(text, type, out _));
    }

    public class XmlTests
    {
        static LdProgram Sample() => Corpus.Named().First(c => c.Name == "types_and_initials").Program;

        [Fact]
        public void Every_corpus_file_validates_against_the_TC6_XSD()
        {
            foreach (var c in Corpus.All())
                Assert.Empty(Tc6Xml.ValidateXsd(Tc6Xml.Write(c.Program)));
        }

        [Fact]
        public void Write_read_write_is_byte_identical()
        {
            foreach (var c in Corpus.All())
            {
                string xml = Tc6Xml.Write(c.Program);
                Assert.Equal(xml, Tc6Xml.Write(Tc6Xml.Read(xml)));
            }
        }

        [Fact]
        public void Reloaded_program_behaves_identically()
        {
            foreach (var c in Corpus.All().Take(30))
            {
                var again = new Case { Name = c.Name, Program = Tc6Xml.Read(Tc6Xml.Write(c.Program)), Scans = c.Scans };
                Assert.Equal(Reference.RunEngine(c).SelectMany(r => r), Reference.RunEngine(again).SelectMany(r => r));
            }
        }

        [Fact]
        public void Scan_interval_and_dates_survive_a_round_trip()
        {
            var p = Sample();
            p.ScanInterval = TimeSpan.FromMilliseconds(20);
            p.Modified = new DateTime(2026, 11, 13, 9, 30, 0);
            var q = Tc6Xml.Read(Tc6Xml.Write(p));
            Assert.Equal(p.ScanInterval, q.ScanInterval);
            Assert.Equal(p.Modified, q.Modified);
        }

        [Fact]
        public void Save_refuses_to_write_a_file_that_violates_the_XSD()
        {
            var p = Sample();
            p.Variables.Add(new Variable { Name = "X", TypeName = "NOT_A_TYPE" });
            string path = Path.Combine(Path.GetTempPath(), "iecld_never_written_" + Guid.NewGuid().ToString("N") + ".xml");
            var ex = Assert.Throws<LdException>(() => Tc6Xml.Save(p, path));
            Assert.Contains("violates the TC6 XSD", ex.Message);
            Assert.False(File.Exists(path));
        }

        [Theory]
        [InlineData("localId=\"1\"", "")]                                                  // required attribute removed
        [InlineData("<dataTypes/>", "<dataTypes/><bogus/>")]                              // unknown element
        [InlineData("http://www.plcopen.org/xml/tc6_0201\">", "http://example.org/x\">")] // wrong namespace
        [InlineData("</project>", "")]                                                     // not well-formed
        public void Load_fails_loudly_on_invalid_files(string find, string replace)
        {
            string xml = Tc6Xml.Write(Sample());
            Assert.Contains(find, xml);
            var ex = Assert.Throws<LdException>(() => Tc6Xml.Read(xml.Replace(find, replace)));
            Assert.Contains("[X]", ex.Message);
        }

        [Theory]
        [InlineData("pouType=\"program\"", "pouType=\"functionBlock\"", "exactly one POU of type PROGRAM")]
        [InlineData("<localVars>", "<localVars retain=\"true\">", "qualifier 'retain'")]
        [InlineData("<contact localId=\"2\" height=\"15\" width=\"21\" negated=\"false\">", "<contact localId=\"2\" height=\"15\" width=\"21\" negated=\"true\" edge=\"rising\">", "combined")]
        [InlineData("<contact localId=\"2\"", "<contact executionOrderId=\"3\" localId=\"2\"", "executionOrderId")]
        public void Load_rejects_features_outside_v1(string find, string replace, string expected)
        {
            string xml = Tc6Xml.Write(Sample());
            Assert.Contains(find, xml);
            var ex = Assert.Throws<LdException>(() => Tc6Xml.Read(xml.Replace(find, replace)));
            Assert.Contains(expected, ex.Message);
        }

        [Fact]
        public void Load_rejects_non_LD_bodies()
        {
            string xml = Tc6Xml.Write(Program("in A: BOOL; out Y: BOOL", Rung(NO("A"), Coil("Y"))));
            int a = xml.IndexOf("<LD>", StringComparison.Ordinal), b = xml.IndexOf("</LD>", StringComparison.Ordinal) + 5;
            string st = xml.Substring(0, a) + "<ST><xhtml:p><![CDATA[Y := A;]]></xhtml:p></ST>" + xml.Substring(b);
            Assert.Empty(Tc6Xml.ValidateXsd(st));                       // valid TC6, but not LD
            Assert.Contains("single LD body", Assert.Throws<LdException>(() => Tc6Xml.Read(st)).Message);
        }
    }

    public class RungTests
    {
        [Fact]
        public void Decompose_then_build_reproduces_every_corpus_program()
        {
            foreach (var c in Corpus.All())
            {
                string before = Tc6Xml.Write(c.Program);
                var rungs = RungLayout.Decompose(c.Program);
                Assert.All(rungs, r => Assert.True(r.Raw == null, c.Name + ": " + r.RawReason));
                RungLayout.Build(c.Program, rungs);
                Assert.Equal(before, Tc6Xml.Write(c.Program));
            }
        }

        [Fact]
        public void Bridge_network_is_kept_raw_and_still_runs_the_same()
        {
            // A-C in the top branch, B-D in the bottom branch, plus a link A -> D: not series/parallel.
            var c = new Case { Name = "bridge", Program = Program("in A,B,C,D: BOOL; out Y: BOOL", Rung(Par(S(NO("A"), NO("C")), S(NO("B"), NO("D"))), Coil("Y"))) };
            var contacts = c.Program.Elements.Where(e => e.Kind == ElementKind.Contact).ToDictionary(e => e.Variable);
            contacts["D"].In.Connections.Add(new Connection { RefId = contacts["A"].Id });
            c.Script(6, 50, (1, "A=TRUE D=TRUE"), (2, "A=FALSE"), (3, "B=TRUE"), (4, "D=FALSE C=TRUE A=TRUE"));
            var expected = Reference.RunEngine(c).SelectMany(r => r).ToList();
            Assert.Equal(1, expected[2 * 5 - 1]);                       // scan 1: A and D conduct through the bridge

            var rungs = RungLayout.Decompose(c.Program);
            Assert.Single(rungs);
            Assert.NotNull(rungs[0].Raw);
            RungLayout.Build(c.Program, rungs);
            Assert.Equal(expected, Reference.RunEngine(c).SelectMany(r => r).ToList());
        }

        [Fact]
        public void Rung_comments_survive_decompose_and_build()
        {
            var r1 = Rung(NO("A"), Coil("Y")); r1.Comment = "first";
            var r2 = Rung(NC("A"), Coil("Z")); r2.Comment = "second";
            var p = Program("in A: BOOL; out Y,Z: BOOL", r1, r2);
            var again = RungLayout.Decompose(Tc6Xml.Read(Tc6Xml.Write(p)));
            Assert.Equal(new[] { "first", "second" }, again.Select(r => r.Comment));
        }

        [Fact]
        public void Layout_keeps_evaluation_rows_on_a_10px_lattice()
        {
            // Position-based ordering (EV-9) is only unambiguous when sinks are >= 10 px apart or level.
            foreach (var c in Corpus.All())
            {
                var ys = c.Program.Elements.Where(e => e.Kind == ElementKind.Coil || e.Kind == ElementKind.OutVariable || e.Kind == ElementKind.Block)
                    .Select(e => e.Kind == ElementKind.Block ? e.Y + 22 : e.Y).ToList();
                Assert.All(ys, y => Assert.Equal(2, ((y % 10) + 10) % 10));
            }
        }

        [Fact]
        public void Empty_parallel_branch_is_rejected()
        {
            Assert.Throws<LdException>(() => Program("in A: BOOL; out Y: BOOL", Rung(Par(NO("A"), S()), Coil("Y"))));
        }
    }
}
