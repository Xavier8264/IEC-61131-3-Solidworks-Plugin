using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using IecLd.Core;
using Xunit;
using static IecLd.Core.Ld;

namespace IecLd.Tests
{
    // The editor's tree operations, checked by behaviour: build the edited rung and compare Y with the expected logic.
    public class RungEditTests
    {
        static void AssertLogic(Rung rung, Func<bool, bool, bool, bool> expected)
        {
            var e = new Engine(Program("in A,B,C: BOOL; out Y,Z: BOOL", rung));
            for (int i = 0; i < 8; i++)
            {
                bool a = (i & 1) != 0, b = (i & 2) != 0, c = (i & 4) != 0;
                e.Set("A", a); e.Set("B", b); e.Set("C", c);
                e.Scan(TimeSpan.FromMilliseconds(50 * i));
                Assert.True(expected(a, b, c) == e.GetBool("Y"), "A=" + a + " B=" + b + " C=" + c);
            }
        }

        [Fact]
        public void InsertAfter_adds_in_series_after_the_selection_or_at_the_end()
        {
            ContactNode a = NO("A"), c = NO("C");
            var rung = Rung(S(a, c), Coil("Y"));
            RungLayout.InsertAfter(rung, a, NC("B"));
            Assert.Equal(new[] { "A", "B", "C" }, RungLayout.Leaves(rung.Logic).Cast<ContactNode>().Select(n => n.Variable));
            AssertLogic(rung, (x, y, z) => x && !y && z);

            var empty = Rung(null, Coil("Y"));
            RungLayout.InsertAfter(empty, null, NO("B"));
            AssertLogic(empty, (x, y, z) => y);
        }

        [Fact]
        public void InsertAfter_inside_a_branch_stays_inside_that_branch()
        {
            var b = NO("B");
            var rung = Rung(Par(NO("A"), b), Coil("Y"));
            RungLayout.InsertAfter(rung, b, NO("C"));
            AssertLogic(rung, (x, y, z) => x || (y && z));
        }

        [Fact]
        public void AddBranch_wraps_one_contact_then_extends_the_same_parallel()
        {
            ContactNode a = NO("A"), b = NO("B");
            var rung = Rung(S(a, NO("C")), Coil("Y"));
            RungLayout.AddBranch(rung, a, b);                    // (A or B) and C
            AssertLogic(rung, (x, y, z) => (x || y) && z);
            var par = Assert.IsType<ParallelNode>(rung.Logic.Items[0]);
            RungLayout.AddBranch(rung, b, NC("C"));              // b is a whole branch -> third branch, no nesting
            Assert.Equal(3, par.Branches.Count);
            AssertLogic(rung, (x, y, z) => (x || y || !z) && z);
        }

        [Fact]
        public void AddBranch_without_selection_falls_back_to_series()
        {
            var rung = Rung(S(NO("A")), Coil("Y"));
            RungLayout.AddBranch(rung, null, NO("B"));
            AssertLogic(rung, (x, y, z) => x && y);
        }

        [Fact]
        public void Remove_collapses_emptied_branches_and_removes_coils()
        {
            ContactNode a = NO("A"), b = NO("B");
            CoilNode z = Coil("Z");
            var rung = Rung(S(Par(a, b), NO("C")), Coil("Y"), z);
            RungLayout.Remove(rung, b);                           // parallel with one branch left -> plain series
            Assert.All(rung.Logic.Items, n => Assert.IsType<ContactNode>(n));
            AssertLogic(rung, (x, y, c) => x && c);
            RungLayout.Remove(rung, a);
            AssertLogic(rung, (x, y, c) => c);
            RungLayout.Remove(rung, z);
            Assert.Single(rung.Coils);
        }
    }

    // Generates COMPLIANCE.md: every supported feature names the tests that prove it. The test fails when a
    // named test no longer exists, so the document cannot drift from the test suite.
    public class ComplianceTests
    {
        const string Diff = "DifferentialTests.Engine_matches_reference_scan_by_scan";

