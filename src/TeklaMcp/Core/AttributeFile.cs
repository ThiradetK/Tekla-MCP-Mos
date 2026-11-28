using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TeklaMcp.Core
{
    /// <summary>
    /// Component attribute files (e.g. standard.j144): one "joint_attributes.&lt;name&gt; &lt;value&gt;" per line.
    /// The Open API has no call that lists attribute names, so the file is the list (spike S13).
    /// </summary>
    public static class AttributeFile
    {
        /// <summary>Tekla writes this value for an attribute left at its default.</summary>
        public const double DefaultValue = -2147483648;

        public sealed class Entry
        {
            public string Name, Type, Raw;   // Type: string | double | integer
            public bool IsDefault;
        }

        private static readonly Regex Line = new Regex(@"^\s*[A-Za-z_]+\.(\S+)\s+(.*?)\s*$");

        /// <summary>
        /// Plugin attribute file: XML elements under the root, e.g. &lt;BottDiaSec&gt;8&lt;/BottDiaSec&gt; or a distance in &lt;Millimeters&gt;.
        /// The type is a hint only (spike S13b: BottDiaSec reads back as a string), so readers must try the other types too.
        /// </summary>
        public static Dictionary<string, Entry> ParseXml(string xml)
        {
            var d = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var root = System.Xml.Linq.XDocument.Parse(xml).Root;
            if (root == null) return d;
            foreach (var e in root.Elements())
            {
                string raw = e.HasElements ? ((System.Xml.Linq.XElement)e.FirstNode).Value : e.Value;
                string type = e.HasElements ? "double"
                    : int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? "integer"
                    : double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? "double" : "string";
                bool def = double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v == DefaultValue;
                d[e.Name.LocalName] = new Entry { Name = e.Name.LocalName, Type = type, Raw = raw, IsDefault = def };
            }
            return d;
        }

        /// <summary>Joint attribute file (text) or plugin attribute file (XML), by content.</summary>
        public static Dictionary<string, Entry> ParseAny(string text) =>
            text.TrimStart().StartsWith("<") ? ParseXml(text) : Parse(text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));

        public static Dictionary<string, Entry> Parse(IEnumerable<string> lines)
        {
            var d = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in lines)
            {
                var m = Line.Match(l);
                if (!m.Success) continue;
                string raw = m.Groups[2].Value;
                string type = raw.StartsWith("\"") ? "string" : raw.Contains(".") ? "double" : "integer";
                bool def = type != "string" && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v == DefaultValue;
                d[m.Groups[1].Value] = new Entry { Name = m.Groups[1].Value, Type = type, Raw = raw, IsDefault = def };
            }
            return d;
        }
    }
}
