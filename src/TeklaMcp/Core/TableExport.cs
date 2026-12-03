using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TeklaMcp.Tekla;

namespace TeklaMcp.Core
{
    /// <summary>Writes rows to CSV / XLSX / JSON inside the allowed export folder. Never overwrites an existing file.</summary>
    internal static class TableExport
    {
        public static readonly string[] Formats = { "csv", "xlsx", "json" };

        public const string OutputDirText = "Output folder, absolute path. Must be exportDir or a folder listed in allowedExportDirs (settings.json), or inside one of them; it is created if missing.";

        /// <summary>
        /// The folder to write into: exportDir when outputDir is not given, otherwise outputDir if it is (inside) exportDir or an allowed folder.
        /// Throws ArgumentException with a user-facing message.
        /// </summary>
        // shortcut: junctions inside an allowed folder are followed, resolve final paths if others can create links there
        public static string ResolveDir(Settings settings, string outputDir)
        {
            if (string.IsNullOrWhiteSpace(outputDir)) return settings.ExportDir;
            string full = AbsolutePath(outputDir) ?? throw new ArgumentException("output_dir must be an absolute path: " + outputDir);
            var allowed = new[] { settings.ExportDir }.Concat(settings.AllowedExportDirs ?? new string[0]).Select(AbsolutePath).Where(d => d != null).ToList();
            if (!allowed.Any(d => (full.TrimEnd('\\') + "\\").StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("output_dir is not allowed: " + full + ". Allowed folders (exportDir and allowedExportDirs in settings.json): " + string.Join("; ", allowed));
            return full;
        }

        /// <summary>Normalized "X:\..." or "\\server\..." path; null for relative, device (\\?\, \\.\) and invalid paths.</summary>
        private static string AbsolutePath(string path)
        {
            path = (path ?? "").Trim().Replace('/', '\\');
            bool drive = path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            bool unc = path.StartsWith(@"\\") && !path.StartsWith(@"\\?\") && !path.StartsWith(@"\\.\");
            if (!drive && !unc) return null;
            try { return Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return null; }
        }

        /// <summary>
        /// Resolves a bare file name inside exportDir. Rejects paths, traversal, bad characters and existing files.
        /// Returns the full path or throws ArgumentException with a user-facing message.
        /// </summary>
        public static string ResolvePath(string exportDir, string fileName, string format)
        {
            if (string.IsNullOrWhiteSpace(fileName)) throw new ArgumentException("file_name is empty.");
            if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || fileName.Contains("..") || fileName != Path.GetFileName(fileName))
                throw new ArgumentException("file_name must be a plain file name without folders: " + fileName);
            string ext = "." + format;
            if (!fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) fileName += ext;
            string root = Path.GetFullPath(exportDir);
            string full = Path.GetFullPath(Path.Combine(root, fileName));
            if (!full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("file_name resolves outside the export folder.");
            if (File.Exists(full)) throw new ArgumentException("File already exists (not overwritten): " + full);
            return full;
        }

        /// <summary>
        /// Resolves a NEW folder "name" inside exportDir for exports that write several files. Same name rules as ResolvePath;
        /// an existing folder is rejected (never overwritten).
        /// </summary>
        public static string ResolveFolder(string exportDir, string name)
        {
            ValidateName(name);
            string root = Path.GetFullPath(exportDir);
            string full = Path.GetFullPath(Path.Combine(root, name));
            if (!full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("name resolves outside the export folder.");
            if (Directory.Exists(full) || File.Exists(full)) throw new ArgumentException("Folder already exists (not overwritten): " + full);
            return full;
        }

        /// <summary>Text usable as a file name: characters Windows does not allow become "_".</summary>
        public static string SafeFileName(string s) => new string((s ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();

        /// <summary>Removes one trailing extension (e.g. ".ifc") and nothing else: "tower.v2" stays "tower.v2".</summary>
        public static string TrimExtension(string name, string extension)
        {
            name = (name ?? "").Trim();
            return name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - extension.Length) : name;
        }

        public static void ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name is empty.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("..") || name != Path.GetFileName(name))
                throw new ArgumentException("name must be a plain name without folders: " + name);
        }

        public static void Write(string path, string format, IList<string> columns, IList<JObject> rows, JObject meta)
        {
            if (!Formats.Contains(format)) throw new ArgumentException("Unknown format: " + format);
            byte[] content;   // built first: an error here must not leave a file that blocks a retry
            using (var buffer = new MemoryStream())
            {
                switch (format)
                {
                    case "csv": WriteCsv(buffer, columns, rows); break;
                    case "json": WriteJson(buffer, columns, rows, meta); break;
                    case "xlsx": WriteXlsx(buffer, columns, rows); break;
                }
                content = buffer.ToArray();
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // CreateNew: the server runs calls in parallel, so two calls can both pass the File.Exists check in ResolvePath.
            FileStream file;
            try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (File.Exists(path)) { throw new TeklaException("invalid_file", "File already exists (not overwritten): " + path); }
            try { using (file) file.Write(content, 0, content.Length); }
            catch { File.Delete(path); throw; }   // created by this call
        }

        private static void WriteCsv(Stream file, IList<string> columns, IList<JObject> rows)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", columns.Select(Csv)));
            foreach (var r in rows) sb.AppendLine(string.Join(",", columns.Select(c => Csv(Cell(r[c])))));
            // UTF-8 with BOM so Excel shows Thai text correctly.
            using (var w = new StreamWriter(file, new UTF8Encoding(true))) w.Write(sb.ToString());
        }

        internal static string Csv(string s)
        {
            s = s ?? "";
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        private static string Cell(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return "";
            if (t.Type == JTokenType.Float) return ((double)t).ToString("R", CultureInfo.InvariantCulture);
            if (t.Type == JTokenType.Object || t.Type == JTokenType.Array) return t.ToString(Formatting.None);
            return (string)t;
        }

        private static void WriteJson(Stream file, IList<string> columns, IList<JObject> rows, JObject meta)
        {
            var doc = new JObject { ["meta"] = meta ?? new JObject(), ["columns"] = new JArray(columns), ["rows"] = new JArray(rows) };
            using (var w = new StreamWriter(file, new UTF8Encoding(false))) w.Write(doc.ToString(Formatting.Indented));
        }

        private static void WriteXlsx(Stream file, IList<string> columns, IList<JObject> rows)
        {
            using (var wb = new ClosedXML.Excel.XLWorkbook())
            {
                var ws = wb.Worksheets.Add("Data");
                for (int c = 0; c < columns.Count; c++) ws.Cell(1, c + 1).Value = columns[c];
                for (int r = 0; r < rows.Count; r++)
                    for (int c = 0; c < columns.Count; c++)
                    {
                        var t = rows[r][columns[c]];
                        var cell = ws.Cell(r + 2, c + 1);
                        if (t == null || t.Type == JTokenType.Null) continue;
                        if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) cell.Value = (double)t;
                        else cell.Value = Cell(t);
                    }
                ws.Row(1).Style.Font.Bold = true;
                ws.SheetView.FreezeRows(1);
                wb.SaveAs(file);
            }
        }
    }
}
