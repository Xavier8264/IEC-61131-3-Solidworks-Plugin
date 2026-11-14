// Test programs shared by the engine tests and the differential harness.
using System;
using System.Collections.Generic;
using System.Linq;
using IecLd.Core;
using static IecLd.Core.Ld;

namespace IecLd.Tests
{
    public static class Corpus
    {
        static Case C(string name, LdProgram p) => new Case { Name = name, Program = p };

        public static List<Case> Named() => new List<Case>
        {
            C("contacts_no_nc", Program("in A,B: BOOL; out Y1,Y2,Y3: BOOL",
                    Rung(NO("A"), Coil("Y1")), Rung(NC("A"), Coil("Y2")), Rung(S(NO("A"), NC("B")), Coil("Y3"))))
                .Script(8, 50, (1, "A=TRUE"), (3, "B=TRUE"), (5, "A=FALSE"), (6, "B=FALSE")),

            C("contacts_edges", Program("in A,B: BOOL; out YP,YN,YG: BOOL",
                    Rung(P("A"), Coil("YP")), Rung(N("A"), Coil("YN")), Rung(S(NO("B"), P("A")), Coil("YG"))))
                .Script(14, 50, (2, "A=TRUE"), (3, "A=FALSE"), (4, "A=TRUE"), (5, "A=TRUE"), (6, "A=FALSE"), (8, "B=TRUE"), (10, "A=TRUE"), (11, "A=FALSE"), (12, "A=TRUE B=FALSE")),

            C("coils_all", Program("in A,SetIt,RstIt: BOOL; out Y,YN,L: BOOL",
                    Rung(NO("A"), Coil("Y"), NCoil("YN")), Rung(NO("SetIt"), Set("L")), Rung(NO("RstIt"), Rst("L"))))
                .Script(12, 50, (1, "A=TRUE"), (2, "SetIt=TRUE"), (3, "SetIt=FALSE"), (5, "RstIt=TRUE"), (6, "RstIt=FALSE A=FALSE"), (8, "SetIt=TRUE RstIt=TRUE"), (10, "SetIt=FALSE RstIt=FALSE")),

            C("parallel_branches", Program("in A,B,C,D,E,F: BOOL; out Y: BOOL",
                    Rung(S(Par(NO("A"), NO("B"), NC("C")), Par(NO("D"), S(NO("E"), NO("F")))), Coil("Y"))))
                .Script(16, 50, (1, "C=TRUE"), (2, "A=TRUE"), (3, "D=TRUE"), (4, "D=FALSE"), (5, "E=TRUE"), (6, "F=TRUE"), (7, "A=FALSE"), (8, "B=TRUE"), (10, "B=FALSE C=FALSE"), (12, "E=FALSE"), (13, "D=TRUE")),

            C("network_order", Program("in A,B: BOOL; out Y,Z,L: BOOL; var M: BOOL",
                    Rung(NO("M"), Coil("Y")),               // reads M before it is written this scan
                    Rung(NO("A"), Coil("M")),
                    Rung(NO("M"), Coil("Z")),               // reads M after it was written
                    Rung(NO("A"), Set("L")),
                    Rung(NO("B"), Rst("L"))))               // later network wins within one scan
                .Script(10, 50, (1, "A=TRUE"), (3, "A=FALSE"), (5, "A=TRUE B=TRUE"), (7, "A=FALSE B=FALSE")),

            C("seal_in", Program("in Start,Stop: BOOL; out Motor: BOOL",
                    Rung(S(Par(NO("Start"), NO("Motor")), NC("Stop")), Coil("Motor"))))
                .Script(10, 50, (1, "Start=TRUE"), (2, "Start=FALSE"), (5, "Stop=TRUE"), (6, "Stop=FALSE"), (7, "Start=TRUE Stop=TRUE")),

            C("fb_ton", Program("in A: BOOL; out Q: BOOL; out ET: TIME; var T1: TON",
                    Rung(S(NO("A"), FB("TON", "T1", "PT=T#200ms", "ET=ET")), Coil("Q"))))
                .Script(40, 50, (1, "A=TRUE"), (3, "A=FALSE"), (5, "A=TRUE"), (12, "A=FALSE"), (13, "A=TRUE"), (14, "A=FALSE"), (15, "A=TRUE"), (30, "A=FALSE")),

            C("fb_tof", Program("in A: BOOL; out Q: BOOL; out ET: TIME; var T1: TOF",
                    Rung(S(NO("A"), FB("TOF", "T1", "PT=T#200ms", "ET=ET")), Coil("Q"))))
                .Script(40, 50, (1, "A=TRUE"), (3, "A=FALSE"), (5, "A=TRUE"), (6, "A=FALSE"), (20, "A=TRUE"), (21, "A=FALSE"), (23, "A=TRUE"), (24, "A=FALSE")),

            C("fb_tp", Program("in A: BOOL; out Q: BOOL; out ET: TIME; var T1: TP",
                    Rung(S(NO("A"), FB("TP", "T1", "PT=T#200ms", "ET=ET")), Coil("Q"))))
                .Script(40, 50, (1, "A=TRUE"), (2, "A=FALSE"), (3, "A=TRUE"), (4, "A=FALSE"), (10, "A=TRUE"), (25, "A=FALSE"), (27, "A=TRUE"), (28, "A=FALSE"), (29, "A=TRUE")),

            C("fb_timer_pt_variable", Program("in A: BOOL; in PT: TIME; out Q: BOOL; out ET: TIME; var T1: TON",
                    Rung(S(NO("A"), FB("TON", "T1", "PT=PT", "ET=ET")), Coil("Q"))))
                .Script(30, 50, (0, "PT=T#300ms"), (1, "A=TRUE"), (4, "PT=T#100ms"), (8, "PT=T#1s"), (12, "A=FALSE"), (13, "A=TRUE PT=T#0ms"), (16, "A=FALSE")),

            C("fb_ctu", Program("in A,R: BOOL; in PV: INT; out Q: BOOL; out CV: INT; var C1: CTU",
                    Rung(S(NO("A"), FB("CTU", "C1", "R=R;PV=PV", "CV=CV")), Coil("Q"))))
                .Script(30, 50, (0, "PV=3"), (1, "A=TRUE"), (2, "A=FALSE"), (3, "A=TRUE"), (4, "A=FALSE"), (5, "A=TRUE"), (6, "A=FALSE"), (7, "A=TRUE"), (8, "A=FALSE"),
                    (10, "R=TRUE"), (11, "A=TRUE"), (12, "A=FALSE R=FALSE"), (13, "A=TRUE"), (14, "A=FALSE PV=1"), (16, "PV=5"), (17, "A=TRUE"), (18, "A=FALSE"), (19, "A=TRUE R=TRUE"), (20, "R=FALSE")),

            C("fb_ctd", Program("in A,L: BOOL; out Q: BOOL; out CV: INT; var C1: CTD",
                    Rung(S(NO("A"), FB("CTD", "C1", "LD=L;PV=2", "CV=CV")), Coil("Q"))))
                .Script(20, 50, (1, "L=TRUE"), (2, "L=FALSE"), (3, "A=TRUE"), (4, "A=FALSE"), (5, "A=TRUE"), (6, "A=FALSE"), (7, "A=TRUE"), (8, "A=FALSE"), (10, "L=TRUE A=TRUE"), (11, "L=FALSE"), (12, "A=FALSE"), (13, "A=TRUE")),

            C("fb_ctud", Program("in U,D,R,L: BOOL; out QU,QD: BOOL; out CV: INT; var C1: CTUD",
                    Rung(S(NO("U"), FB("CTUD", "C1", "CD=D;R=R;LD=L;PV=2", "QD=QD;CV=CV")), Coil("QU"))))
                .Script(30, 50, (1, "U=TRUE"), (2, "U=FALSE"), (3, "U=TRUE"), (4, "U=FALSE"), (5, "U=TRUE"), (6, "U=FALSE"), (7, "D=TRUE"), (8, "D=FALSE"), (9, "U=TRUE D=TRUE"), (10, "U=FALSE D=FALSE"),
                    (11, "D=TRUE"), (12, "D=FALSE"), (13, "D=TRUE"), (14, "D=FALSE"), (15, "L=TRUE"), (16, "L=FALSE"), (17, "R=TRUE L=TRUE"), (18, "R=FALSE L=FALSE"), (19, "U=TRUE"), (20, "U=FALSE D=TRUE")),

            C("fb_r_trig", Program("in A: BOOL; out Q: BOOL; var E1: R_TRIG", Rung(S(NO("A"), FB("R_TRIG", "E1")), Coil("Q"))))
                .Script(10, 50, (0, "A=TRUE"), (2, "A=FALSE"), (3, "A=TRUE"), (4, "A=FALSE"), (5, "A=TRUE"), (7, "A=FALSE")),

            C("fb_f_trig", Program("in A: BOOL; out Q: BOOL; var E1: F_TRIG", Rung(S(NO("A"), FB("F_TRIG", "E1")), Coil("Q"))))
                .Script(10, 50, (2, "A=TRUE"), (3, "A=FALSE"), (4, "A=TRUE"), (5, "A=FALSE"), (7, "A=TRUE")),

            C("fb_sr", Program("in S1,R: BOOL; out Q: BOOL; var B1: SR", Rung(S(NO("S1"), FB("SR", "B1", "R=R")), Coil("Q"))))
                .Script(12, 50, (1, "S1=TRUE"), (2, "S1=FALSE"), (4, "R=TRUE"), (5, "R=FALSE"), (6, "S1=TRUE R=TRUE"), (8, "S1=FALSE"), (9, "R=FALSE")),

            C("fb_rs", Program("in S1,R: BOOL; out Q: BOOL; var B1: RS", Rung(S(NO("S1"), FB("RS", "B1", "R1=R")), Coil("Q"))))
                .Script(12, 50, (1, "S1=TRUE"), (2, "S1=FALSE"), (4, "R=TRUE"), (5, "R=FALSE"), (6, "S1=TRUE R=TRUE"), (8, "R=FALSE"), (9, "S1=FALSE")),

            C("fb_in_branch", Program("in A,B: BOOL; out Y: BOOL; var T1: TON",
                    Rung(Par(S(NO("A"), FB("TON", "T1", "PT=T#100ms")), NO("B")), Coil("Y"))))
                .Script(12, 50, (1, "A=TRUE"), (5, "A=FALSE"), (6, "B=TRUE"), (7, "B=FALSE"), (8, "A=TRUE")),

            C("fb_without_coil", Program("in A,R: BOOL; out Y: BOOL; out N: INT; var C1: CTU; var M: BOOL",
                    Rung(S(NO("A"), FB("CTU", "C1", "R=R;PV=2", "CV=N"))),
                    Rung(NO("A"), Coil("Y"))))
                .Script(10, 50, (1, "A=TRUE"), (2, "A=FALSE"), (3, "A=TRUE"), (4, "A=FALSE"), (5, "A=TRUE"), (6, "R=TRUE"), (7, "R=FALSE A=FALSE")),

            C("types_and_initials", Program(
                    "in I: INT; in D: DINT; in R: REAL; in T: TIME; in A: BOOL; out Q: BOOL; out N: INT; out E: TIME; " +
                    "var K: INT := 16#7F; var D2: DINT := -100000; var F: REAL := 1.5E3; var T2: TIME := T#1m2s3ms; var B: BOOL := TRUE; " +
                    "var K2: INT := -32768; var D3: DINT := 2147483647; var F2: REAL := -0.125; var T3: TIME := T#1.5s; var T1: TON; var C1: CTU",
                    Rung(S(NO("A"), NO("B"), FB("TON", "T1", "PT=T", "ET=E")), Coil("Q")),
                    Rung(S(NO("A"), FB("CTU", "C1", "PV=I", "CV=N")))))
                .Script(12, 50, (0, "I=2 D=123456 R=3.25 T=T#150ms"), (1, "A=TRUE"), (6, "A=FALSE I=-5 D=-7 R=-1.0E-3"), (7, "A=TRUE"), (8, "A=FALSE"), (9, "A=TRUE T=T#2h")),
        };

