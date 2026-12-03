using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TeklaMcp.Core
{
    /// <summary>C4: default rebar name from the grade prefix (settings.json rebarNameByGradePrefix, the user's values) and the name-with-size warning.</summary>
    internal static class RebarNames
    {
        /// <summary>Returns p with "name" filled from the longest matching grade prefix when the caller gave no name. p is not changed.</summary>
        public static JObject Apply(JObject p, IDictionary<string, string> byPrefix)
        {
            if (byPrefix == null || byPrefix.Count == 0 || p["name"] != null) return p;
            string grade = ((string)p["grade"] ?? "").Trim();
            var hit = byPrefix.Where(kv => !string.IsNullOrEmpty(kv.Key) && grade.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                              .OrderByDescending(kv => kv.Key.Length).Select(kv => kv.Value).FirstOrDefault();
            if (hit == null) return p;
            var r = (JObject)p.DeepClone();
            r["name"] = hit;
            return r;
        }

        public static string Warning(string name) => name != null && name.Any(char.IsDigit)
            ? "Rebar name '" + name + "' contains digits. The size is its own field (size); a name like 'DB12' repeats it and stays wrong if the size changes."
            : null;
    }
}
