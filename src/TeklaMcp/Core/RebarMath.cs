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
        public static double? CoverToFaces(IList<double[]> line, double diameter, IList<IList<double[]>> faces, double step = 50, IList<double[]> outward = null, IList<IList<IList<double[]>>> holes = null) =>
            CoverDetail(line, diameter, faces, step, outward, holes).cover;

        /// <summary>
        /// CoverToFaces with the place of the smallest cover: the bar point and the face index.
        /// At a bar end, the faces across the end segment get the tip distance (spike S18: a straight bar's tip is the end cover),
        /// the other faces the distance minus the bar radius.
        /// </summary>
        public static (double? cover, double[] at, int face) CoverDetail(IList<double[]> line, double diameter, IList<IList<double[]>> faces, double step = 50, IList<double[]> outward = null, IList<IList<IList<double[]>>> holes = null, Func<int, bool> useFace = null)
        {
            var normals = faces.Select(Normal).ToList();
            double? best = null; double[] bestAt = null; int bestFace = -1;
            void Visit(double[] p, double[] dir, bool tip)
            {
                double? pointBest = null; int pointFace = -1;
                for (int i = 0; i < faces.Count; i++)
                {
                    if (normals[i] == null) continue;
                    var d = SignedFaceDistance(p, faces[i], outward?[i], holes?[i]);
                    if (d == null) continue;
                    if (outward != null) { if (d.Value > 0.5) return; d = -d.Value; }   // outside the part: not a cover point
                    if (useFace != null && !useFace(i)) continue;   // report M-04: cover to some faces only (after the outside check, which uses every face)
                    bool across = Math.Abs(normals[i][0] * dir[0] + normals[i][1] * dir[1] + normals[i][2] * dir[2]) > 0.7;
                    if (across && !tip) continue;
                    double c = across ? d.Value : d.Value - diameter / 2;
                    if (pointBest == null || c < pointBest) { pointBest = c; pointFace = i; }
                }
                if (pointBest != null && (best == null || pointBest.Value < best)) { best = pointBest.Value; bestAt = p; bestFace = pointFace; }
            }
            double[] Dir(double[] a, double[] b)
            {
                double len = Math.Sqrt(Sq(b[0] - a[0]) + Sq(b[1] - a[1]) + Sq(b[2] - a[2]));
                return len < 1e-9 ? null : new[] { (b[0] - a[0]) / len, (b[1] - a[1]) / len, (b[2] - a[2]) / len };
            }
            for (int s = 0; s + 1 < line.Count; s++)
            {
                var dir = Dir(line[s], line[s + 1]);
                if (dir == null) continue;
                foreach (var q in Sample(new List<double[]> { line[s], line[s + 1] }, step)) Visit(q, dir, false);
            }
            if (line.Count > 1)
            {
                var d0 = Dir(line[1], line[0]); var d1 = Dir(line[line.Count - 2], line[line.Count - 1]);
                if (d0 != null) Visit(line[0], d0, true);
                if (d1 != null) Visit(line[line.Count - 1], d1, true);
            }
            return (best, bestAt, bestFace);
        }

        /// <summary>Report M-10: the same polygon: every point of a lies within tol of a point of b and the other way round (any order or start point).</summary>
        public static bool SamePolygon(IList<double[]> a, IList<double[]> b, double tol)
        {
            bool Near(double[] p, IList<double[]> q) => q.Any(x => Sq(x[0] - p[0]) + Sq(x[1] - p[1]) + Sq(x[2] - p[2]) <= tol * tol);
            return a.Count > 0 && b.Count > 0 && a.All(p => Near(p, b)) && b.All(p => Near(p, a));
        }

        /// <summary>Report M-04: face direction from its outward normal: top (z > 0.7), bottom (z < -0.7) or side.</summary>
        public static string FaceDirection(double[] outward) => outward == null ? null : outward[2] > 0.7 ? "top" : outward[2] < -0.7 ? "bottom" : "side";

        /// <summary>
        /// Tekla's bar count for one target-spacing zone over span mm (spike S18, PLAN 11.2.2): x = span/s spaces, rounded down
        /// unless the fraction is 0.1 or more. Returns the number of spaces (at least 1).
        /// </summary>
        public static int TargetSpaces(double span, double spacing)
        {
            double x = span / spacing, f = Math.Floor(x + 1e-9);
            return Math.Max(1, (int)f + (x - f >= 0.1 - 1e-9 ? 1 : 0));
        }

        /// <summary>
        /// Straight width W between the bends of each stirrup leg (B3): for leg face i whose two neighbour faces are parallel,
        /// W = distance between the neighbour planes − their covers − d. Bends need W ≥ 2R + d. Neighbours wrap when wrap is true.
        /// Returns (face index, W) for every leg that can be measured.
        /// </summary>
        public static List<(int face, double width)> LegWidths(IList<IList<double[]>> faces, IList<double> covers, double d, bool wrap)
        {
            var r = new List<(int, double)>();
            int n = faces.Count;
            for (int i = 0; i < n; i++)
            {
                int a = i - 1, b = i + 1;
                if (wrap) { a = (a + n) % n; b %= n; }
                if (a < 0 || b >= n || a == b || a == i) continue;
                var na = Normal(faces[a]); var nb = Normal(faces[b]);
                if (na == null || nb == null || Math.Abs(na[0] * nb[0] + na[1] * nb[1] + na[2] * nb[2]) < 0.999) continue;
                double gap = PlaneDistance(faces[b][0], faces[a][0], na);
                r.Add((i, gap - covers[a] - covers[b] - d));
            }
            return r;
        }

        /// <summary>
        /// Moves the polygon points at the smallest and largest position along unit direction u to tMin / tMax (B2 end cover).
        /// shortcut: only the extreme points move, so the face must end square to u (box-like parts); upgrade for skewed ends.
        /// </summary>
        public static List<double[]> TrimAlong(IList<double[]> pts, double[] u, double tMin, double tMax, double tol = 0.5)
        {
            var t = pts.Select(p => p[0] * u[0] + p[1] * u[1] + p[2] * u[2]).ToList();
            double lo = t.Min(), hi = t.Max();
            return pts.Select((p, i) =>
            {
                double to = Math.Abs(t[i] - lo) <= tol ? tMin : Math.Abs(t[i] - hi) <= tol ? tMax : t[i];
                return new[] { p[0] + (to - t[i]) * u[0], p[1] + (to - t[i]) * u[1], p[2] + (to - t[i]) * u[2] };
            }).ToList();
        }

        /// <summary>Report M-07: length-weighted centre of bar centre lines (polyline corners, bend arcs not rounded) = centre of gravity of bars of one size. Null for no length.</summary>
        public static double[] Centroid(IEnumerable<IList<double[]>> lines)
        {
            double l = 0, x = 0, y = 0, z = 0;
            foreach (var p in lines)
                for (int i = 1; i < p.Count; i++)
                {
                    double s = Math.Sqrt(Math.Pow(p[i][0] - p[i - 1][0], 2) + Math.Pow(p[i][1] - p[i - 1][1], 2) + Math.Pow(p[i][2] - p[i - 1][2], 2));
                    l += s; x += s * (p[i][0] + p[i - 1][0]) / 2; y += s * (p[i][1] + p[i - 1][1]) / 2; z += s * (p[i][2] + p[i - 1][2]) / 2;
                }
            return l > 0 ? new[] { x / l, y / l, z / l } : null;
        }

        public static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };

        /// <summary>Distances between neighbouring bars from their centre points, ordered along the line from the first centre to the one farthest from it.
        /// Centres within 1 mm along that line count as one bar position (bundled bars; callers pass each bar once), so the result has positions − 1 entries.
        /// shortcut: assumes the bars are laid out along one line (a set or group); a 2D layout would give wrong neighbours.</summary>
        public static List<double> Spacings(IList<double[]> centres)
        {
            if (centres.Count < 2) return new List<double>();
            var a = centres[0];
            var far = centres.OrderByDescending(c => Sq(c[0] - a[0]) + Sq(c[1] - a[1]) + Sq(c[2] - a[2])).First();
            var u = Unit(new[] { far[0] - a[0], far[1] - a[1], far[2] - a[2] });
            if (u == null) return new List<double>();
            var t = centres.Select(c => (c[0] - a[0]) * u[0] + (c[1] - a[1]) * u[1] + (c[2] - a[2]) * u[2]).OrderBy(x => x).ToList();
            return Enumerable.Range(1, t.Count - 1).Select(i => t[i] - t[i - 1]).Where(d => d > 1).ToList();
        }

        public static double[] Unit(double[] a)
        {
            double l = Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
            return l < 1e-9 ? null : new[] { a[0] / l, a[1] / l, a[2] / l };
        }

        public static double Length(IList<double[]> line)
        {
            double s = 0;
            for (int i = 0; i + 1 < line.Count; i++) s += Math.Sqrt(Sq(line[i + 1][0] - line[i][0]) + Sq(line[i + 1][1] - line[i][1]) + Sq(line[i + 1][2] - line[i][2]));
            return s;
        }
        private static bool OnSegment(double x, double y, double x1, double y1, double x2, double y2)
        {
            double cross = (x - x1) * (y2 - y1) - (y - y1) * (x2 - x1);
            if (Math.Abs(cross) > 1e-6 * Math.Max(1, Math.Abs(x2 - x1) + Math.Abs(y2 - y1))) return false;
            return x >= Math.Min(x1, x2) - 1e-9 && x <= Math.Max(x1, x2) + 1e-9 && y >= Math.Min(y1, y2) - 1e-9 && y <= Math.Max(y1, y2) + 1e-9;
        }

        private static double Sq(double v) => v * v;

        /// <summary>
        /// Cover of bars to a leg face: smallest distance from a bar centre line to the face plane, minus that bar's radius.
        /// Only segments parallel to the face (the legs) count; bars without such a segment fall back to all their points. The straight tip of the
        /// next leg of an open stirrup ends near this face and is not this face's leg (report 0.4.5 item 2: it read 4 mm low and the cover was over-corrected).
        /// shortcut: uses the infinite face plane, which is right for convex sections; upgrade to a polygon-projection test for re-entrant shapes.
        /// </summary>
        public static double? Cover(IList<double[]> face, IEnumerable<(IList<double[]> pts, double diameter)> bars)
        {
            var n = Normal(face);
            if (n == null) return null;
            double? best = null;
            foreach (var (pts, d) in bars)
            {
                double? legs = null, all = null;
                for (int i = 0; i < pts.Count; i++)
                {
                    double c = PlaneDistance(pts[i], face[0], n) - d / 2;
                    if (all == null || c < all) all = c;
                    if (i + 1 < pts.Count && Math.Abs(PlaneDistance(pts[i + 1], face[0], n) - d / 2 - c) < 0.05 && (legs == null || c < legs)) legs = c;
                }
                var bar = legs ?? all;
                if (bar != null && (best == null || bar < best)) best = bar;
            }
            return best;
        }
    }
}
