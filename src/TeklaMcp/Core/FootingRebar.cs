using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TeklaMcp.Core
{
    /// <summary>
    /// C1 (Phase 19): geometry of footing U bars, top + bottom mats with 2 layers each, in a box-shaped part. No Tekla types (unit-tested).
    /// Rules from the request (tested by the user on 12 sets) and spike S18:
    ///   outer layer cover c, inner layer cover c + d; leg face on the bottom/top surface; contour along the bars = surface ± (c + r), across = the full part;
    ///   guideline across the bars from surface + (c + r) to surface − (c + r), offsets 0; end detail custom_hook +90°, radius R, modifier line on the surface
    ///   plane at inset from the bar end; hook length bottom = (Zt − c) − (z + R + r), top = (z − R − r) − (Zb + c), z = layer centre, r = d/2 (actual diameter).
    /// </summary>
    internal static class FootingRebar
    {
        public sealed class Box { public double X0, X1, Y0, Y1, Zb, Zt; }

        /// <summary>A part (solid z range, mm) stands on or is set into the top face at zt: it starts at or below the face (±1 mm) and rises above it.</summary>
        public static bool StandsOnTop(double minZ, double maxZ, double zt) => minZ <= zt + 1 && maxZ > zt + 1;

        public sealed class Layer
        {
            public string Name;      // bottom_outer, bottom_inner, top_outer, top_inner
            public bool Top, Outer;
            public string Direction; // bar direction: x or y
            public double Cover, CentreZ, HookLength;
            public double[][] Contour, Guideline;
            public double[][][] Modifiers;
        }

        /// <param name="d">actual bar diameter</param><param name="radius">hook bend radius R</param><param name="inset">modifier line distance from the bar end</param>
        public static List<Layer> Plan(Box b, double c, double d, double radius, string outerDirection, double inset)
        {
            if (outerDirection != "x" && outerDirection != "y") throw new ArgumentException("outer_direction must be \"x\" or \"y\".");
            double r = d / 2, e = c + r;
            var list = new List<Layer>();
            foreach (bool top in new[] { false, true })
                foreach (bool outer in new[] { true, false })
                {
                    string dir = outer ? outerDirection : (outerDirection == "x" ? "y" : "x");
                    double cover = outer ? c : c + d;
                    double zs = top ? b.Zt : b.Zb;
                    double z = top ? b.Zt - cover - r : b.Zb + cover + r;
                    double hook = top ? (z - radius - r) - (b.Zb + c) : (b.Zt - c) - (z + radius + r);
                    // along = bar direction; t0/t1 = ends of the bars (contour edge), s0/s1 = across, full part
                    bool alongX = dir == "x";
                    double t0 = (alongX ? b.X0 : b.Y0) + e, t1 = (alongX ? b.X1 : b.Y1) - e;
                    double s0 = alongX ? b.Y0 : b.X0, s1 = alongX ? b.Y1 : b.X1;
                    if (t1 - t0 <= 2 * inset) throw new ArgumentException("modifier_inset_mm " + inset + " leaves no bar between the two modifiers of " + Name(top, outer) + " (bar length " + Math.Round(t1 - t0, 1) + " mm).");
                    if (s1 - s0 <= 2 * e) throw new ArgumentException("the part is too narrow for cover " + c + " mm.");
                    Func<double, double, double, double[]> P = (t, s, zz) => alongX ? new[] { t, s, zz } : new[] { s, t, zz };
                    double tm = (t0 + t1) / 2;
                    list.Add(new Layer
                    {
                        Name = Name(top, outer), Top = top, Outer = outer, Direction = dir, Cover = cover, CentreZ = z, HookLength = hook,
                        Contour = new[] { P(t0, s0, zs), P(t1, s0, zs), P(t1, s1, zs), P(t0, s1, zs) },
                        Guideline = new[] { P(tm, s0 + e, zs), P(tm, s1 - e, zs) },
                        Modifiers = new[] { new[] { P(t0 + inset, s0, zs), P(t0 + inset, s1, zs) }, new[] { P(t1 - inset, s0, zs), P(t1 - inset, s1, zs) } }
                    });
                }
            var bad = list.Where(l => l.HookLength <= 0).Select(l => l.Name).ToList();
            if (bad.Count > 0) throw new ArgumentException("hook length would be 0 or less for " + string.Join(", ", bad) + " (part too thin for cover, R and the bar).");
            return list;
        }

        private static string Name(bool top, bool outer) => (top ? "top_" : "bottom_") + (outer ? "outer" : "inner");

        /// <summary>
        /// Distance between bar centre lines in the section across the bend: the bend of a bar at height hA (from the mat surface) whose hook leg centre is eA from the
        /// end face, and a straight bar at (eB from the same face, height hB). Bars overlap when the result is less than d.
        /// </summary>
        public static double BendGap(double eA, double hA, double radius, double r, double eB, double hB)
        {
            double rc = radius + r, cx = eA + rc, cy = hA + rc;                 // bend centre; the arc runs from (cx, hA) down to (eA, cy) on the left
            double dx = eB - cx, dy = hB - cy;
            if (dx <= 0 && dy <= 0) return Math.Abs(Math.Sqrt(dx * dx + dy * dy) - rc);
            double a = Math.Sqrt((eB - cx) * (eB - cx) + (hB - hA) * (hB - hA)), b = Math.Sqrt((eB - eA) * (eB - eA) + (hB - cy) * (hB - cy));
            return Math.Min(a, b);                                             // nearest arc end (bar or leg continue from there; good enough for a warning)
        }

        /// <summary>Preview warnings: top/bottom legs in the same lines, and bends of one layer crossing the edge bars of the other layer of the same mat.</summary>
        public static List<string> Warnings(Box b, List<Layer> layers, double c, double d, double radius)
        {
            var w = new List<string>();
            double r = d / 2, e = c + r, depth = b.Zt - b.Zb;
            foreach (var dir in new[] { "x", "y" })
            {
                var bot = layers.FirstOrDefault(l => !l.Top && l.Direction == dir); var top = layers.FirstOrDefault(l => l.Top && l.Direction == dir);
                if (bot == null || top == null) continue;
                double lo = Math.Max(bot.CentreZ + radius + r, b.Zb + c), hi = Math.Min(b.Zt - c, top.CentreZ - radius - r);
                if (hi > lo)
                    w.Add("Expected: hook legs of " + bot.Name + " and " + top.Name + " lie in the same vertical lines (both " + e + " mm from the " + dir + " end faces, same bar positions) and overlap from z " +
                          Math.Round(lo, 1) + " to " + Math.Round(hi, 1) + " mm (" + Math.Round(hi - lo, 1) + " mm).");
            }
            foreach (bool isTop in new[] { false, true })
            {
                var o = layers.First(l => l.Top == isTop && l.Outer); var i = layers.First(l => l.Top == isTop && !l.Outer);
                double ho = o.Cover + r, hi = i.Cover + r;   // heights from the mat surface
                foreach (var (bend, bar, hb, hs) in new[] { (o, i, ho, hi), (i, o, hi, ho) })
                {
                    double gap = BendGap(e, hb, radius, r, e, hs);
                    if (gap < d - 0.01)
                        w.Add("Bends of " + bend.Name + " cross the edge bars of " + bar.Name + " (centre distance " + Math.Round(gap, 1) + " mm < d " + d + " mm; both " + e + " mm from the end faces).");
                }
            }
            return w;
        }

        /// <summary>Warnings for layers whose hook leg (straight part after the bend) is shorter than the caller's minimum.</summary>
        public static List<string> ShortHooks(List<Layer> layers, double min) =>
            layers.Where(l => l.HookLength < min).Select(l => "Hook leg of " + l.Name + " is " + Math.Round(l.HookLength, 1) + " mm, shorter than min_hook_length_mm " + min + " mm.").ToList();

        public static JArray P(double[][] pts) => new JArray(pts.Select(p => new JArray(p.Select(v => Math.Round(v, 3)))));
    }
}
