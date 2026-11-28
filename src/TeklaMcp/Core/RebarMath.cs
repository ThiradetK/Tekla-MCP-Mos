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

        /// <summary>Points along a polyline: every vertex plus points at most step mm apart.</summary>
        public static List<double[]> Sample(IList<double[]> line, double step)
        {
            var r = new List<double[]>();
            for (int i = 0; i < line.Count; i++)
            {
                r.Add(line[i]);
                if (i + 1 == line.Count) break;
                var a = line[i]; var b = line[i + 1];
                double len = Math.Sqrt(Sq(b[0] - a[0]) + Sq(b[1] - a[1]) + Sq(b[2] - a[2]));
                int n = (int)Math.Floor(len / step);
                for (int k = 1; k <= n; k++)
                {
                    double t = k * step / len;
                    if (t < 1) r.Add(new[] { a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t });
                }
            }
            return r;
        }

        /// <summary>Distance from p to a flat polygon face when p projects inside it (boundary included); null otherwise.</summary>
        public static double? FaceDistance(double[] p, IList<double[]> face) => SignedFaceDistance(p, face, null, null);

        /// <summary>
        /// Signed distance from p to a face it projects onto (positive = on the side of outward, the side the outward normal points to); null when p does not project inside.
        /// outward null: the polygon's own normal is used and the result is the absolute distance.
        /// </summary>
        public static double? SignedFaceDistance(double[] p, IList<double[]> face, double[] outward, IList<IList<double[]>> holes = null)
        {
            var n = Normal(face);
            if (n == null) return null;
            double d = (p[0] - face[0][0]) * n[0] + (p[1] - face[0][1]) * n[1] + (p[2] - face[0][2]) * n[2];
            double sign = outward == null ? 0 : Math.Sign(n[0] * outward[0] + n[1] * outward[1] + n[2] * outward[2]);
            var q = new[] { p[0] - d * n[0], p[1] - d * n[1], p[2] - d * n[2] };
            // project to the 2D plane that drops the largest normal component, then even-odd test
            int drop = Math.Abs(n[0]) > Math.Abs(n[1]) ? (Math.Abs(n[0]) > Math.Abs(n[2]) ? 0 : 2) : (Math.Abs(n[1]) > Math.Abs(n[2]) ? 1 : 2);
            int u = drop == 0 ? 1 : 0, v = drop == 2 ? 1 : 2;
            double result = sign == 0 ? Math.Abs(d) : d * sign;
            int where = InPolygon(q[u], q[v], face, u, v);
            if (where == 0) return null;
            // over an opening (inner loop) the face is not there; its boundary still counts
            if (where == 2 && holes != null && holes.Any(h => InPolygon(q[u], q[v], h, u, v) == 2)) return null;
            return result;
        }

        /// <summary>0 = outside, 1 = on the boundary, 2 = strictly inside (even-odd rule) in the u/v projection.</summary>
        private static int InPolygon(double x, double y, IList<double[]> poly, int u, int v)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                double xi = poly[i][u], yi = poly[i][v], xj = poly[j][u], yj = poly[j][v];
                if (OnSegment(x, y, xi, yi, xj, yj)) return 1;
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
            }
            return inside ? 2 : 0;
        }

        /// <summary>
        /// Smallest cover (mm, to the bar surface) of a bar centre line to the faces of a part; null when no point projects on a face.
        /// Along a segment only faces roughly parallel to it count (side cover); the two bar ends count against every face (end cover).
        /// With outward normals, points outside a face they project onto (outside the part, e.g. starter bars) are skipped: cover is measured inside the part only.
        /// </summary>
        public static double? CoverToFaces(IList<double[]> line, double diameter, IList<IList<double[]>> faces, double step = 50, IList<double[]> outward = null, IList<IList<IList<double[]>>> holes = null)
        {
            var normals = faces.Select(Normal).ToList();
            double? best = null;
            void Visit(double[] p, double[] dir)
            {
                double? pointBest = null;
                for (int i = 0; i < faces.Count; i++)
                {
                    if (normals[i] == null) continue;
                    var d = SignedFaceDistance(p, faces[i], outward?[i], holes?[i]);
                    if (d == null) continue;
                    if (outward != null) { if (d.Value > 0.5) return; d = -d.Value; }   // outside the part: not a cover point
                    if (dir != null && Math.Abs(normals[i][0] * dir[0] + normals[i][1] * dir[1] + normals[i][2] * dir[2]) > 0.7) continue;
                    if (pointBest == null || d.Value < pointBest) pointBest = d.Value;
                }
                if (pointBest != null && (best == null || pointBest.Value - diameter / 2 < best)) best = pointBest.Value - diameter / 2;
            }
            for (int s = 0; s + 1 < line.Count; s++)
            {
                var a = line[s]; var b = line[s + 1];
                double len = Math.Sqrt(Sq(b[0] - a[0]) + Sq(b[1] - a[1]) + Sq(b[2] - a[2]));
                if (len < 1e-9) continue;
                var dir = new[] { (b[0] - a[0]) / len, (b[1] - a[1]) / len, (b[2] - a[2]) / len };
                foreach (var q in Sample(new List<double[]> { a, b }, step)) Visit(q, dir);
            }
            if (line.Count > 0) { Visit(line[0], null); Visit(line[line.Count - 1], null); }
            return best;
        }
        private static bool OnSegment(double x, double y, double x1, double y1, double x2, double y2)
        {
            double cross = (x - x1) * (y2 - y1) - (y - y1) * (x2 - x1);
            if (Math.Abs(cross) > 1e-6 * Math.Max(1, Math.Abs(x2 - x1) + Math.Abs(y2 - y1))) return false;
            return x >= Math.Min(x1, x2) - 1e-9 && x <= Math.Max(x1, x2) + 1e-9 && y >= Math.Min(y1, y2) - 1e-9 && y <= Math.Max(y1, y2) + 1e-9;
        }

        private static double Sq(double v) => v * v;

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
