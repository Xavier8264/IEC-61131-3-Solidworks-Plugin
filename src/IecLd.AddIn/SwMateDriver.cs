// Reads and writes mate dimensions of the active assembly. All calls must come from the
// SOLIDWORKS UI thread (the panel's WinForms timer guarantees that).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using IecLd.Core;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace IecLd.AddIn
{
    public sealed class SwMateDriver : IMateDriver
    {
        readonly ISldWorks app;
        IModelDoc2 doc;
        readonly Dictionary<string, (IDimension Dim, bool Angle)> mates =
            new Dictionary<string, (IDimension, bool)>(StringComparer.OrdinalIgnoreCase);

        public SwMateDriver(ISldWorks app) { this.app = app; }

        public IEnumerable<string> MateNames => mates.Keys.OrderBy(n => n);
        public bool IsAngle(string mate) => mates.TryGetValue(mate, out var m) && m.Angle;
        public int ComponentCount { get; private set; }
        public string Title { get; private set; }

        /// <summary>Bind to the active document. Returns null when OK, otherwise the reason it cannot be used.</summary>
        public string Attach()
        {
            mates.Clear(); doc = null; ComponentCount = 0; Title = null;
            try
            {
                var active = app.IActiveDoc2;
                if (active == null) return "[!] No document is open";
                if (active.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY) return "[!] Active document '" + active.GetTitle() + "' is not an assembly";
                doc = active; Title = doc.GetTitle();
                ComponentCount = ((IAssemblyDoc)doc).GetComponentCount(false);
                for (var f = (IFeature)doc.FirstFeature(); f != null; f = (IFeature)f.GetNextFeature())
                {
                    if (f.GetTypeName2() != "MateGroup") continue;
                    for (var m = (IFeature)f.GetFirstSubFeature(); m != null; m = (IFeature)m.GetNextSubFeature())
                    {
                        // Only mates that carry a driving dimension (distance, angle) can be moved.
                        if (!(m.GetFirstDisplayDimension() is IDisplayDimension dd)) continue;
                        var dim = (IDimension)dd.GetDimension2(0);
                        if (dim != null) mates[m.Name] = (dim, dd.Type2 == (int)swDimensionType_e.swAngularDimension);
                    }
                }
                return null;
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException)
            {
                doc = null; mates.Clear();
                return "[X] SOLIDWORKS API error while reading the assembly: " + e.Message;
            }
        }

        /// <summary>False once the bound assembly is closed or no longer the active document.</summary>
        public bool StillActive()
        {
            try { return doc != null && app.IActiveDoc2 is IModelDoc2 a && a.GetTitle() == Title; }
            catch (COMException) { return false; }
        }

        // SOLIDWORKS system units are metres and radians.
        static double Scale(bool angle) => angle ? 180.0 / Math.PI : 1000.0;

        public bool TryRead(string mate, out double value)
        {
            value = 0;
            if (mate == null || !mates.TryGetValue(mate, out var m)) return false;
            try
            {
                var v = m.Dim.GetSystemValue3((int)swInConfigurationOpts_e.swThisConfiguration, null) as double[];
                if (v == null || v.Length == 0) return false;
                value = v[0] * Scale(m.Angle);
                return true;
            }
            catch (COMException) { return false; }
        }

        public bool TryWrite(string mate, double value)
        {
            if (mate == null || !mates.TryGetValue(mate, out var m)) return false;
            try
            {
                return m.Dim.SetSystemValue3(value / Scale(m.Angle), (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration, null)
                    == (int)swSetValueReturnStatus_e.swSetValue_Successful;
            }
            catch (COMException) { return false; }
        }

        public void Commit()
        {
            // A mate dimension changes no part geometry, so only the mates are solved again: the call takes
            // 12 ms against 85 ms for EditRebuild3 on a 2-part assembly, and SOLIDWORKS repaints the view by
            // itself. Do not add GraphicsRedraw2 or WindowRedraw here: measured, either one costs as much as
            // the full rebuild. The full rebuild is the fallback when SOLIDWORKS refuses the mate update.
            try { if (doc != null && !doc.Extension.Rebuild((int)swRebuildOptions_e.swUpdateMates)) doc.EditRebuild3(); }
            catch (COMException e) { throw new LdException("[X] Mate update failed: " + e.Message); }
        }
    }

    /// <summary>Used when there is no assembly: the PLC runs, nothing moves.</summary>
    public sealed class NoMates : IMateDriver
    {
        public bool TryRead(string mate, out double value) { value = 0; return false; }
        public bool TryWrite(string mate, double value) => false;
        public void Commit() { }
    }
}
