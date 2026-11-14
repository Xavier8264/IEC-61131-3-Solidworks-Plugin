// Standard function blocks. Bodies are transcribed from the MatIEC standard library
// (matiec/lib/timer.txt, counter.txt, edge_detection.txt, bistable.txt), which states it is
// "based on the FINAL DRAFT - IEC 61131-3, 2nd Ed. (2001-12-10)". See SOURCES.md FB-1..FB-10.
using System;
using System.Collections.Generic;
using System.Linq;

namespace IecLd.Core
{
    public sealed class FbType
    {
        public string Name;
        public (string Name, IecType Type)[] Inputs, Outputs;
        public Action<Fb, TimeSpan> Body;
    }

    /// <summary>One FB instance. Inputs keep their last value when a pin is not connected.</summary>
    public sealed class Fb
    {
        public readonly FbType Type;
        public readonly Dictionary<string, object> V = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public Fb(FbType type)
        {
            Type = type;
            foreach (var p in type.Inputs.Concat(type.Outputs)) V[p.Name] = Literal.Default(p.Type);
        }

        public void Exec(TimeSpan now) => Type.Body(this, now);

        public bool B(string n) => V.TryGetValue(n, out var v) && (bool)v;
        public short I(string n) => V.TryGetValue(n, out var v) ? (short)v : (short)0;
        public TimeSpan T(string n) => V.TryGetValue(n, out var v) ? (TimeSpan)v : TimeSpan.Zero;
        public int State { get => V.TryGetValue("$STATE", out var v) ? (int)v : 0; set => V["$STATE"] = value; }

        /// <summary>Rising edge of an internal R_TRIG named n (Q := CLK AND NOT M; M := CLK).</summary>
        public bool Rise(string n, bool clk) { bool q = clk && !B(n); V[n] = clk; return q; }
    }

    public static class FbLibrary
    {
        static readonly (string, IecType) IN = ("IN", IecType.BOOL), PT = ("PT", IecType.TIME),
            Q = ("Q", IecType.BOOL), ET = ("ET", IecType.TIME), PV = ("PV", IecType.INT), CV = ("CV", IecType.INT);

        public static readonly Dictionary<string, FbType> Types = new[]
        {
            new FbType { Name = "TON", Inputs = new[] { IN, PT }, Outputs = new[] { Q, ET }, Body = Ton },
            new FbType { Name = "TOF", Inputs = new[] { IN, PT }, Outputs = new[] { Q, ET }, Body = Tof },
            new FbType { Name = "TP", Inputs = new[] { IN, PT }, Outputs = new[] { Q, ET }, Body = Tp },
            new FbType { Name = "CTU", Inputs = new[] { ("CU", IecType.BOOL), ("R", IecType.BOOL), PV }, Outputs = new[] { Q, CV }, Body = Ctu },
            new FbType { Name = "CTD", Inputs = new[] { ("CD", IecType.BOOL), ("LD", IecType.BOOL), PV }, Outputs = new[] { Q, CV }, Body = Ctd },
            new FbType { Name = "CTUD", Inputs = new[] { ("CU", IecType.BOOL), ("CD", IecType.BOOL), ("R", IecType.BOOL), ("LD", IecType.BOOL), PV },
                         Outputs = new[] { ("QU", IecType.BOOL), ("QD", IecType.BOOL), CV }, Body = Ctud },
            new FbType { Name = "R_TRIG", Inputs = new[] { ("CLK", IecType.BOOL) }, Outputs = new[] { Q }, Body = RTrig },
            new FbType { Name = "F_TRIG", Inputs = new[] { ("CLK", IecType.BOOL) }, Outputs = new[] { Q }, Body = FTrig },
            new FbType { Name = "SR", Inputs = new[] { ("S1", IecType.BOOL), ("R", IecType.BOOL) }, Outputs = new[] { ("Q1", IecType.BOOL) }, Body = Sr },
            new FbType { Name = "RS", Inputs = new[] { ("S", IecType.BOOL), ("R1", IecType.BOOL) }, Outputs = new[] { ("Q1", IecType.BOOL) }, Body = Rs },
        }.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

        // FB-1 TON: state machine 0-reset, 1-counting, 2-set (matiec/lib/timer.txt).
        static void Ton(Fb f, TimeSpan now)
        {
            bool inp = f.B("IN");
            if (f.State == 0 && !f.B("$PREV_IN") && inp)
            {
                f.State = 1; f.V["Q"] = false; f.V["$START"] = now;
            }
            else if (!inp)
            {
                f.V["ET"] = TimeSpan.Zero; f.V["Q"] = false; f.State = 0;
            }
            else if (f.State == 1)
            {
                if (f.T("$START") + f.T("PT") <= now) { f.State = 2; f.V["Q"] = true; f.V["ET"] = f.T("PT"); }
                else f.V["ET"] = now - f.T("$START");
            }
            f.V["$PREV_IN"] = inp;
        }

