// Verifies the add-in against a running SOLIDWORKS session without clicking.
//   SwProbe load <IecLd.AddIn.dll>       load the add-in into the running session (in-process)
//   SwProbe unload <IecLd.AddIn.dll>
//   SwProbe diag <command> [arg]         call the loaded add-in: ping, mates, write, open, set, scan, run, stop, status, log, jam
//   SwProbe host [--nosw] <cmd> <arg>... run the same panel out-of-process in a plain window and feed it commands.
//                                        Extra host commands: shot <png>, tab <index>, wait <ms>, show (stay open)
using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using IecLd.AddIn;
using SolidWorks.Interop.sldworks;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ISldWorks sw = null;
        bool nosw = args.Contains("--nosw") || args.FirstOrDefault() == "demo";
        args = args.Where(a => a != "--nosw").ToArray();
        string[] needArg = { "load", "unload", "diag", "demo", "opendoc" };
        if (args.Length == 0 || args.Length < 2 && needArg.Contains(args[0]))
        {
            Console.WriteLine("Usage:\n  SwProbe load|unload <IecLd.AddIn.dll>\n  SwProbe diag <command> [arg]\n  SwProbe host [--nosw] <command> <arg> ...\n"
                + "  SwProbe opendoc <file> | closedocs | xforms | exit\n  SwProbe demo <file.xml>\n"
                + "Commands: ping, mates, write Mate=value, open <xml>, set Var=1,Var2=0, scan <n>, run, stop, status, log, jam Mate=1|0,\n"
                + "          edit, select, var, kind, save <xml>, tab <index>; host only: shot <png>, wait <ms>, show");
            return 2;
        }
        if (!nosw)
            try { sw = (ISldWorks)Marshal.GetActiveObject("SldWorks.Application"); }
            catch (COMException e) { Console.WriteLine("[X] No running SOLIDWORKS session: " + e.Message); return 2; }
        switch (args[0])
        {
            case "load": Console.WriteLine("LoadAddIn -> " + sw.LoadAddIn(args[1]) + " (0 = success, 2 = already loaded)"); return 0;
            case "unload": Console.WriteLine("UnloadAddIn -> " + sw.UnloadAddIn(args[1])); return 0;
            case "diag":
                dynamic addin = sw.GetAddInObject("{" + SwAddin.AddinGuid + "}") ?? sw.GetAddInObject("IecLd.AddIn") ?? sw.GetAddInObject(SwAddin.AddinGuid);
                if (addin == null) { Console.WriteLine("[X] add-in is not loaded"); return 1; }
                string result = addin.Diag(args[1], args.Length > 2 ? args[2] : "");
                Console.WriteLine(result);
                return result.Contains("[X]") ? 1 : 0;
            case "demo":        // write the demo program for tests\assets\cell.SLDASM plus its I/O map
            {
                var p = IecLd.Core.Ld.Program("in Go,AtEnd: BOOL; out Extend,Done,Swing: BOOL",
                    IecLd.Core.Ld.Rung(IecLd.Core.Ld.NO("Go"), IecLd.Core.Ld.Coil("Extend")),
                    IecLd.Core.Ld.Rung(IecLd.Core.Ld.NO("AtEnd"), IecLd.Core.Ld.Set("Done")),
                    IecLd.Core.Ld.Rung(IecLd.Core.Ld.NO("Done"), IecLd.Core.Ld.Coil("Swing")));
                var cfg = new IecLd.Core.MotionConfig();
                cfg.Outputs.Add(new IecLd.Core.OutputMapping { Variable = "Extend", Mate = "Distance1", Kind = IecLd.Core.ActuatorKind.Cylinder, Off = 20, On = 100, Rate = 0.4 });
                cfg.Outputs.Add(new IecLd.Core.OutputMapping { Variable = "Swing", Mate = "Angle1", Kind = IecLd.Core.ActuatorKind.Servo, Off = 30, On = 90, Rate = 90 });
                cfg.Sensors.Add(new IecLd.Core.SensorMapping { Variable = "AtEnd", Mate = "Distance1", Threshold = 100 });
                IecLd.Core.Tc6Xml.Save(p, args[1]);
                cfg.Save(IecLd.Core.MotionConfig.PathFor(args[1]));
                Console.WriteLine("[OK] wrote " + args[1]);
                return 0;
            }
            case "opendoc":     // open a part/assembly silently and make it the active document
            {
                int err = 0, warn = 0;
                bool asm = args[1].EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase);
                var d = sw.OpenDoc6(args[1], asm ? 2 : 1, 1 /* silent */, "", ref err, ref warn);
                if (d != null) sw.ActivateDoc3(d.GetTitle(), false, 0, ref err);
                Console.WriteLine(d == null ? "[X] open failed, error " + err : "[OK] active: " + d.GetTitle());
                return d == null ? 1 : 0;
            }
            case "xforms":      // component origins in mm and total rotation angle in deg: proves the geometry moved, not just the dimension
            {
                foreach (object o in (object[])((IAssemblyDoc)sw.IActiveDoc2).GetComponents(true))
                {
                    var c = (IComponent2)o;
                    var t = (double[])c.Transform2.ArrayData;
                    Console.WriteLine(c.Name2 + " origin " + string.Join(" ", t.Skip(9).Take(3).Select(v => (v * 1000).ToString("0.###")))
                        + " rot " + (Math.Acos(Math.Max(-1, Math.Min(1, (t[0] + t[4] + t[8] - 1) / 2))) * 180 / Math.PI).ToString("0.###"));
                }
                return 0;
            }
            case "closedocs": sw.CloseAllDocuments(true); Console.WriteLine("[OK] all documents closed"); return 0;
            case "exit": sw.ExitApp(); Console.WriteLine("[OK] ExitApp sent"); return 0;
            case "host": return Host(sw, args.Skip(1).ToArray());
            default: Console.WriteLine("[X] unknown command '" + args[0] + "'; run SwProbe without arguments for usage"); return 2;
        }
    }

    static int Host(ISldWorks sw, string[] cmds)
    {
        int rc = 0;
        var panel = new MainPanel { Dock = DockStyle.Fill };
        var form = new Form { Text = "IecLd panel host", Size = new Size(760, 820), StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) };
        form.Controls.Add(panel);
        form.Show();
        if (sw != null) panel.Init(sw);
        for (int i = 0; i < cmds.Length; i++)
        {
            string cmd = cmds[i], arg = i + 1 < cmds.Length ? cmds[i + 1] : "";
            if (cmd == "show") { Application.Run(form); return rc; }
            i++;
            Application.DoEvents();
            if (cmd == "wait")
            {
                var until = DateTime.Now.AddMilliseconds(int.Parse(arg));
                while (DateTime.Now < until) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
                continue;
            }
            if (cmd == "shot")
            {
                using (var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
                {
                    panel.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                    bmp.Save(arg, System.Drawing.Imaging.ImageFormat.Png);
                }
                Console.WriteLine("[OK] screenshot " + arg);
                continue;
            }
            string result = panel.Diag(cmd, arg);
            Console.WriteLine("> " + cmd + " " + arg + "\n" + result);
            if (result.Contains("[X]")) rc = 1;
        }
        form.Close();
        return rc;
    }
}
