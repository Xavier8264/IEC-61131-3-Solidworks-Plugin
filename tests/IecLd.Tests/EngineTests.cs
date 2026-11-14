using System;
using System.Collections.Generic;
using System.Linq;
using IecLd.Core;
using Xunit;
using static IecLd.Core.Ld;

namespace IecLd.Tests
{
    public class EngineTests
    {
        // Runs one scan per input string ("A=1 B=0"), returns the BOOL variable 'watch' after each scan.
        static bool[] Run(Engine e, string watch, params string[] scans)
        {
            var result = new List<bool>();
            int i = 0;
            foreach (var s in scans)
            {
                foreach (var kv in s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=')))
                    e.Set(kv[0], kv[1] == "1");
                e.Scan(TimeSpan.FromMilliseconds(50 * i++));
                result.Add(e.GetBool(watch));
            }
            return result.ToArray();
        }

        static bool[] Bits(string s) => s.Select(c => c == '1').ToArray();

        [Fact]
        public void Normally_open_and_normally_closed_contacts()
        {
            var e = new Engine(Program("in A: BOOL; out YNO,YNC: BOOL", Rung(NO("A"), Coil("YNO")), Rung(NC("A"), Coil("YNC"))));
            Assert.Equal(Bits("010"), Run(e, "YNO", "A=0", "A=1", "A=0"));
            e.Reset();
            Assert.Equal(Bits("101"), Run(e, "YNC", "A=0", "A=1", "A=0"));
        }

        [Fact]
        public void P_contact_conducts_for_exactly_one_scan_per_rising_edge()
        {
            var e = new Engine(Program("in A: BOOL; out Y: BOOL", Rung(P("A"), Coil("Y"))));
            Assert.Equal(Bits("0100101"), Run(e, "Y", "A=0", "A=1", "A=1", "A=0", "A=1", "A=0", "A=1"));
        }

        [Fact]
        public void N_contact_conducts_for_exactly_one_scan_per_falling_edge()
        {
            var e = new Engine(Program("in A: BOOL; out Y: BOOL", Rung(N("A"), Coil("Y"))));
            Assert.Equal(Bits("0010010"), Run(e, "Y", "A=1", "A=1", "A=0", "A=0", "A=1", "A=0", "A=0"));
        }

        [Fact]
        public void N_contact_first_scan_follows_F_TRIG_behaviour()
        {
            // [!] UNVERIFIED against the standard text; matches Beremiz/MatIEC (see SOURCES.md EV-8).
            var e = new Engine(Program("in A: BOOL; out Y: BOOL", Rung(N("A"), Coil("Y"))));
            Assert.Equal(Bits("10"), Run(e, "Y", "A=0", "A=0"));
        }

        [Fact]
        public void Edge_contact_tracks_its_variable_even_without_left_power()
        {
            var e = new Engine(Program("in G,A: BOOL; out Y: BOOL", Rung(S(NO("G"), P("A")), Coil("Y"))));
            // A rises while G is off; when G comes on later there is no edge left to report.
            Assert.Equal(Bits("0000"), Run(e, "Y", "A=0", "A=1", "G=1", "G=1"));
            Assert.Equal(Bits("01"), Run(e, "Y", "A=0", "A=1"));
        }

        [Fact]
        public void Coil_types_normal_negated_set_reset()
        {
            var e = new Engine(Program("in A,SetIt,RstIt: BOOL; out Y,YN,L: BOOL",
                Rung(NO("A"), Coil("Y"), NCoil("YN")), Rung(NO("SetIt"), Set("L")), Rung(NO("RstIt"), Rst("L"))));
            Assert.Equal(Bits("010"), Run(e, "Y", "A=0", "A=1", "A=0"));
            Assert.Equal(Bits("101"), Run(e, "YN", "A=0", "A=1", "A=0"));
            Assert.Equal(Bits("011100"), Run(e, "L", "SetIt=0", "SetIt=1", "SetIt=0", "SetIt=0", "RstIt=1", "RstIt=0"));
        }

        [Fact]
        public void Parallel_branches_are_a_wired_OR()
        {
            var e = new Engine(Program("in A,B,C: BOOL; out Y: BOOL", Rung(S(Par(NO("A"), NO("B")), NO("C")), Coil("Y"))));
            Assert.Equal(Bits("00110"), Run(e, "Y", "C=1", "C=0 A=1", "C=1", "A=0 B=1", "B=0"));
        }

        [Fact]
        public void Networks_evaluate_top_to_bottom()
        {
            var e = new Engine(Program("in A: BOOL; out Before,After: BOOL; var M: BOOL",
                Rung(NO("M"), Coil("Before")), Rung(NO("A"), Coil("M")), Rung(NO("M"), Coil("After"))));
            Assert.Equal(Bits("011"), Run(e, "After", "A=0", "A=1", "A=1"));
            e.Reset();
            Assert.Equal(Bits("001"), Run(e, "Before", "A=0", "A=1", "A=1"));       // one scan late
        }

        [Fact]
        public void Later_network_wins_when_two_coils_write_one_variable()
        {
            var e = new Engine(Program("in A,B: BOOL; out L: BOOL", Rung(NO("A"), Set("L")), Rung(NO("B"), Rst("L"))));
            Assert.Equal(Bits("100"), Run(e, "L", "A=1", "B=1", "B=0 A=0"));
        }

        [Fact]
        public void Block_outputs_reach_variables_and_coils()
        {
            var p = Program("in A: BOOL; out Q: BOOL; out E: TIME; var T1: TON", Rung(S(NO("A"), FB("TON", "T1", "PT=T#100ms", "ET=E")), Coil("Q")));
            var e = new Engine(p);
            Assert.Equal(Bits("0011"), Run(e, "Q", "A=1", "A=1", "A=1", "A=1"));
            Assert.Equal(TimeSpan.FromMilliseconds(100), e.Get("E"));
        }

        [Fact]
        public void Initial_values_and_reset()
        {
            var e = new Engine(Program("in A: BOOL; out Y: BOOL; var N: INT := 7; var D: DINT := 16#10; var F: REAL := 2.5; var T: TIME := T#1s500ms; var B: BOOL := TRUE",
                Rung(NO("A"), Coil("Y"))));
            Assert.Equal((short)7, e.Get("N")); Assert.Equal(16, e.Get("D")); Assert.Equal(2.5f, e.Get("F"));
            Assert.Equal(TimeSpan.FromMilliseconds(1500), e.Get("T")); Assert.Equal(true, e.Get("B"));
            e.Set("N", 3); e.Reset();
            Assert.Equal((short)7, e.Get("N"));
        }

        [Fact]
        public void Power_flow_state_is_exposed_per_element()
        {
            var p = Program("in A,B: BOOL; out Y: BOOL", Rung(S(NO("A"), NO("B")), Coil("Y")));
            var e = new Engine(p);
            e.Set("A", true); e.Scan(TimeSpan.Zero);
            var contacts = p.Elements.Where(x => x.Kind == ElementKind.Contact).ToList();
            Assert.True(e.Power[contacts[0].Id]); Assert.False(e.Power[contacts[1].Id]);
            Assert.False(e.Power[p.Elements.Single(x => x.Kind == ElementKind.Coil).Id]);
        }

        [Theory]
        [InlineData("in A: BOOL; out Y: BOOL", "A", "Nope", "not a declared BOOL")]
        [InlineData("in A: BOOL; out Y: INT", "A", "Y", "not a declared BOOL")]
        [InlineData("in A,Y: BOOL", "A", "Y", "cannot write VAR_INPUT")]
        [InlineData("in A,a: BOOL; out Y: BOOL", "A", "Y", "Duplicate variable")]
        [InlineData("in A: BOOL; out Y: BOOL; var IF: BOOL", "A", "Y", "Invalid variable name")]
        [InlineData("in A: BOOL; out Y: BOOL; var X: LREAL", "A", "Y", "unsupported type")]
        [InlineData("in A: BOOL; out Y: BOOL; var X: INT := 99999", "A", "Y", "invalid INT initial value")]
        public void Invalid_programs_are_rejected(string vars, string contact, string coil, string expected)
        {
            var ex = Assert.Throws<LdException>(() => new Engine(Program(vars, Rung(NO(contact), Coil(coil)))));
            Assert.Contains(expected, ex.Message);
        }

        [Fact]
        public void Block_wiring_errors_are_rejected()
        {
            string vars = "in A: BOOL; out Y: BOOL; out N: DINT; var T1: TON; var C1: CTU";
            Assert.Contains("not declared as TON", Assert.Throws<LdException>(() => new Engine(Program(vars, Rung(S(NO("A"), FB("TON", "C1")), Coil("Y"))))).Message);
            Assert.Contains("valid TIME literal", Assert.Throws<LdException>(() => new Engine(Program(vars, Rung(S(NO("A"), FB("TON", "T1", "PT=5")), Coil("Y"))))).Message);
            Assert.Contains("type mismatch", Assert.Throws<LdException>(() => new Engine(Program(vars, Rung(S(NO("A"), FB("CTU", "C1", null, "CV=N")), Coil("Y"))))).Message);
            Assert.Contains("more than one block", Assert.Throws<LdException>(() => new Engine(Program(vars,
                Rung(S(NO("A"), FB("TON", "T1")), Coil("Y")), Rung(S(NO("A"), FB("TON", "T1")), Coil("Y"))))).Message);
        }

        [Fact]
        public void Wiring_loop_is_rejected()
        {
            var p = Program("in A,B: BOOL; out Y: BOOL", Rung(S(NO("A"), NO("B")), Coil("Y")));
            var contacts = p.Elements.Where(x => x.Kind == ElementKind.Contact).ToList();
            contacts[0].In.Connections.Add(new Connection { RefId = contacts[1].Id });
            Assert.Contains("Wiring loop", Assert.Throws<LdException>(() => new Engine(p)).Message);
        }

        [Fact]
        public void Unconnected_contact_is_rejected()
        {
            var p = Program("in A: BOOL; out Y: BOOL", Rung(NO("A"), Coil("Y")));
            p.Elements.Single(x => x.Kind == ElementKind.Contact).In.Connections.Clear();
            Assert.Contains("must be connected", Assert.Throws<LdException>(() => new Engine(p)).Message);
        }
    }
}