        static readonly (string Feature, string Tests)[] Supported =
        {
            ("File format: PLCopen TC6 XML v2.01, XSD-valid on every save", "XmlTests.Every_corpus_file_validates_against_the_TC6_XSD XmlTests.Save_refuses_to_write_a_file_that_violates_the_XSD"),
            ("File format: load rejects invalid XML / XSD violations", "XmlTests.Load_fails_loudly_on_invalid_files"),
            ("File format: load rejects features outside v1 instead of ignoring them", "XmlTests.Load_rejects_features_outside_v1 XmlTests.Load_rejects_non_LD_bodies"),
            ("File format: write -> read -> write is byte-identical", "XmlTests.Write_read_write_is_byte_identical XmlTests.Reloaded_program_behaves_identically XmlTests.Scan_interval_and_dates_survive_a_round_trip"),
            ("File format: Beremiz 1.6.2 loads and re-saves our files unchanged", "DifferentialTests.Beremiz_round_trip_is_clean"),
            ("Data types BOOL, INT, DINT, REAL, TIME with literals and initial values", "LiteralTests.Valid_literals LiteralTests.Valid_time_literals LiteralTests.Invalid_literals EngineTests.Initial_values_and_reset " + Diff),
            ("Variables: VAR_INPUT, VAR_OUTPUT, VAR; name and type validation", "EngineTests.Invalid_programs_are_rejected"),
            ("Contacts: normally open, normally closed", "EngineTests.Normally_open_and_normally_closed_contacts " + Diff),
            ("Contacts: rising edge (P), falling edge (N)", "EngineTests.P_contact_conducts_for_exactly_one_scan_per_rising_edge EngineTests.N_contact_conducts_for_exactly_one_scan_per_falling_edge EngineTests.N_contact_first_scan_follows_F_TRIG_behaviour EngineTests.Edge_contact_tracks_its_variable_even_without_left_power " + Diff),
            ("Coils: normal, negated, set (latch), reset (unlatch)", "EngineTests.Coil_types_normal_negated_set_reset " + Diff),
            ("Series and parallel branches (wired OR)", "EngineTests.Parallel_branches_are_a_wired_OR RungTests.Decompose_then_build_reproduces_every_corpus_program " + Diff),
            ("Network evaluation order: top to bottom, left to right", "EngineTests.Networks_evaluate_top_to_bottom EngineTests.Later_network_wins_when_two_coils_write_one_variable RungTests.Layout_keeps_evaluation_rows_on_a_10px_lattice " + Diff),
            ("Function blocks in rungs, outputs to variables and coils", "EngineTests.Block_outputs_reach_variables_and_coils EngineTests.Block_wiring_errors_are_rejected " + Diff),
            ("TON", "FbTests.TON_sets_Q_after_PT_and_clamps_ET FbTests.TON_reset_mid_timing_restarts_from_zero FbTests.TON_with_zero_PT_needs_one_more_scan FbTests.TON_drops_Q_when_IN_falls " + Diff),
            ("TOF", "FbTests.TOF_holds_Q_for_PT_after_IN_falls FbTests.TOF_retrigger_mid_timing_cancels_the_off_delay " + Diff),
            ("TP", "FbTests.TP_pulse_has_fixed_length_and_ignores_retrigger " + Diff),
            ("CTU", "FbTests.CTU_counts_edges_and_stops_at_PV FbTests.CTU_reset_dominates_count FbTests.CTU_with_zero_PV_has_Q_true_and_never_counts " + Diff),
            ("CTD", "FbTests.CTD_loads_counts_down_and_stops_at_zero " + Diff),
            ("CTUD", "FbTests.CTUD_counts_both_ways_and_simultaneous_edges_cancel FbTests.CTUD_reset_dominates_load " + Diff),
            ("R_TRIG, F_TRIG", "FbTests.R_TRIG_pulses_one_scan_per_rising_edge FbTests.R_TRIG_fires_on_first_scan_when_CLK_already_TRUE FbTests.F_TRIG_pulses_one_scan_per_falling_edge FbTests.F_TRIG_fires_on_first_scan_when_CLK_is_FALSE " + Diff),
            ("SR, RS", "FbTests.SR_is_set_dominant_and_RS_is_reset_dominant FbTests.SR_and_RS_latch_and_release " + Diff),
            ("Validation: wiring loops, unconnected contacts, type mismatches are errors", "EngineTests.Wiring_loop_is_rejected EngineTests.Unconnected_contact_is_rejected EngineTests.Block_wiring_errors_are_rejected RungTests.Empty_parallel_branch_is_rejected"),
            ("Editor model: rung tree <-> TC6 graph, comments, non series-parallel networks kept as-is", "RungTests.Decompose_then_build_reproduces_every_corpus_program RungTests.Bridge_network_is_kept_raw_and_still_runs_the_same RungTests.Rung_comments_survive_decompose_and_build"),
            ("Editor model: insert in series, add branch, delete", "RungEditTests.InsertAfter_adds_in_series_after_the_selection_or_at_the_end RungEditTests.InsertAfter_inside_a_branch_stays_inside_that_branch RungEditTests.AddBranch_wraps_one_contact_then_extends_the_same_parallel RungEditTests.AddBranch_without_selection_falls_back_to_series RungEditTests.Remove_collapses_emptied_branches_and_removes_coils"),
            ("Power-flow state per element (for the live view)", "EngineTests.Power_flow_state_is_exposed_per_element"),
            ("Motion: outputs drive mates at limited speed (no jumps), sensors read mates", "MotionTests.Cylinder_interpolates_over_its_stroke_time_without_jumps MotionTests.Sensor_sets_input_when_mate_reaches_threshold_and_servo_follows MotionTests.Cylinder_retracts_when_output_drops_mid_stroke MotionTests.Motion_starts_from_the_current_mate_value MotionTests.Rebuild_is_requested_only_when_something_moved"),
            ("Motion: double-solenoid valves (detented 5/2, closed-centre 5/3) on one mate", "MotionTests.Double_solenoid_detented_valve_keeps_its_last_position MotionTests.Double_solenoid_closed_centre_valve_stops_with_both_coils_off MotionTests.Double_solenoid_mapping_errors_are_reported"),
            ("Motion: window (mid-stroke) sensors and sensor hysteresis", "MotionTests.Window_sensor_is_true_only_while_the_mate_is_inside_and_is_never_stepped_over MotionTests.Sensor_hysteresis_holds_the_state_until_the_mate_is_clear"),
            ("Motion: fault injection, a jammed mate ignores its output", "MotionTests.Jammed_mate_does_not_move_and_resumes_when_released"),
            ("Motion: bad mappings and vanished mates are reported, never crash", "MotionTests.Missing_mates_and_bad_mappings_are_reported_and_left_out MotionTests.Mate_vanishing_while_running_stops_with_a_clear_error"),
            ("I/O map side-car file (.iomap.xml)", "MotionTests.IoMap_file_round_trips"),
        };

