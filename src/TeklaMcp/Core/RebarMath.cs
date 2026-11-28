using System;
using System.Collections.Generic;
using System.Linq;

namespace TeklaMcp.Core
{
    /// <summary>Geometry for rebar checks, without Tekla types (unit-testable). Points are [x, y, z] in mm.</summary>
    internal static class RebarMath
    {
        /// <summary>Unit normal of a polygon (Newell's method); null when the points do not span a plane.</summary>
        public static double[] Normal(IList<double[]> pts)
        {
            double nx = 0, ny = 0, nz = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % pts.Count];
                nx += (a[1] - b[1]) * (a[2] + b[2]);
                ny += (a[2] - b[2]) * (a[0] + b[0]);
                nz += (a[0] - b[0]) * (a[1] + b[1]);
            }
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            return len < 1e-6 ? null : new[] { nx / len, ny / len, nz / len };
        }

        /// <summary>Distance of p from the plane through o with unit normal n (absolute, mm).</summary>
        public static double PlaneDistance(double[] p, double[] o, double[] n) =>
            Math.Abs((p[0] - o[0]) * n[0] + (p[1] - o[1]) * n[1] + (p[2] - o[2]) * n[2]);

        /// <summary>Largest distance of the polygon points from their own plane (0 for a flat face).</summary>
        public static double MaxOffPlane(IList<double[]> pts)
        {
            var n = Normal(pts);
            return n == null ? double.PositiveInfinity : pts.Max(p => PlaneDistance(p, pts[0], n));
        }

        /// <summary>
        /// Cover of bars to a leg face: smallest distance from any bar centre-line point to the face plane, minus that bar's radius.
        /// shortcut: uses the infinite face plane, which is right for convex sections; upgrade to a polygon-projection test for re-entrant shapes.
        /// </summary>
        public static double? Cover(IList<double[]> face, IEnumerable<(IList<double[]> pts, double diameter)> bars)
        {
            var n = Normal(face);
            if (n == null) return null;
            double? best = null;
            foreach (var (pts, d) in bars)
                foreach (var p in pts)
                {
                    double c = PlaneDistance(p, face[0], n) - d / 2;
                    if (best == null || c < best) best = c;
                }
            return best;
        }
    }
}
