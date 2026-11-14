using System;
using System.Linq;
using IecLd.Core;
using Xunit;

namespace IecLd.Tests
{
    public class FbTests
    {
        static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);
        static Fb New(string type) => new Fb(FbLibrary.Types[type]);

        // Applies "PIN=value" assignments, executes at time t (ms).
        static Fb Step(Fb f, int t, params (string Pin, object Value)[] pins)
        {
            foreach (var (pin, value) in pins) f.V[pin] = value;
            f.Exec(Ms(t));
            return f;
        }

        [Fact]
        public void TON_sets_Q_after_PT_and_clamps_ET()
        {
            var f = New("TON");
            Step(f, 0, ("IN", true), ("PT", Ms(100)));
            Assert.False(f.B("Q")); Assert.Equal(Ms(0), f.T("ET"));
            Step(f, 50); Assert.False(f.B("Q")); Assert.Equal(Ms(50), f.T("ET"));
            Step(f, 100); Assert.True(f.B("Q")); Assert.Equal(Ms(100), f.T("ET"));
            Step(f, 500); Assert.True(f.B("Q")); Assert.Equal(Ms(100), f.T("ET"));
        }

        [Fact]
        public void TON_reset_mid_timing_restarts_from_zero()
        {
            var f = New("TON");
            Step(f, 0, ("IN", true), ("PT", Ms(100)));
            Step(f, 60); Assert.Equal(Ms(60), f.T("ET"));
            Step(f, 70, ("IN", false)); Assert.False(f.B("Q")); Assert.Equal(Ms(0), f.T("ET"));
            Step(f, 80, ("IN", true)); Assert.Equal(Ms(0), f.T("ET"));
            Step(f, 170); Assert.False(f.B("Q")); Assert.Equal(Ms(90), f.T("ET"));      // old 60 ms is not kept
            Step(f, 180); Assert.True(f.B("Q"));
        }

        [Fact]
        public void TON_with_zero_PT_needs_one_more_scan()
        {
            var f = New("TON");
            Step(f, 0, ("IN", true)); Assert.False(f.B("Q"));      // rising edge scan only starts the timer
            Step(f, 0); Assert.True(f.B("Q"));
        }

        [Fact]
        public void TON_drops_Q_when_IN_falls()
        {
            var f = New("TON");
            Step(f, 0, ("IN", true), ("PT", Ms(10))); Step(f, 20); Assert.True(f.B("Q"));
            Step(f, 30, ("IN", false)); Assert.False(f.B("Q")); Assert.Equal(Ms(0), f.T("ET"));
        }

        [Fact]
        public void TOF_holds_Q_for_PT_after_IN_falls()
        {
            var f = New("TOF");
            Step(f, 0, ("IN", true), ("PT", Ms(100))); Assert.True(f.B("Q"));
            Step(f, 50, ("IN", false)); Assert.True(f.B("Q")); Assert.Equal(Ms(0), f.T("ET"));
            Step(f, 100); Assert.True(f.B("Q")); Assert.Equal(Ms(50), f.T("ET"));
            Step(f, 150); Assert.False(f.B("Q")); Assert.Equal(Ms(100), f.T("ET"));
        }

        [Fact]
        public void TOF_retrigger_mid_timing_cancels_the_off_delay()
        {
            var f = New("TOF");
            Step(f, 0, ("IN", true), ("PT", Ms(100)));
            Step(f, 10, ("IN", false)); Step(f, 60);
            Step(f, 70, ("IN", true)); Assert.True(f.B("Q")); Assert.Equal(Ms(0), f.T("ET"));
            Step(f, 80, ("IN", false)); Step(f, 170); Assert.True(f.B("Q"));
            Step(f, 180); Assert.False(f.B("Q"));
        }

        [Fact]
        public void TP_pulse_has_fixed_length_and_ignores_retrigger()
        {
            var f = New("TP");
            Step(f, 0, ("IN", true), ("PT", Ms(100))); Assert.True(f.B("Q"));
            Step(f, 20, ("IN", false)); Step(f, 40, ("IN", true)); Assert.True(f.B("Q"));     // retrigger ignored
            Step(f, 99); Assert.True(f.B("Q"));
            Step(f, 100); Assert.False(f.B("Q")); Assert.Equal(Ms(100), f.T("ET"));
            Step(f, 120); Assert.False(f.B("Q")); Assert.Equal(Ms(100), f.T("ET"));           // ET held while IN stays TRUE
            Step(f, 140, ("IN", false)); Assert.Equal(Ms(0), f.T("ET"));
            Step(f, 160, ("IN", true)); Assert.True(f.B("Q"));                                 // new pulse
        }

        static void Pulse(Fb f, string pin) { Step(f, 0, (pin, true)); Step(f, 0, (pin, false)); }

