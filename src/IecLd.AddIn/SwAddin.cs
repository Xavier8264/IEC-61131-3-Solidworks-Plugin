// SOLIDWORKS add-in entry point (ISwAddin) with COM registration so it is listed in Tools > Add-Ins.
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SolidWorks.Interop.sldworks;
using Environment = System.Environment;
using SolidWorks.Interop.swpublished;

namespace IecLd.AddIn
{
    [ComVisible(true)]
    [Guid(AddinGuid)]
    [ProgId("IecLd.AddIn")]
    public class SwAddin : ISwAddin
    {
        public const string AddinGuid = "041FF4A8-D686-4B95-A3D7-30C3B985981E";
        const string Title = "IEC 61131-3 LD", Description = "Ladder Diagram editor and virtual commissioning (PLCopen TC6 XML)";

        ISldWorks app;
        ITaskpaneView pane;
        MainPanel panel;

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            try
            {
                app = (ISldWorks)ThisSW;
                app.SetAddinCallbackInfo2(0, this, Cookie);   // without this GetAddInObject returns null
                pane = app.CreateTaskpaneView2(IconPath(), Title);
                panel = (MainPanel)pane.AddControl(MainPanel.ProgId, "");
                panel.Init(app);
                return true;
            }
            catch (Exception e)
            {
                Log("[X] ConnectToSW failed: " + e);
                return false;
            }
        }

        public bool DisconnectFromSW()
        {
            try
            {
                panel?.Shutdown();
                pane?.DeleteView();
            }
            catch (Exception e) { Log("[X] DisconnectFromSW: " + e); }
            if (pane != null) Marshal.ReleaseComObject(pane);
            pane = null; panel = null; app = null;
            GC.Collect();
            return true;
        }

        /// <summary>Diagnostics entry used by tools/SwProbe (late bound over COM). Runs on the SOLIDWORKS UI thread.</summary>
        public string Diag(string command, string arg) => panel == null ? "[X] panel not created" : panel.Diag(command, arg);

        static string IconPath()
        {
            string path = Path.Combine(Path.GetTempPath(), "IecLd.AddIn.icon.bmp");
            try
            {
                using (var bmp = new Bitmap(16, 18))
                using (var g = Graphics.FromImage(bmp))
                using (var pen = new Pen(Color.Black, 2))
                {
                    g.Clear(Color.White);
                    g.DrawLine(pen, 1, 9, 5, 9); g.DrawLine(pen, 5, 4, 5, 14);       // --| |-- contact
                    g.DrawLine(pen, 10, 4, 10, 14); g.DrawLine(pen, 10, 9, 15, 9);
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Bmp);
                }
            }
            catch (Exception e) { Log("[!] icon: " + e.Message); }
            return path;
        }

        public static void Log(string line)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "IecLd.AddIn.log"), DateTime.Now.ToString("s") + " " + line + Environment.NewLine); }
            catch (IOException) { }
        }

        // regasm /codebase calls these. HKLM entry lists the add-in; HKCU entry loads it at startup.
        [ComRegisterFunction]
        public static void Register(Type t)
        {
            using (var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\SolidWorks\AddIns\{" + AddinGuid + "}"))
            {
                k.SetValue(null, 0, RegistryValueKind.DWord);
                k.SetValue("Description", Description);
                k.SetValue("Title", Title);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\SolidWorks\AddInsStartup\{" + AddinGuid + "}"))
                k.SetValue(null, 1, RegistryValueKind.DWord);
        }

        [ComUnregisterFunction]
        public static void Unregister(Type t)
        {
            Registry.LocalMachine.DeleteSubKey(@"SOFTWARE\SolidWorks\AddIns\{" + AddinGuid + "}", false);
            Registry.CurrentUser.DeleteSubKey(@"Software\SolidWorks\AddInsStartup\{" + AddinGuid + "}", false);
        }
    }
}