        static readonly string[] NotImplemented =
        {
            "Languages other than LD (IL, ST, FBD, SFC); LD bodies only",
            "POU types FUNCTION and FUNCTION_BLOCK; more than one POU; user-defined FBs",
            "User data types (arrays, structs, enums, subranges); STRING, WSTRING, DATE, TOD, DT, LREAL, SINT, LINT, unsigned and bit-string types",
            "Standard functions (ADD, MOVE, GT, SEL, ...), EN/ENO",
            "Standard FBs not listed above (RTC, SEMA, typed counters such as CTU_DINT, ...)",
            "VAR_IN_OUT, VAR_EXTERNAL, VAR_GLOBAL, VAR_TEMP; RETAIN, CONSTANT; located variables (AT %IX...)",
            "Contact / coil forms beyond those listed (combined modifiers, P and N coils, retentive coils)",
            "Negated, edge or storage modifiers on block pins; in-out pins",
            "Explicit executionOrderId (files that use it are rejected on load)",
            "Jumps, labels, returns, connectors and continuations",
            "Wiring feedback loops inside one network",
            "Multiple tasks, resources or configurations (one cyclic task; its interval is the scan time)",
            "Motion: mates without a driving dimension (coincident, concentric, ...), limit mates, collision detection, physics",
        };

        [Fact]
        public void Write_COMPLIANCE_md()
        {
            var tests = new HashSet<string>(typeof(ComplianceTests).Assembly.GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(m => m.GetCustomAttributes(typeof(FactAttribute), false).Length > 0)
                    .Select(m => t.Name + "." + m.Name)));
            var sb = new StringBuilder();
            sb.AppendLine("# IEC 61131-3 compliance").AppendLine();
            sb.AppendLine("Generated by `ComplianceTests.Write_COMPLIANCE_md` on every `dotnet test`. Do not edit by hand.");
            sb.AppendLine("The generator fails when a test named here does not exist. A feature is only proven when the");
            sb.AppendLine("whole test run is green. `" + Diff + "` compares the engine scan by scan with");
            sb.AppendLine("Beremiz PLCGenerator + MatIEC iec2c + gcc on " + Corpus.All().Count + " programs. See SOURCES.md for the rule behind each feature.");
            sb.AppendLine().AppendLine("## Supported").AppendLine().AppendLine("| Feature | Tests |").AppendLine("|---|---|");
            foreach (var (feature, names) in Supported)
            {
                var list = names.Split(' ');
                Assert.All(list, n => Assert.True(tests.Contains(n), "COMPLIANCE names a missing test: " + n));
                sb.AppendLine("| " + feature + " | " + string.Join("<br>", list) + " |");
            }
            sb.AppendLine().AppendLine("## Not implemented").AppendLine();
            sb.AppendLine("Files that use any of these are rejected on load with an error; nothing is silently dropped.").AppendLine();
            foreach (string n in NotImplemented) sb.AppendLine("- " + n);
            File.WriteAllText(Path.Combine(TestPaths.Root, "COMPLIANCE.md"), sb.ToString().Replace("\r\n", "\n"), new UTF8Encoding(false));
        }
    }
}
