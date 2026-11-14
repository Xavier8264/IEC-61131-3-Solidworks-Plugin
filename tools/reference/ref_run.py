#!/usr/bin/env python3
# Reference runner for the IecLd differential and round-trip tests. Runs inside WSL/Linux.
#
#   python3 ref_run.py <case_dir> [--beremiz DIR] [--matiec DIR]
#
# For every <name>.xml in <case_dir>:
#   1. Beremiz (headless, fake_wx) loads the TC6 file and saves it      -> <name>.rt.xml
#   2. Beremiz loads <name>.rt.xml and saves it again                   -> <name>.rt2.xml
#   3. Beremiz PLCGenerator converts LD to ST                           -> <name>.st
#   4. If <name>.in.csv exists: MatIEC iec2c + gcc build a native PLC, the input rows are
#      applied scan by scan and the traced variables are written        -> <name>.ref.csv
# Failures are written to <name>.err (and reported on stdout as [X]).
#
# <name>.in.csv : header "time_ns,VAR:TYPE,..." then one row per scan (all cells integers:
#                 BOOL 0/1, INT/DINT decimal, REAL = IEEE-754 bits as unsigned, TIME = ns)
# <name>.trace  : one "EXPR TYPE" per line (EXPR = variable or FBINSTANCE.PIN)
import os
import subprocess
import sys
import tempfile
from multiprocessing import Pool

ARGS = sys.argv[1:]


def opt(name, default):
    return ARGS[ARGS.index(name) + 1] if name in ARGS else os.path.expanduser(default)


BEREMIZ = opt("--beremiz", "~/iecref/beremiz")
MATIEC = opt("--matiec", "~/iecref/matiec")


def c_set(var, typ):
    v = "P.%s.value" % var.upper()
    if typ == "BOOL":
        return "%s = (v != 0);" % v
    if typ == "REAL":
        return "{ unsigned int u = (unsigned int)v; float f; memcpy(&f, &u, 4); %s = f; }" % v
    if typ == "TIME":
        return "%s.tv_sec = v / 1000000000LL; %s.tv_nsec = v %% 1000000000LL;" % (v, v)
    return "%s = v;" % v


def c_get(expr, typ):
    v = "P.%s.value" % expr.upper()
    if typ == "REAL":
        return "bits(%s)" % v
    if typ == "TIME":
        return "((long long)%s.tv_sec * 1000000000LL + %s.tv_nsec)" % (v, v)
    return "(long long)%s" % v


MAIN_C = r"""
#include <stdio.h>
#include <string.h>
#include "iec_std_lib.h"
#include "accessor.h"
#include "POUS.h"
TIME __CURRENT_TIME;
BOOL __DEBUG = 0;
extern %(pou)s_data__ RESOURCE1__INSTANCE0;
#define P RESOURCE1__INSTANCE0
void config_init__(void);
void config_run__(unsigned long tick);
static long long bits(float f) { unsigned int u; memcpy(&u, &f, 4); return (long long)u; }
int main(void) {
  unsigned long tick = 0; long long t, v;
  config_init__();
  while (scanf("%%lld", &t) == 1) {
    __CURRENT_TIME.tv_sec = t / 1000000000LL; __CURRENT_TIME.tv_nsec = t %% 1000000000LL;
%(sets)s
    config_run__(tick++);
    printf("%(fmt)s\n"%(gets)s);
  }
  return 0;
}
"""


def run(cmd, cwd=None, stdin=None):
    r = subprocess.run(cmd, cwd=cwd, stdin=stdin, capture_output=True, text=True)
    if r.returncode != 0:
        raise RuntimeError("%s failed:\n%s\n%s" % (cmd[0], r.stdout[-3000:], r.stderr[-3000:]))
    return r.stdout


_ctrl = None


def beremiz():
    global _ctrl
    if _ctrl is None:
        sys.path.insert(0, BEREMIZ)
        import fake_wx  # noqa: F401  (headless stand-in for wx, shipped with Beremiz)
        from PLCControler import PLCControler
        _ctrl = PLCControler
    return _ctrl()


def do_case(xml):
    base = xml[:-4]
    err = base + ".err"
    if os.path.exists(err):
        os.rename(err, err + ".old")
    try:
        c = beremiz()
        e = c.OpenXMLFile(xml)
        if e:
            raise RuntimeError("Beremiz load: %s" % e)
        c.SaveXMLFile(base + ".rt.xml")
        c2 = beremiz()
        e = c2.OpenXMLFile(base + ".rt.xml")
        if e:
            raise RuntimeError("Beremiz re-load: %s" % e)
        c2.SaveXMLFile(base + ".rt2.xml")
        _, errors, warnings = c.GenerateProgram(base + ".st")
        if errors:
            raise RuntimeError("Beremiz generate: %s" % errors)
        if not os.path.exists(base + ".in.csv"):
            return "[OK] %s (round trip only)" % os.path.basename(xml)
        with open(base + ".in.csv") as f:
            header = f.readline().strip().split(",")
            rows = f.read()
        inputs = [h.split(":") for h in header[1:]]
        with open(base + ".trace") as f:
            trace = [ln.split() for ln in f if ln.strip()]
        pou = [ln.split()[1] for ln in open(base + ".st") if ln.startswith("PROGRAM ")][0].upper()
        work = os.path.join(tempfile.gettempdir(), "iecld_ref", os.path.basename(base))   # reused, files overwritten
        os.makedirs(work, exist_ok=True)
        run([os.path.join(MATIEC, "iec2c"), "-I", os.path.join(MATIEC, "lib"), "-T", work, base + ".st"])
        sets = "\n".join('    if (scanf(",%%lld", &v) != 1) return 2; %s' % c_set(n, t) for n, t in inputs)
        gets = "".join(",\n      %s" % c_get(n, t) for n, t in trace)
        with open(os.path.join(work, "main.c"), "w") as f:
            f.write(MAIN_C % {"pou": pou, "sets": sets, "fmt": ",".join(["%lld"] * len(trace)), "gets": gets})
        run(["gcc", "-O0", "-w", "-I", os.path.join(MATIEC, "lib", "C"), "-o", "plc", "main.c", "config.c", "resource1.c"], cwd=work)
        out = subprocess.run([os.path.join(work, "plc")], input=rows, capture_output=True, text=True)
        if out.returncode != 0:
            raise RuntimeError("plc exited with %d" % out.returncode)
        with open(base + ".ref.csv", "w") as f:
            f.write(",".join(n for n, _ in trace) + "\n" + out.stdout)
        return "[OK] %s" % os.path.basename(xml)
    except Exception as ex:  # report and continue with the other cases
        with open(err, "w") as f:
            f.write(str(ex))
        return "[X] %s: %s" % (os.path.basename(xml), str(ex).splitlines()[0])


if __name__ == "__main__":
    case_dir = ARGS[0]
    names = [n for n in os.listdir(case_dir)
             if n.endswith(".xml") and not n.endswith(".rt.xml") and not n.endswith(".rt2.xml")]
    listed = os.path.join(case_dir, "cases.txt")  # written by the test fixture: run only the current corpus
    if os.path.exists(listed):
        with open(listed) as f:
            names = [line.strip() + ".xml" for line in f if line.strip()]
    cases = sorted(os.path.join(case_dir, n) for n in names)
    with Pool(min(8, os.cpu_count() or 2)) as pool:
        results = pool.map(do_case, cases)
    print("\n".join(results))
    bad = sum(r.startswith("[X]") for r in results)
    print("%d case(s), %d failed" % (len(results), bad))
    sys.exit(1 if bad else 0)
