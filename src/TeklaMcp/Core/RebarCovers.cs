using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TeklaMcp.Core
{
    /// <summary>
    /// Part UDAs of "Concrete covers for rebar sets" (Environments\common\system\objects_rebar_set.inp, spike S19).
    /// __CovThickCoordSys: j_Global = 0, j_Local = 1 (2 = the empty entry; measured: every non-zero value acts as local).
    /// Global uses top/bottom/sides; local uses top/bottom/front/back/start/end (the dialog hides the others).
    /// </summary>
    internal static class RebarCovers
    {
        public const string CoordUda = "__CovThickCoordSys";
        public static readonly string[] Fields = { "top", "bottom", "sides", "front", "back", "start", "end" };
        public static readonly string[] GlobalFields = { "top", "bottom", "sides" };
        public static readonly string[] LocalFields = { "top", "bottom", "front", "back", "start", "end" };

        public static string Uda(string field) => "__CovThick" + char.ToUpperInvariant(field[0]) + field.Substring(1);
        public static int CoordValue(string cs) => cs == "local" ? 1 : 0;
        public static string CoordName(int v) => v == 0 ? "global" : "local";

        /// <summary>Validated request: coordinate system and field → cover mm. Throws ArgumentException with the reason.</summary>
        public static (string cs, Dictionary<string, double> covers) Parse(JObject p)
        {
            string cs = (string)p["coordinate_system"];
            if (cs != "global" && cs != "local") throw new ArgumentException("coordinate_system must be \"global\" or \"local\".");
            var allowed = cs == "global" ? GlobalFields : LocalFields;
            var covers = new Dictionary<string, double>();
            foreach (var f in Fields)
            {
                var t = p[f + "_mm"];
                if (t == null || t.Type == JTokenType.Null) continue;
                if (!allowed.Contains(f)) throw new ArgumentException(f + "_mm is not used with coordinate_system " + cs + " (allowed: " + string.Join(", ", allowed.Select(x => x + "_mm")) + ").");
                if (t.Type != JTokenType.Integer && t.Type != JTokenType.Float) throw new ArgumentException(f + "_mm must be a number.");
                double v = (double)t;
                if (v < 0 || v > 1000) throw new ArgumentException(f + "_mm must be 0-1000 mm.");
                covers[f] = v;
            }
            if (covers.Count == 0) throw new ArgumentException("Give at least one cover: " + string.Join(", ", allowed.Select(x => x + "_mm")) + ".");
            return (cs, covers);
        }
    }
}
