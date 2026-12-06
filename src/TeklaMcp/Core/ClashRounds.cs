using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TeklaMcp.Core
{
    /// <summary>Report 0.4.5 item 5: clash check rounds under the bar limit, and the clash summary by object pair. No Tekla types (unit-tested).</summary>
    internal static class ClashRounds
    {
        /// <summary>
        /// Round number per unit (a part with its rebar and bolts). Units are taken in breadth-first order over the touching pairs, so touching parts tend to share a round,
        /// and packed in that order while the round stays within maxBars. A unit above maxBars throws.
        /// shortcut: greedy packing; touching pairs that still land in different rounds are reported by the caller, not checked together.
        /// </summary>
        public static int[] Pack(IList<int> bars, IEnumerable<(int a, int b)> touching, int maxBars)
        {
            for (int i = 0; i < bars.Count; i++) if (bars[i] > maxBars) throw new ArgumentException("unit " + i + " alone has " + bars[i] + " bars, more than " + maxBars);
            var adj = Enumerable.Range(0, bars.Count).Select(_ => new List<int>()).ToList();
            foreach (var (a, b) in touching) { adj[a].Add(b); adj[b].Add(a); }
            var round = new int[bars.Count]; var seen = new bool[bars.Count];
            int r = 0, sum = 0, inRound = 0;
            for (int s = 0; s < bars.Count; s++)
            {
                if (seen[s]) continue;
                var comp = new List<int>();   // touching group, breadth-first
                var q = new Queue<int>(); q.Enqueue(s); seen[s] = true;
                while (q.Count > 0) { int u = q.Dequeue(); comp.Add(u); foreach (var v in adj[u].OrderBy(x => x)) if (!seen[v]) { seen[v] = true; q.Enqueue(v); } }
                int total = comp.Sum(u => bars[u]);
                if (inRound > 0 && sum + total > maxBars && total <= maxBars) { r++; sum = 0; inRound = 0; }   // a group that fits a round of its own is not split
                foreach (var u in comp)
                {
                    if (inRound > 0 && sum + bars[u] > maxBars) { r++; sum = 0; inRound = 0; }
                    round[u] = r; sum += bars[u]; inRound++;
                }
            }
            return round;
        }

        /// <summary>Clash rows (object1 / object2 brief rows, same_father) grouped by "type/class/name" of both objects, largest group first.</summary>
        public static JArray ByPair(IEnumerable<JObject> rows)
        {
            string Key(JToken o) => o == null ? "(unknown)" : o["type"] + "/" + o["class"] + "/" + o["name"];
            return new JArray(rows
                .Select(r => { var k = new[] { Key(r["object1"]), Key(r["object2"]) }.OrderBy(x => x, StringComparer.Ordinal).ToArray(); return (k, r); })
                .GroupBy(x => x.k[0] + " × " + x.k[1])
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new JObject
                {
                    ["pair"] = g.Key, ["count"] = g.Count(),
                    ["same_father"] = g.Count(x => (bool?)x.r["same_father"] == true),
                    ["types"] = new JObject(g.GroupBy(x => (string)x.r["type"]).Select(t => new JProperty(t.Key ?? "", t.Count())))
                }));
        }
    }
}
