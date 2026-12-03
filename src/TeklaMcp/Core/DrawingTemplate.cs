using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace TeklaMcp.Core
{
    /// <summary>
    /// Drawing templates shipped next to the exe in templates\drawing\&lt;name&gt;\{attributes,templates}\ (Phase 17, T1/T2).
    /// Deploying copies them into the same folders of the open model and never overwrites a file.
    /// </summary>
    internal static class DrawingTemplate
    {
        public static readonly string[] Folders = { "attributes", "templates" };

        public static string Root => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "templates", "drawing");

        public static List<string> Available(string root) =>
            Directory.Exists(root) ? Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList() : new List<string>();

        /// <summary>Template folder for a name (letters, digits, _ and - only, so it cannot leave the root).</summary>
        public static string Folder(string root, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || !Regex.IsMatch(name, "^[A-Za-z0-9_-]+$"))
                throw new ArgumentException("template must be a template name (letters, digits, _ and -). Available: " + string.Join(", ", Available(root)) + ".");
            string dir = Path.Combine(root, name);
            if (!Directory.Exists(dir)) throw new ArgumentException("Template '" + name + "' not found. Available: " + string.Join(", ", Available(root)) + ".");
            return dir;
        }

        public sealed class Item
        {
            public string Path;      // relative, e.g. attributes\step_1.vi
            public string Action;    // copy | skip_same | skip_different
            public long Bytes;
        }

        /// <summary>What a deploy would do: copy files the model lacks; skip the others (same content or different).</summary>
        public static List<Item> Plan(string templateDir, string modelDir)
        {
            var items = new List<Item>();
            foreach (var folder in Folders)
            {
                string src = Path.Combine(templateDir, folder);
                if (!Directory.Exists(src)) continue;
                foreach (var f in Directory.GetFiles(src).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string rel = Path.Combine(folder, Path.GetFileName(f));
                    string dst = Path.Combine(modelDir, rel);
                    string action = !File.Exists(dst) ? "copy" : Same(f, dst) ? "skip_same" : "skip_different";
                    items.Add(new Item { Path = rel, Action = action, Bytes = new FileInfo(f).Length });
                }
            }
            return items;
        }

        /// <summary>Copies the "copy" items. A file that appeared meanwhile is left alone and reported (File.Copy without overwrite).</summary>
        public static List<string> Copy(string templateDir, string modelDir, IEnumerable<Item> items)
        {
            var problems = new List<string>();
            foreach (var it in items.Where(i => i.Action == "copy"))
            {
                string src = Path.Combine(templateDir, it.Path), dst = Path.Combine(modelDir, it.Path);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(src, dst, false);
                    if (!Same(src, dst)) problems.Add(it.Path + ": copied file differs from the template");
                }
                catch (IOException ex) when (File.Exists(dst)) { problems.Add(it.Path + ": not copied, the file exists now (" + ex.Message + ")"); }
                catch (Exception ex) { problems.Add(it.Path + ": " + ex.Message); }
            }
            return problems;
        }

        public static bool Same(string a, string b)
        {
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using (var sha = SHA256.Create())
            {
                byte[] ha, hb;
                using (var s = File.OpenRead(a)) ha = sha.ComputeHash(s);
                using (var s = File.OpenRead(b)) hb = sha.ComputeHash(s);
                return ha.SequenceEqual(hb);
            }
        }
    }
}
