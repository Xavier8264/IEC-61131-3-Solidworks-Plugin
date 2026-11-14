// Differential / round-trip harness: writes cases, runs them in IecLd.Core and in the reference
// tool chain (Beremiz PLCGenerator -> MatIEC iec2c -> gcc, inside WSL) and compares every traced
// value scan by scan.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using IecLd.Core;

namespace IecLd.Tests
{
    public sealed class Case
    {
        public string Name;
        public LdProgram Program;
        public List<(TimeSpan Time, Dictionary<string, object> Inputs)> Scans = new List<(TimeSpan, Dictionary<string, object>)>();

        public IEnumerable<Variable> InputVars => Program.Variables.Where(v => v.Class == VarClass.Input);

        /// <summary>Everything observable: all variables plus every output pin of every FB instance.</summary>
        public List<(string Expr, IecType Type)> Trace()
        {
            var t = new List<(string, IecType)>();
            foreach (var v in Program.Variables)
                if (!v.IsFb) t.Add((v.Name, v.Type));
                else t.AddRange(FbLibrary.Types[v.TypeName].Outputs.Select(o => (v.Name + "." + o.Name, o.Type)));
            return t;
        }

        /// <summary>Fixed-step input script: "name=value" changes keyed by scan index.</summary>
        public Case Script(int scans, int stepMs, params (int Scan, string Set)[] changes)
        {
            var cur = InputVars.ToDictionary(v => v.Name, v => Literal.Default(v.Type));
            for (int i = 0; i < scans; i++)
            {
                foreach (var ch in changes.Where(c => c.Scan == i))
                    foreach (var kv in ch.Set.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=')))
                    {
                        var v = Program.FindVariable(kv[0]);
                        if (!Literal.TryParse(kv[1], v.Type, out var val)) throw new ArgumentException(ch.Set);
                        cur[v.Name] = val;
                    }
                Scans.Add((TimeSpan.FromMilliseconds((long)i * stepMs), new Dictionary<string, object>(cur)));
            }
            return this;
        }
    }

    public static class Reference
    {
        public static long Encode(object v)
        {
            switch (v)
            {
                case bool b: return b ? 1 : 0;
                case short s: return s;
                case int i: return i;
                case float f: return BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);
                default: return ((TimeSpan)v).Ticks * 100;      // ns
            }
        }

        /// <summary>Run the case in IecLd.Core; one row of encoded values per scan.</summary>
        public static List<long[]> RunEngine(Case c)
        {
            var e = new Engine(c.Program);
            var trace = c.Trace();
            var rows = new List<long[]>();
            foreach (var (time, inputs) in c.Scans)
            {
                foreach (var kv in inputs) e.Set(kv.Key, kv.Value);
                e.Scan(time);
                rows.Add(trace.Select(t =>
                {
                    int dot = t.Expr.IndexOf('.');
                    return Encode(dot < 0 ? e.Get(t.Expr) : e.GetFb(t.Expr.Substring(0, dot)).V[t.Expr.Substring(dot + 1)]);
                }).ToArray());
            }
            return rows;
        }

        public static void WriteCase(Case c, string dir)
        {
            string b = Path.Combine(dir, c.Name);
            Tc6Xml.Save(c.Program, b + ".xml");
            var ins = c.InputVars.ToList();
            var sb = new StringBuilder("time_ns" + string.Concat(ins.Select(v => "," + v.Name + ":" + v.Type)) + "\n");
            foreach (var (time, inputs) in c.Scans)
                sb.Append(time.Ticks * 100).Append(string.Concat(ins.Select(v => "," + Encode(inputs[v.Name])))).Append('\n');
            File.WriteAllText(b + ".in.csv", sb.ToString());
            File.WriteAllText(b + ".trace", string.Concat(c.Trace().Select(t => t.Expr + " " + t.Type + "\n")));
            var trace = c.Trace();
            File.WriteAllText(b + ".my.csv", string.Join(",", trace.Select(t => t.Expr)) + "\n"
                + string.Concat(RunEngine(c).Select(r => string.Join(",", r) + "\n")));
        }

        public static string ToWsl(string path)
        {
            path = Path.GetFullPath(path);
            return "/mnt/" + char.ToLowerInvariant(path[0]) + path.Substring(2).Replace('\\', '/');
        }

        /// <summary>Run tools/reference/ref_run.py over a case directory. Returns its console output.</summary>
        public static string RunReference(string dir)
        {
            string distro = Environment.GetEnvironmentVariable("IECLD_WSL_DISTRO") ?? "Ubuntu";
            string script = Path.Combine(TestPaths.Root, "tools", "reference", "ref_run.py");
            var psi = new ProcessStartInfo("wsl.exe", "-d " + distro + " -- python3 '" + ToWsl(script) + "' '" + ToWsl(dir) + "'")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return stdout + err.Result;
            }
        }

        /// <summary>Scan-by-scan comparison of <name>.my.csv against <name>.ref.csv. Empty = identical.</summary>
        public static List<string> Compare(string dir, string name)
        {
            var problems = new List<string>();
            string b = Path.Combine(dir, name);
            if (File.Exists(b + ".err")) { problems.Add("[X] " + name + ": reference failed: " + File.ReadAllText(b + ".err")); return problems; }
            if (!File.Exists(b + ".ref.csv")) { problems.Add("[X] " + name + ": no reference output"); return problems; }
            var mine = File.ReadAllLines(b + ".my.csv");
            var theirs = File.ReadAllLines(b + ".ref.csv");
            if (mine.Length != theirs.Length) problems.Add("[X] " + name + ": " + mine.Length + " rows vs reference " + theirs.Length);
            var cols = mine[0].Split(',');
            for (int i = 1; i < Math.Min(mine.Length, theirs.Length) && problems.Count < 5; i++)
            {
                if (mine[i] == theirs[i]) continue;
                string[] m = mine[i].Split(','), t = theirs[i].Split(',');
                for (int k = 0; k < cols.Length; k++)
                    if (k >= t.Length || m[k] != t[k])
                        problems.Add("[X] " + name + " scan " + (i - 1) + " " + cols[k] + ": engine=" + m[k] + " reference=" + (k < t.Length ? t[k] : "?"));
            }
            return problems;
        }

        static string NoStamp(string xml) => Regex.Replace(xml, "modificationDateTime=\"[^\"]*\"", "");

        /// <summary>Round trip: ours -> Beremiz -> export -> Beremiz -> export -> ours -> export. Empty = clean.</summary>
        public static List<string> CompareRoundTrip(string dir, string name)
        {
            var problems = new List<string>();
            string b = Path.Combine(dir, name);
            if (!File.Exists(b + ".rt.xml") || !File.Exists(b + ".rt2.xml")) { problems.Add("[X] " + name + ": Beremiz produced no export"); return problems; }
            string a = File.ReadAllText(b + ".xml"), rt = File.ReadAllText(b + ".rt.xml"), rt2 = File.ReadAllText(b + ".rt2.xml");
            if (Tc6Xml.ValidateXsd(rt).Count > 0) problems.Add("[X] " + name + ": Beremiz export violates the XSD");
            if (NoStamp(a) != NoStamp(rt)) problems.Add("[X] " + name + ": Beremiz export differs from our file");
            if (NoStamp(rt) != NoStamp(rt2)) problems.Add("[X] " + name + ": second Beremiz export differs from the first");
            if (Tc6Xml.Write(Tc6Xml.Read(rt2)) != rt2) problems.Add("[X] " + name + ": re-import + export of the Beremiz file is not byte-identical");
            return problems;
        }
    }
}
