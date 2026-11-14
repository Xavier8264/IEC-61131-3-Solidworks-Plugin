// Small helpers to build LD programs in code (tests, demo program).
using System;
using System.Collections.Generic;
using System.Linq;

namespace IecLd.Core
{
    public static class Ld
    {
        public static ContactNode NO(string v) => new ContactNode { Variable = v };
        public static ContactNode NC(string v) => new ContactNode { Variable = v, Modifier = Modifier.Negated };
        public static ContactNode P(string v) => new ContactNode { Variable = v, Modifier = Modifier.Rising };
        public static ContactNode N(string v) => new ContactNode { Variable = v, Modifier = Modifier.Falling };
        public static CoilNode Coil(string v) => new CoilNode { Variable = v };
        public static CoilNode NCoil(string v) => new CoilNode { Variable = v, Modifier = Modifier.Negated };
        public static CoilNode Set(string v) => new CoilNode { Variable = v, Modifier = Modifier.Set };
        public static CoilNode Rst(string v) => new CoilNode { Variable = v, Modifier = Modifier.Reset };

        public static SeriesNode S(params Node[] items) => new SeriesNode { Items = items.ToList() };
        public static ParallelNode Par(params Node[] branches) =>
            new ParallelNode { Branches = branches.Select(b => b as SeriesNode ?? S(b)).ToList() };

        /// <summary>FB("TON", "T1", "PT=T#500ms", "ET=Elapsed"): pins as name=operand, separated by ';'.</summary>
        public static BlockNode FB(string type, string instance, string inputs = null, string outputs = null)
        {
            var b = new BlockNode { TypeName = type, InstanceName = instance };
            foreach (var kv in Pairs(inputs)) b.Inputs[kv.Key] = kv.Value;
            foreach (var kv in Pairs(outputs)) b.Outputs[kv.Key] = kv.Value;
            return b;
        }

        static IEnumerable<KeyValuePair<string, string>> Pairs(string s) =>
            (s ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Split(new[] { '=' }, 2)).Select(x => new KeyValuePair<string, string>(x[0].Trim(), x[1].Trim()));

        public static Rung Rung(Node logic, params CoilNode[] coils) =>
            new Rung { Logic = logic as SeriesNode ?? (logic == null ? S() : S(logic)), Coils = coils.ToList() };

        /// <summary>Declarations: "in A,B: BOOL; out Y: BOOL; var T1: TON; var N: INT := 5".</summary>
        public static List<Variable> Vars(string decl)
        {
            var list = new List<Variable>();
            foreach (var d in decl.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.IsNullOrWhiteSpace(d)) continue;
                string s = d.Trim(), init = null;
                int a = s.IndexOf(":=", StringComparison.Ordinal);
                if (a >= 0) { init = s.Substring(a + 2).Trim(); s = s.Substring(0, a); }
                int sp = s.IndexOf(' '), colon = s.IndexOf(':');
                string kind = s.Substring(0, sp).Trim().ToLowerInvariant();
                var cls = kind == "in" ? VarClass.Input : kind == "out" ? VarClass.Output : VarClass.Local;
                foreach (var name in s.Substring(sp, colon - sp).Split(','))
                    list.Add(new Variable { Name = name.Trim(), Class = cls, TypeName = s.Substring(colon + 1).Trim(), Initial = init });
            }
            return list;
        }

        public static LdProgram Program(string vars, params Rung[] rungs)
        {
            var p = new LdProgram { Variables = Vars(vars) };
            RungLayout.Build(p, rungs);
            return p;
        }
    }
}
