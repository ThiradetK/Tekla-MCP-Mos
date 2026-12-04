using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using TeklaMcp.Tekla;

namespace TeklaMcp.Core
{
    /// <summary>
    /// Thai rebar grades SD40 / SR24 for Tekla's SE_Asia rebar catalog (templates\catalog\rebar_th_sd40_sr24.inp, copied from the user's
    /// catalog, 2026-12-04). "--rebar-grades check|add [file]": add appends only the rows whose grade + size + usage the file does not have,
    /// after a backup next to the file. Stock SE_Asia files belong to SYSTEM (Users: read only), so add needs administrator rights there.
    /// Tekla uses the first rebar_database.inp in model folder, XS_PROJECT, XS_FIRM, XS_PROFDB: models with their own file do not see these rows.
    /// </summary>
    internal static class RebarGrades
    {
        public const string Switch = "--rebar-grades";
        public const int Missing = 3;   // check: rows missing (installer then runs add as administrator)

        public static string DataFile(string exe) => Path.Combine(Path.GetDirectoryName(exe), "templates", "catalog", "rebar_th_sd40_sr24.inp");

        /// <summary>SE_Asia catalog: HKLM ...\2026.0\setup EnvDir + TSVersionDir + Environments\SE_Asia\General\profil (XS_PROFDB of env_South-East_Asia.ini).</summary>
        public static string DefaultCatalog()
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = hklm.OpenSubKey(AssemblyResolver.RegistryKey))
            {
                string env = key?.GetValue("EnvDir") as string, ver = key?.GetValue("TSVersionDir") as string;
                if (string.IsNullOrEmpty(env) || string.IsNullOrEmpty(ver)) throw new InvalidOperationException("Tekla Structures 2026 not found (EnvDir/TSVersionDir in HKLM\\" + AssemblyResolver.RegistryKey + ").");
                return Path.Combine(env, ver, "Environments", "SE_Asia", "General", "profil", "rebar_database.inp");
            }
        }

        /// <summary>Fields of a data row (code grade size usage ...); null for comments and blank lines.</summary>
        internal static string[] Fields(string line)
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith("/*") || t.StartsWith("//")) return null;
            var f = t.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            return f.Length >= 4 ? f : null;
        }

        private static string Key(string[] f) => (f[1] + "|" + f[2] + "|" + f[3]).ToUpperInvariant();

        /// <summary>Our rows the catalog lacks (by grade + size + usage), and our rows the catalog has with other values (kept as they are).</summary>
        internal static (List<string> missing, List<string> different) Compare(IEnumerable<string> catalog, IEnumerable<string> ours)
        {
            var have = new Dictionary<string, string[]>();
            foreach (var f in catalog.Select(Fields).Where(f => f != null)) if (!have.ContainsKey(Key(f))) have[Key(f)] = f;
            var missing = new List<string>(); var different = new List<string>();
            foreach (var line in ours)
            {
                var f = Fields(line);
                if (f == null) continue;
                if (!have.TryGetValue(Key(f), out var h)) missing.Add(line);
                else if (!h.Skip(1).SequenceEqual(f.Skip(1), StringComparer.OrdinalIgnoreCase)) different.Add(line);
            }
            return (missing, different);
        }

        /// <summary>Text to append: a newline if the file does not end with one, our comment lines, the rows; in the file's newline style.</summary>
        internal static string Addition(string catalogText, IEnumerable<string> comments, IList<string> rows)
        {
            string nl = catalogText.Contains("\r\n") || catalogText.Length == 0 ? "\r\n" : "\n";
            var sb = new StringBuilder();
            if (catalogText.Length > 0 && !catalogText.EndsWith("\n")) sb.Append(nl);
            sb.Append(nl);
            foreach (var c in comments) sb.Append(c).Append(nl);
            foreach (var r in rows) sb.Append(r).Append(nl);
            return sb.ToString();
        }

        // Latin-1 maps every byte to one char and back, so the file's other bytes are never changed
        private static readonly Encoding Bytes = Encoding.GetEncoding(28591);

        public static int Run(string[] args, string exe, TextWriter o)
        {
            string cmd = args.Length > 1 ? args[1].ToLowerInvariant() : null;
            if ((cmd != "check" && cmd != "add") || args.Length > 3)
            {
                o.WriteLine("  TeklaMcp.exe " + Switch + " check|add [rebar_database.inp]  Thai grades SD40 / SR24 in Tekla's SE_Asia rebar catalog (add: administrator)");
                return 2;
            }
            string path = args.Length == 3 ? Path.GetFullPath(args[2]) : DefaultCatalog();
            if (!File.Exists(path)) { o.WriteLine("Rebar catalog not found: " + path); return 1; }
            var ours = File.ReadAllLines(DataFile(exe), Bytes);
            string text = File.ReadAllText(path, Bytes);
            var (missing, different) = Compare(text.Split('\n').Select(l => l.TrimEnd('\r')), ours);
            int total = ours.Count(l => Fields(l) != null);
            foreach (var d in different) o.WriteLine("Kept as it is (the catalog has this grade/size/usage with other values): " + d.Trim());
            if (missing.Count == 0) { o.WriteLine("SD40 / SR24: all " + total + " rows are in " + path + "."); return 0; }
            if (cmd == "check") { o.WriteLine("SD40 / SR24: " + missing.Count + " of " + total + " rows missing in " + path + "."); return Missing; }

            string backup = path + ".TeklaMcp-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var comments = new[] { "/* ---- added by TeklaMcp " + Mcp.Protocol.ServerVersion + " " + Switch + " add, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ", backup " + Path.GetFileName(backup) + " ---- */" }
                .Concat(ours.Where(l => Fields(l) == null && l.Trim().Length > 0));
            var b = Bytes.GetBytes(Addition(text, comments, missing));
            // opened first: without write access (stock file, no administrator rights) nothing is written, not even the backup
            FileStream fs;
            try { fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read); }
            catch (UnauthorizedAccessException) { o.WriteLine("No write access to " + path + " (nothing changed). Run this command in a terminal opened as administrator."); return 1; }
            using (fs)
            {
                var old = Bytes.GetBytes(text);
                using (var bk = new FileStream(backup, FileMode.CreateNew)) bk.Write(old, 0, old.Length);
                fs.Write(b, 0, b.Length);
            }
            // read back
            var left = Compare(File.ReadAllLines(path, Bytes), ours).missing.Count;
            Log.Info("rebar grades: added " + missing.Count + " row(s) to " + path + ", backup " + backup + ", missing after " + left);
            if (left > 0) { o.WriteLine("ERROR: " + left + " row(s) still missing after writing " + path + ". Backup: " + backup); return 1; }
            o.WriteLine("SD40 / SR24: added " + missing.Count + " row(s) to " + path + ". Backup: " + backup);
            o.WriteLine("Restart Tekla Structures to load the catalog. Models with their own rebar_database.inp (model folder, XS_PROJECT, XS_FIRM) do not use this file.");
            return 0;
        }
    }
}
