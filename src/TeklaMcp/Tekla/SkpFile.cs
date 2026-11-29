using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace TeklaMcp.Tekla
{
    /// <summary>
    /// Tekla's ExportSketchUp.exe and its SKP files (spike S16, 2026-11-30). No Tekla API types. Reads a file back with the
    /// SketchUpAPI.dll of the local Tekla installation (not shipped); the file is only opened, never saved.
    /// </summary>
    internal static class SkpFile
    {
        public const string Exe = @"applications\Tekla\Model\ExportSketchUp.exe";
        private const string SdkFolder = @"plugins\referenceplugins\skp";
        private const string Dll = "SketchUpAPI.dll";

        public static bool ExporterRunning()
        {
            var found = Process.GetProcessesByName("ExportSketchUp");
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }

        /// <summary>
        /// The undocumented command line (exactly 10 arguments). The exporter DELETES an existing file at this path first, so the path must be new.
        /// Order: file, selected, reverse faces, parts, pour objects, rebar, bolts, surface treatments, welds, edges.
        /// </summary>
        public static string Arguments(string file, bool selected, bool pours, bool rebar, bool bolts, bool surfaceTreatments, bool welds) =>
            "\"" + file + "\" " + string.Join(" ", new[] { selected, false, true, pours, rebar, bolts, surfaceTreatments, welds, true }.Select(x => x ? "1" : "0"));

        /// <summary>Names of the component definitions in use that are not empty. Tekla names them with the object's GUID.</summary>
        public static HashSet<string> ObjectNames(string path, string teklaBin)
        {
            string dll = Path.Combine(teklaBin, SdkFolder, Dll);
            // LOAD_WITH_ALTERED_SEARCH_PATH: its own dependencies are in the same folder. The DllImports below then use this loaded module.
            if (LoadLibraryEx(dll, IntPtr.Zero, 0x8) == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot load " + dll);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            SUInitialize();
            try
            {
                IntPtr model = IntPtr.Zero, entities = IntPtr.Zero;
                Check(SUModelCreateFromFile(ref model, Encoding.UTF8.GetBytes(path + "\0")), "open file");
                try
                {
                    Check(SUModelGetEntities(model, ref entities), "read entities");
                    Walk(entities, names, new HashSet<IntPtr>());
                }
                finally { SUModelRelease(ref model); }
            }
            finally { SUTerminate(); }
            return names;
        }

        private static void Walk(IntPtr entities, HashSet<string> names, HashSet<IntPtr> seen)
        {
            foreach (var instance in Instances(entities))
            {
                IntPtr definition = IntPtr.Zero, inner = IntPtr.Zero;
                Check(SUComponentInstanceGetDefinition(instance, ref definition), "read component");
                if (!seen.Add(definition)) continue;
                Check(SUComponentDefinitionGetEntities(definition, ref inner), "read component entities");
                UIntPtr faces = UIntPtr.Zero, children = UIntPtr.Zero;
                Check(SUEntitiesGetNumFaces(inner, ref faces), "count faces");
                Check(SUEntitiesGetNumInstances(inner, ref children), "count components");
                if (faces != UIntPtr.Zero || children != UIntPtr.Zero) names.Add(Name(definition));
                Walk(inner, names, seen);
            }
        }

        private static IntPtr[] Instances(IntPtr entities)
        {
            UIntPtr n = UIntPtr.Zero, got = UIntPtr.Zero;
            Check(SUEntitiesGetNumInstances(entities, ref n), "count components");
            var list = new IntPtr[(int)n];
            if (list.Length > 0) Check(SUEntitiesGetInstances(entities, n, list, ref got), "list components");
            return list.Take((int)got).ToArray();
        }

        private static string Name(IntPtr definition)
        {
            IntPtr s = IntPtr.Zero;
            Check(SUStringCreate(ref s), "create string");
            try
            {
                UIntPtr n = UIntPtr.Zero, got = UIntPtr.Zero;
                Check(SUComponentDefinitionGetName(definition, ref s), "read name");
                Check(SUStringGetUTF8Length(s, ref n), "read name length");
                var b = new byte[(int)n + 1];
                Check(SUStringGetUTF8(s, (UIntPtr)b.Length, b, ref got), "read name text");
                return Encoding.UTF8.GetString(b, 0, (int)n);
            }
            finally { SUStringRelease(ref s); }
        }

        private static void Check(int result, string step)
        {
            if (result != 0) throw new InvalidDataException("SketchUp SDK: " + step + " failed (SUResult " + result + ").");
        }

        // SDK refs are structs with one pointer, passed as a plain pointer (x64).
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
        [DllImport(Dll)] private static extern void SUInitialize();
        [DllImport(Dll)] private static extern void SUTerminate();
        [DllImport(Dll)] private static extern int SUModelCreateFromFile(ref IntPtr model, byte[] utf8Path);
        [DllImport(Dll)] private static extern int SUModelRelease(ref IntPtr model);
        [DllImport(Dll)] private static extern int SUModelGetEntities(IntPtr model, ref IntPtr entities);
        [DllImport(Dll)] private static extern int SUEntitiesGetNumFaces(IntPtr entities, ref UIntPtr count);
        [DllImport(Dll)] private static extern int SUEntitiesGetNumInstances(IntPtr entities, ref UIntPtr count);
        [DllImport(Dll)] private static extern int SUEntitiesGetInstances(IntPtr entities, UIntPtr length, [Out] IntPtr[] instances, ref UIntPtr count);
        [DllImport(Dll)] private static extern int SUComponentInstanceGetDefinition(IntPtr instance, ref IntPtr definition);
        [DllImport(Dll)] private static extern int SUComponentDefinitionGetEntities(IntPtr definition, ref IntPtr entities);
        [DllImport(Dll)] private static extern int SUComponentDefinitionGetName(IntPtr definition, ref IntPtr name);
        [DllImport(Dll)] private static extern int SUStringCreate(ref IntPtr s);
        [DllImport(Dll)] private static extern int SUStringRelease(ref IntPtr s);
        [DllImport(Dll)] private static extern int SUStringGetUTF8Length(IntPtr s, ref UIntPtr length);
        [DllImport(Dll)] private static extern int SUStringGetUTF8(IntPtr s, UIntPtr length, byte[] text, ref UIntPtr copied);
    }
}