        [Fact]
        public void CTU_counts_edges_and_stops_at_PV()
        {
            var f = New("CTU");
            f.V["PV"] = (short)2;
            Step(f, 0, ("CU", true)); Assert.Equal(1, f.I("CV")); Assert.False(f.B("Q"));
            Step(f, 0); Assert.Equal(1, f.I("CV"));                                             // level does not count
            Step(f, 0, ("CU", false));
            Step(f, 0, ("CU", true)); Assert.Equal(2, f.I("CV")); Assert.True(f.B("Q"));       // Q exactly at PV
            Step(f, 0, ("CU", false));
            Pulse(f, "CU"); Pulse(f, "CU");
            Assert.Equal(2, f.I("CV")); Assert.True(f.B("Q"));                                 // no counting beyond PV
        }

        [Fact]
        public void CTU_reset_dominates_count()
        {
            var f = New("CTU");
            f.V["PV"] = (short)5;
            Pulse(f, "CU"); Pulse(f, "CU");
            Step(f, 0, ("R", true), ("CU", true)); Assert.Equal(0, f.I("CV")); Assert.False(f.B("Q"));
            Step(f, 0, ("R", false)); Assert.Equal(0, f.I("CV"));                               // edge was consumed during reset
        }

        [Fact]
        public void CTU_with_zero_PV_has_Q_true_and_never_counts()
        {
            var f = New("CTU");
            Step(f, 0, ("CU", true)); Assert.True(f.B("Q")); Assert.Equal(0, f.I("CV"));
        }

        [Fact]
        public void CTD_loads_counts_down_and_stops_at_zero()
        {
            var f = New("CTD");
            Step(f, 0, ("LD", true), ("PV", (short)2)); Assert.Equal(2, f.I("CV")); Assert.False(f.B("Q"));
            Step(f, 0, ("LD", false));
            Pulse(f, "CD"); Assert.Equal(1, f.I("CV"));
            Pulse(f, "CD"); Assert.Equal(0, f.I("CV")); Assert.True(f.B("Q"));
            Pulse(f, "CD"); Assert.Equal(0, f.I("CV"));
        }

        [Fact]
        public void CTUD_counts_both_ways_and_simultaneous_edges_cancel()
        {
            var f = New("CTUD");
            f.V["PV"] = (short)3;
            Step(f, 0); Assert.True(f.B("QD")); Assert.False(f.B("QU"));
            Pulse(f, "CU"); Pulse(f, "CU"); Assert.Equal(2, f.I("CV")); Assert.False(f.B("QD"));
            Step(f, 0, ("CU", true), ("CD", true)); Assert.Equal(2, f.I("CV"));                 // cancel
            Step(f, 0, ("CU", false), ("CD", false));
            Pulse(f, "CD"); Assert.Equal(1, f.I("CV"));
            Pulse(f, "CU"); Pulse(f, "CU"); Pulse(f, "CU"); Assert.Equal(3, f.I("CV")); Assert.True(f.B("QU"));
        }

        [Fact]
        public void CTUD_reset_dominates_load()
        {
            var f = New("CTUD");
            Step(f, 0, ("PV", (short)4), ("LD", true)); Assert.Equal(4, f.I("CV")); Assert.True(f.B("QU"));
            Step(f, 0, ("R", true)); Assert.Equal(0, f.I("CV")); Assert.True(f.B("QD"));
        }

        [Fact]
        public void R_TRIG_pulses_one_scan_per_rising_edge()
        {
            var f = New("R_TRIG");
            var q = new[] { false, true, true, false, true }.Select(clk => Step(f, 0, ("CLK", clk)).B("Q")).ToArray();
            Assert.Equal(new[] { false, true, false, false, true }, q);
        }

        [Fact]
        public void R_TRIG_fires_on_first_scan_when_CLK_already_TRUE()
        {
            Assert.True(Step(New("R_TRIG"), 0, ("CLK", true)).B("Q"));
        }

        [Fact]
        public void F_TRIG_pulses_one_scan_per_falling_edge()
        {
            var f = New("F_TRIG");
            Step(f, 0, ("CLK", true));
            var q = new[] { true, false, false, true, false }.Select(clk => Step(f, 0, ("CLK", clk)).B("Q")).ToArray();
            Assert.Equal(new[] { false, true, false, false, true }, q);
        }

        [Fact]
        public void F_TRIG_fires_on_first_scan_when_CLK_is_FALSE()
        {
            var f = New("F_TRIG");
            Assert.True(Step(f, 0).B("Q"));         // documented quirk of the standard body (M starts FALSE)
            Assert.False(Step(f, 0).B("Q"));
        }

        [Fact]
        public void SR_is_set_dominant_and_RS_is_reset_dominant()
        {
            var sr = Step(New("SR"), 0, ("S1", true), ("R", true));
            var rs = Step(New("RS"), 0, ("S", true), ("R1", true));
            Assert.True(sr.B("Q1"));
            Assert.False(rs.B("Q1"));
        }

        [Fact]
        public void SR_and_RS_latch_and_release()
        {
            var sr = New("SR");
            Step(sr, 0, ("S1", true)); Step(sr, 0, ("S1", false)); Assert.True(sr.B("Q1"));
            Step(sr, 0, ("R", true)); Assert.False(sr.B("Q1"));
            var rs = New("RS");
            Step(rs, 0, ("S", true)); Step(rs, 0, ("S", false)); Assert.True(rs.B("Q1"));
            Step(rs, 0, ("R1", true)); Assert.False(rs.B("Q1"));
        }
    }
}