        // ------------------------------------------------------------------ random programs

        static readonly string[] Pts = { "T#0ms", "T#75ms", "T#100ms", "T#250ms", "T#1s", "PT1", "PT2" };
        static readonly string[] Pvs = { "0", "1", "3", "5", "PV1", "PV2" };

        public static Case Random(int seed)
        {
            var rnd = new Random(seed);
            T Pick<T>(IList<T> xs) => xs[rnd.Next(xs.Count)];
            var ins = Enumerable.Range(0, 5).Select(i => "I" + i).ToList();
            var outs = Enumerable.Range(0, 5).Select(i => "Q" + i).ToList();
            var mems = Enumerable.Range(0, 3).Select(i => "M" + i).ToList();
            var bools = ins.Concat(outs).Concat(mems).ToList();
            var writable = outs.Concat(mems).ToList();
            string decl = "in " + string.Join(",", ins) + ": BOOL; in PT1,PT2: TIME; in PV1,PV2: INT; out " + string.Join(",", outs) + ": BOOL; var "
                + string.Join(",", mems) + ": BOOL";
            int fbCount = 0;
            var extra = new List<string>();

            ContactNode Contact()
            {
                int k = rnd.Next(10);
                return new ContactNode { Variable = Pick(bools), Modifier = k < 5 ? Modifier.None : k < 8 ? Modifier.Negated : k < 9 ? Modifier.Rising : Modifier.Falling };
            }
            BlockNode Block()
            {
                string type = Pick(FbLibrary.Types.Keys.ToList()), name = "FB" + fbCount++;
                var ft = FbLibrary.Types[type];
                var b = new BlockNode { TypeName = type, InstanceName = name };
                extra.Add("var " + name + ": " + type);
                foreach (var pin in ft.Inputs.Skip(1))
                {
                    if (rnd.Next(5) == 0) continue;                 // sometimes left unconnected
                    b.Inputs[pin.Name] = pin.Type == IecType.BOOL ? Pick(bools) : pin.Type == IecType.TIME ? Pick(Pts) : Pick(Pvs);
                }
                foreach (var pin in ft.Outputs.Skip(1))
                {
                    if (rnd.Next(2) == 0) continue;
                    string target = name + "_" + pin.Name;
                    extra.Add((pin.Type == IecType.BOOL ? "var " : "out ") + target + ": " + pin.Type);
                    b.Outputs[pin.Name] = target;
                }
                return b;
            }
            Node Expr(int depth)
            {
                int k = rnd.Next(10);
                if (depth >= 3 || k < 4) return rnd.Next(6) == 0 && fbCount < 6 ? (Node)Block() : Contact();
                if (k < 7) return new SeriesNode { Items = Enumerable.Range(0, rnd.Next(2, 4)).Select(_ => Expr(depth + 1)).ToList() };
                return Par(Enumerable.Range(0, rnd.Next(2, 4)).Select(_ => Expr(depth + 1)).ToArray());
            }
            CoilNode CoilOf()
            {
                int k = rnd.Next(10);
                return new CoilNode { Variable = Pick(writable), Modifier = k < 6 ? Modifier.None : k < 7 ? Modifier.Negated : k < 9 ? Modifier.Set : Modifier.Reset };
            }

            var rungs = new List<Rung>();
            int n = rnd.Next(3, 9);
            for (int i = 0; i < n; i++)
            {
                var logic = Expr(0);
                var series = logic as SeriesNode ?? S(logic);
                bool endsInBlock = series.Items.LastOrDefault() is BlockNode;
                int coils = endsInBlock && rnd.Next(3) == 0 ? 0 : rnd.Next(1, 4);
                rungs.Add(new Rung { Logic = series, Coils = Enumerable.Range(0, coils).Select(_ => CoilOf()).ToList() });
            }
            var c = new Case { Name = "random_" + seed.ToString("000"), Program = Program(decl + "; " + string.Join("; ", extra), rungs.ToArray()) };

            // Input sequence: persistent random toggles, jittered scan times.
            var cur = c.InputVars.ToDictionary(v => v.Name, v => Literal.Default(v.Type));
            long t = 0;
            for (int scan = 0; scan < 150; scan++)
            {
                foreach (var v in c.InputVars)
                {
                    if (v.Type == IecType.BOOL) { if (rnd.Next(5) == 0) cur[v.Name] = !(bool)cur[v.Name]; }
                    else if (rnd.Next(25) == 0 || scan == 0)
                        cur[v.Name] = v.Type == IecType.TIME ? (object)TimeSpan.FromMilliseconds(rnd.Next(0, 9) * 50) : (short)rnd.Next(-1, 6);
                }
                c.Scans.Add((TimeSpan.FromMilliseconds(t), new Dictionary<string, object>(cur)));
                t += rnd.Next(4) == 0 ? rnd.Next(5, 130) : 50;
            }
            return c;
        }

        // IECLD_RANDOM=500 runs an extended differential test.
        public static readonly int RandomCount = int.TryParse(Environment.GetEnvironmentVariable("IECLD_RANDOM"), out int n) ? n : 60;
        public static List<Case> All() => Named().Concat(Enumerable.Range(1, RandomCount).Select(Random)).ToList();
    }
}