        // FB-2 TOF.
        static void Tof(Fb f, TimeSpan now)
        {
            bool inp = f.B("IN");
            if (f.State == 0 && f.B("$PREV_IN") && !inp)
            {
                f.State = 1; f.V["$START"] = now;
            }
            else if (inp)
            {
                f.V["ET"] = TimeSpan.Zero; f.State = 0;
            }
            else if (f.State == 1)
            {
                if (f.T("$START") + f.T("PT") <= now) { f.State = 2; f.V["ET"] = f.T("PT"); }
                else f.V["ET"] = now - f.T("$START");
            }
            f.V["Q"] = inp || f.State == 1;
            f.V["$PREV_IN"] = inp;
        }

        // FB-3 TP.
        static void Tp(Fb f, TimeSpan now)
        {
            bool inp = f.B("IN");
            if (f.State == 0 && !f.B("$PREV_IN") && inp)
            {
                f.State = 1; f.V["Q"] = true; f.V["$START"] = now;
            }
            else if (f.State == 1)
            {
                if (f.T("$START") + f.T("PT") <= now) { f.State = 2; f.V["Q"] = false; f.V["ET"] = f.T("PT"); }
                else f.V["ET"] = now - f.T("$START");
            }
            if (f.State == 2 && !inp) { f.V["ET"] = TimeSpan.Zero; f.State = 0; }
            f.V["$PREV_IN"] = inp;
        }

        // FB-4 CTU: IF R THEN CV := 0; ELSIF CU_T.Q AND (CV < PV) THEN CV := CV+1; END_IF; Q := (CV >= PV);
        static void Ctu(Fb f, TimeSpan now)
        {
            bool cu = f.Rise("$CU_T", f.B("CU"));
            if (f.B("R")) f.V["CV"] = (short)0;
            else if (cu && f.I("CV") < f.I("PV")) f.V["CV"] = (short)(f.I("CV") + 1);
            f.V["Q"] = f.I("CV") >= f.I("PV");
        }

        // FB-5 CTD: IF LD THEN CV := PV; ELSIF CD_T.Q AND (CV > 0) THEN CV := CV-1; END_IF; Q := (CV <= 0);
        static void Ctd(Fb f, TimeSpan now)
        {
            bool cd = f.Rise("$CD_T", f.B("CD"));
            if (f.B("LD")) f.V["CV"] = f.I("PV");
            else if (cd && f.I("CV") > 0) f.V["CV"] = (short)(f.I("CV") - 1);
            f.V["Q"] = f.I("CV") <= 0;
        }

        // FB-6 CTUD: R dominates LD; simultaneous CU and CD edges cancel.
        static void Ctud(Fb f, TimeSpan now)
        {
            bool cd = f.Rise("$CD_T", f.B("CD"));
            bool cu = f.Rise("$CU_T", f.B("CU"));
            if (f.B("R")) f.V["CV"] = (short)0;
            else if (f.B("LD")) f.V["CV"] = f.I("PV");
            else if (!(cu && cd))
            {
                if (cu && f.I("CV") < f.I("PV")) f.V["CV"] = (short)(f.I("CV") + 1);
                else if (cd && f.I("CV") > 0) f.V["CV"] = (short)(f.I("CV") - 1);
            }
            f.V["QU"] = f.I("CV") >= f.I("PV");
            f.V["QD"] = f.I("CV") <= 0;
        }

        // FB-7 R_TRIG: Q := CLK AND NOT M; M := CLK;
        static void RTrig(Fb f, TimeSpan now) => f.V["Q"] = f.Rise("$M", f.B("CLK"));

        // FB-8 F_TRIG: Q := NOT CLK AND NOT M; M := NOT CLK;
        // Note: with M initially FALSE, Q is TRUE on the first execution when CLK is FALSE.
        static void FTrig(Fb f, TimeSpan now) => f.V["Q"] = f.Rise("$M", !f.B("CLK"));

        // FB-9 SR (set dominant): Q1 := S1 OR ((NOT R) AND Q1);
        static void Sr(Fb f, TimeSpan now) => f.V["Q1"] = f.B("S1") || (!f.B("R") && f.B("Q1"));

        // FB-10 RS (reset dominant): Q1 := (NOT R1) AND (S OR Q1);
        static void Rs(Fb f, TimeSpan now) => f.V["Q1"] = !f.B("R1") && (f.B("S") || f.B("Q1"));
    }
}
