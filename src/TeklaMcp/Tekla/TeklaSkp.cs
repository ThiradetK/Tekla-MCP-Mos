using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
            var m = _session.RequireModel();
            string folder = TeklaExport.NewFolder(a);
            string file = Path.Combine(folder, TableExport.TrimExtension((string)a["file_name"], ".skp") + ".skp");
            string exe = Path.Combine(AssemblyResolver.BinPath, SkpFile.Exe);
            if (!File.Exists(exe)) throw new TeklaException("not_available", "Tekla's SketchUp exporter was not found: " + exe);
            if (SkpFile.ExporterRunning()) throw new TeklaException("already_running", TeklaText.SkpRunning);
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
            // With "selected" the exporter skips the rebar of the selected parts (S16), so it is added to the selection.
            int bars = !rebar ? 0 : TeklaValidate.AddChildren(objs, selection, false, TeklaText.MaxSkpBars,
                "More than " + TeklaText.MaxSkpBars + " bars to export (all bars of each rebar set count); nothing was started. Export fewer parts (selection=true) or use rebar=false.");
            bool extended = selection && objs.Count != before.Count;
            var parts = objs.OfType<TSM.Part>().Select(Guid).Distinct().ToList();
            var barObjects = !rebar ? new List<string>() : objs.OfType<TSM.Reinforcement>()
                .Concat(objs.OfType<TSM.RebarSet>().SelectMany(s => TeklaQuery.Each(s.GetReinforcements()).OfType<TSM.Reinforcement>())).Select(Guid).Distinct().ToList();

            var planes = m.GetWorkPlaneHandler();
            var plane = planes.GetCurrentTransformationPlane();
            Directory.CreateDirectory(folder);
            var sw = Stopwatch.StartNew();
            string output;
            try
            {
                if (extended && !ui.Select(new ArrayList(objs))) throw new TeklaException("tekla_error", "Tekla refused to select the rebar for the export.");
                output = Run(exe, SkpFile.Arguments(file, selection, pours, rebar, bolts, surface, welds));
            }
            finally
            {
                if (extended) ui.Select(new ArrayList(before));
                planes.SetCurrentTransformationPlane(plane);   // the exporter restores it only when it ends normally
            }
            long elapsed = sw.ElapsedMilliseconds;
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new TeklaException("export_failed", "Tekla's SketchUp exporter did not create the file. See the Tekla session log. Exporter output: " + output.Trim());

            var check = Verify(file, parts, barObjects);
            return new JObject
            {
                ["folder"] = folder, ["skp_file"] = file, ["skp_size_bytes"] = new FileInfo(file).Length, ["elapsed_ms"] = elapsed,
                ["options"] = new JObject { ["selection"] = selection, ["rebar"] = rebar, ["bolts"] = bolts, ["welds"] = welds, ["surface_treatments"] = surface, ["pour_objects"] = pours },
                ["rebar_added_to_selection"] = extended ? objs.Count - before.Count : 0, ["bars"] = bars,
                ["ok"] = (bool)check["checked"] ? (bool)check["complete"] : (JToken)JValue.CreateNull(),
                ["verification"] = check
            };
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
            r["not_checked"] = "Shapes and positions; bolts, welds, surface treatments and pour objects; contents of selected assemblies and components.";
            return r;
        }

        private static string Guid(TSM.ModelObject o) => o.Identifier.GUID.ToString();
    }
}
