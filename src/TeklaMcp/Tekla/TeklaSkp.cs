using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TSM = Tekla.Structures.Model;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Phase 16: SKP export with Tekla's own ExportSketchUp.exe (no public API; user decision 2026-11-30). It reports success even when
    /// objects are missing, so the file is read back and compared by GUID. Writes only into a new folder; the model is not changed.
    /// </summary>
    internal sealed class TeklaSkp
    {
        private readonly TeklaSession _session;
        public TeklaSkp(TeklaSession session) { _session = session; }

        /// <summary>args: folder (new), file_name, selection, rebar, bolts, welds, surface_treatments, pour_objects</summary>
        public JObject Export(JObject a)
        {
            // Each Claude app has its own server and worker, but all share one Tekla (selection, work plane).
            using (var mutex = new Mutex(false, @"Local\TeklaMcp.SkpExport"))
            {
                bool owned;
                try { owned = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; }   // that worker ended; its exporter process is checked below
                if (!owned) throw new TeklaException("already_running", TeklaText.SkpRunning);
                try { return ExportLocked(a); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private JObject ExportLocked(JObject a)
        {
            var m = _session.RequireModel();
            string folder = TeklaExport.NewFolder(a);
            string file = Path.Combine(folder, TableExport.TrimExtension((string)a["file_name"], ".skp") + ".skp");
            string exe = Path.Combine(AssemblyResolver.BinPath, SkpFile.Exe);
            if (!File.Exists(exe)) throw new TeklaException("not_available", "Tekla's SketchUp exporter was not found: " + exe);
            if (SkpFile.ExporterRunning()) throw new TeklaException("already_running", TeklaText.SkpOtherProcess);
            bool selection = (bool?)a["selection"] ?? false, rebar = (bool?)a["rebar"] ?? false, bolts = (bool?)a["bolts"] ?? true, welds = (bool?)a["welds"] ?? true,
                 surface = (bool?)a["surface_treatments"] ?? true, pours = (bool?)a["pour_objects"] ?? false;

            var ui = new TSM.UI.ModelObjectSelector();
            var before = TeklaQuery.Each(ui.GetSelectedObjects()).ToList();
            List<TSM.ModelObject> objs;
            if (selection)
            {
                if (before.Count == 0) throw new TeklaException("invalid_arguments", "Nothing is selected in Tekla.");
                objs = before.ToList();
            }
            else
            {
                var types = rebar ? new[] { typeof(TSM.Part), typeof(TSM.Reinforcement) } : new[] { typeof(TSM.Part) };
                objs = TeklaQuery.Each(m.GetModelObjectSelector().GetAllObjectsWithType(types)).ToList();
            }
            // The exporter writes the contents of selected assemblies (cast units) and components, so they are expected in the file.
            if (selection) AddContents(objs);
            int contents = objs.Count;
            // With "selected" the exporter skips the rebar of the exported parts (S16), also in assemblies, so it is added to the selection.
            int bars = !rebar ? 0 : TeklaValidate.AddChildren(objs, selection, false, TeklaText.MaxSkpBars,
                "More than " + TeklaText.MaxSkpBars + " bars to export (all bars of each rebar set count); nothing was started. Export fewer parts (selection=true) or use rebar=false.");
            bool extended = objs.Count != contents;
            var select = before.Concat(objs.Skip(contents)).ToList();
            var parts = objs.OfType<TSM.Part>().Select(Guid).Distinct().ToList();
            var barObjects = !rebar ? new List<string>() : objs.OfType<TSM.Reinforcement>()
                .Concat(objs.OfType<TSM.RebarSet>().SelectMany(s => TeklaQuery.Each(s.GetReinforcements()).OfType<TSM.Reinforcement>())).Select(Guid).Distinct().ToList();

            var planes = m.GetWorkPlaneHandler();
            var plane = planes.GetCurrentTransformationPlane();
            Directory.CreateDirectory(folder);
            var sw = Stopwatch.StartNew();
            string output = "";
            Exception error = null;
            try
            {
                if (extended && !ui.Select(new ArrayList(select))) throw new TeklaException("tekla_error", "Tekla refused to select the rebar for the export.");
                output = Run(exe, SkpFile.Arguments(file, selection, pours, rebar, bolts, surface, welds));
            }
            catch (Exception ex) { error = ex; }
            var problems = new List<string>();
            if (extended) Restore("selection", () => ui.Select(new ArrayList(before)), problems);
            Restore("work plane", () => planes.SetCurrentTransformationPlane(plane), problems);   // the exporter restores it only when it ends normally
            string note = problems.Count == 0 ? "" : " WARNING: " + string.Join(" ", problems);
            if (error != null)
            {
                if (problems.Count == 0) ExceptionDispatchInfo.Capture(error).Throw();
                throw new TeklaException((error as TeklaException)?.Code ?? "tekla_error", error.Message + note, error);
            }
            long elapsed = sw.ElapsedMilliseconds;
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new TeklaException("export_failed", "Tekla's SketchUp exporter did not create the file. See the Tekla session log. Exporter output: " + output.Trim() + note);

            var check = Verify(file, parts, barObjects);
            return new JObject
            {
                ["folder"] = folder, ["skp_file"] = file, ["skp_size_bytes"] = new FileInfo(file).Length, ["elapsed_ms"] = elapsed,
                ["options"] = new JObject { ["selection"] = selection, ["rebar"] = rebar, ["bolts"] = bolts, ["welds"] = welds, ["surface_treatments"] = surface, ["pour_objects"] = pours },
                ["rebar_added_to_selection"] = objs.Count - contents, ["bars"] = bars, ["restore_problems"] = new JArray(problems),
                ["ok"] = (bool)check["checked"] ? (bool)check["complete"] : (JToken)JValue.CreateNull(),
                ["verification"] = check
            };
        }

        /// <summary>Adds what the exporter writes for selected assemblies (main part, secondaries, subassemblies) and components (children).</summary>
        private static void AddContents(List<TSM.ModelObject> objs)
        {
            var seen = new HashSet<System.Guid>(objs.Select(o => o.Identifier.GUID));
            for (int i = 0; i < objs.Count; i++)   // the list grows: nested assemblies and components are read too
            {
                IEnumerable<TSM.ModelObject> inside =
                    objs[i] is TSM.Assembly asm ? new[] { asm.GetMainPart() }.Concat(asm.GetSecondaries().OfType<TSM.ModelObject>()).Concat(asm.GetSubAssemblies().OfType<TSM.ModelObject>())
                    : objs[i] is TSM.BaseComponent c ? TeklaQuery.Each(c.GetChildren())
                    : Enumerable.Empty<TSM.ModelObject>();
                foreach (var o in inside)
                    if ((o is TSM.Part || o is TSM.Assembly || o is TSM.BaseComponent || o is TSM.Reinforcement || o is TSM.RebarSet) && seen.Add(o.Identifier.GUID)) objs.Add(o);
            }
        }

        /// <summary>Runs one restore step; a failure is reported and does not stop the next step.</summary>
        internal static void Restore(string what, Func<bool> restore, List<string> problems)
        {
            string reason = null;
            try { if (!restore()) reason = "Tekla refused."; }
            catch (Exception ex) { Log.Error("SKP export: could not restore the " + what, ex); reason = ex.Message; }
            if (reason != null) problems.Add("The " + what + " could not be restored (" + reason + "). Check it in Tekla before you continue.");
        }

        /// <summary>Runs the exporter until it ends. Never kills it: its work plane restore would be skipped.</summary>
        private static string Run(string exe, string arguments)
        {
            var psi = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe),   // one DllImport path is relative
                RedirectStandardOutput = true, RedirectStandardError = true   // must not write to the worker's own stdout
            };
            using (var p = Process.Start(psi))
            {
                var error = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return output + error.Result;
            }
        }

        private static JObject Verify(string file, List<string> parts, List<string> barObjects)
        {
            var r = new JObject { ["checked"] = false };
            try
            {
                var names = SkpFile.ObjectNames(file, AssemblyResolver.BinPath);
                var missingParts = parts.Where(g => !names.Contains(g)).ToList();
                var missingBars = barObjects.Where(g => !names.Contains(g)).ToList();
                r["checked"] = true;
                r["complete"] = missingParts.Count + missingBars.Count == 0;
                r["parts_expected"] = parts.Count; r["parts_missing"] = missingParts.Count;
                r["rebar_objects_expected"] = barObjects.Count; r["rebar_objects_missing"] = missingBars.Count;
                r["missing_guids"] = new JArray(missingParts.Concat(missingBars).Take(20));
            }
            catch (Exception ex) { Log.Error("SKP read-back failed", ex); r["reason"] = ex.Message; }
            r["not_checked"] = "Shapes and positions; bolts, welds, surface treatments and pour objects.";
            return r;
        }

        private static string Guid(TSM.ModelObject o) => o.Identifier.GUID.ToString();
    }
}
