// IEC 61131-3 literal parsing for BOOL, INT, DINT, REAL, TIME.
// Lexical forms follow MatIEC stage1_2/iec_flex.ll (see SOURCES.md, L-1..L-5).
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace IecLd.Core
{
    public static class Literal
    {
        static readonly Regex IntRx = new Regex(@"^[+-]?\d+(_\d+)*$");
        static readonly Regex BasedRx = new Regex(@"^(2|8|16)#([0-9A-Fa-f]+(_[0-9A-Fa-f]+)*)$");
        static readonly Regex RealRx = new Regex(@"^[+-]?\d+(_\d+)*\.\d+(_\d+)*([Ee][+-]?\d+)?$");
        static readonly Regex TimeRx = new Regex(@"^(T|TIME)#(-)?((\d+(_\d+)*(\.\d+)?(d|h|ms|us|ns|m|s)_?)+)$", RegexOptions.IgnoreCase);
        static readonly Regex TimePartRx = new Regex(@"(\d+(?:_\d+)*(?:\.\d+)?)(d|h|ms|us|ns|m|s)", RegexOptions.IgnoreCase);

        public static object Default(IecType t)
        {
            switch (t)
            {
                case IecType.BOOL: return false;
                case IecType.INT: return (short)0;
                case IecType.DINT: return 0;
                case IecType.REAL: return 0f;
                default: return TimeSpan.Zero;
            }
        }

        public static bool TryParse(string text, IecType type, out object value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            // Typed literal prefix (INT#5, BOOL#TRUE, REAL#1.0). TIME keeps its mandatory T#/TIME# prefix.
            int hash = s.IndexOf('#');
            if (hash > 0 && type != IecType.TIME && Enum.TryParse(s.Substring(0, hash), true, out IecType prefix)
                && !char.IsDigit(s[0]))
            {
                if (prefix != type) return false;
                s = s.Substring(hash + 1);
            }
            switch (type)
            {
                case IecType.BOOL:
                    if (s.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || s == "1") { value = true; return true; }
                    if (s.Equals("FALSE", StringComparison.OrdinalIgnoreCase) || s == "0") { value = false; return true; }
                    return false;
                case IecType.INT:
                case IecType.DINT:
                    if (!TryParseInteger(s, out long n)) return false;
                    if (type == IecType.INT) { if (n < short.MinValue || n > short.MaxValue) return false; value = (short)n; }
                    else { if (n < int.MinValue || n > int.MaxValue) return false; value = (int)n; }
                    return true;
                case IecType.REAL:
                    // [!] UNVERIFIED: integer literals are not accepted for REAL (strict reading; see SOURCES.md L-3).
                    if (!RealRx.IsMatch(s)) return false;
                    value = float.Parse(s.Replace("_", ""), CultureInfo.InvariantCulture);
                    return !float.IsInfinity((float)value);
                default:
                    return TryParseTime(s, out value);
            }
        }

        static bool TryParseInteger(string s, out long n)
        {
            n = 0;
            try
            {
                if (IntRx.IsMatch(s)) { n = long.Parse(s.Replace("_", ""), CultureInfo.InvariantCulture); return true; }
                var m = BasedRx.Match(s);
                if (!m.Success) return false;
                n = Convert.ToInt64(m.Groups[2].Value.Replace("_", ""), int.Parse(m.Groups[1].Value));
                return true;
            }
            catch (Exception e) when (e is FormatException || e is OverflowException) { return false; }
        }

        static bool TryParseTime(string s, out object value)
        {
            value = null;
            var m = TimeRx.Match(s);
            if (!m.Success) return false;
            decimal ticks = 0;      // 1 tick = 100 ns
            foreach (Match p in TimePartRx.Matches(m.Groups[3].Value))
            {
                decimal q = decimal.Parse(p.Groups[1].Value.Replace("_", ""), CultureInfo.InvariantCulture);
                switch (p.Groups[2].Value.ToLowerInvariant())
                {
                    case "d": ticks += q * TimeSpan.TicksPerDay; break;
                    case "h": ticks += q * TimeSpan.TicksPerHour; break;
                    case "m": ticks += q * TimeSpan.TicksPerMinute; break;
                    case "s": ticks += q * TimeSpan.TicksPerSecond; break;
                    case "ms": ticks += q * TimeSpan.TicksPerMillisecond; break;
                    case "us": ticks += q * 10; break;          // [!] UNVERIFIED unit (Ed.3+), see SOURCES.md L-5
                    default: ticks += q / 100; break;           // ns, [!] UNVERIFIED, 100 ns resolution
                }
            }
            if (m.Groups[2].Success) ticks = -ticks;
            if (ticks != decimal.Truncate(ticks) || Math.Abs(ticks) > long.MaxValue / 2) return false;
            value = new TimeSpan((long)ticks);
            return true;
        }

        public static string Format(object v)
        {
            switch (v)
            {
                case bool b: return b ? "TRUE" : "FALSE";
                case float f: return f.ToString("R", CultureInfo.InvariantCulture);
                case TimeSpan t: return "T#" + (t.Ticks / 10000.0).ToString("0.####", CultureInfo.InvariantCulture) + "ms";
                default: return Convert.ToString(v, CultureInfo.InvariantCulture);
            }
        }
    }
}
