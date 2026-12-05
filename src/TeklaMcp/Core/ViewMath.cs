using System;
using System.Linq;

namespace TeklaMcp.Core
{
    /// <summary>Drawing view directions without Tekla types ([x, y, z]; spike S23 on Rebar-from-MCP, 2026-12-05).
    /// A view looks along −Z of its coordinate system (Z = AxisX × AxisY).</summary>
    internal static class ViewMath
    {
        /// <summary>Report D-04: the size_mode line of a view settings (.vi) file (0 = fixed size / depth, 1 = from the parts); null when absent.</summary>
        public static int? SizeMode(string viText)
        {
            var mt = System.Text.RegularExpressions.Regex.Match(viText ?? "", @"(?m)^size_mode[ \t]+(\d+)[ \t]*\r?$");
            return mt.Success ? int.Parse(mt.Groups[1].Value) : (int?)null;
        }

        /// <summary>Look direction (model) of a section cut from a view with axes fromX/fromY along the cut line start → end (view coordinates):
        /// Z(from view) × cut direction. S23: front view horizontal cut x+ → look up (0, 0, 1), x− → down; top view along y+ → down.</summary>
        public static double[] SectionLook(double[] fromX, double[] fromY, double sx, double sy, double ex, double ey)
        {
            var d = RebarMath.Unit(new[] { (ex - sx) * fromX[0] + (ey - sy) * fromY[0], (ex - sx) * fromX[1] + (ey - sy) * fromY[1], (ex - sx) * fromX[2] + (ey - sy) * fromY[2] });
            return d == null ? null : RebarMath.Unit(RebarMath.Cross(RebarMath.Unit(RebarMath.Cross(fromX, fromY)), d));
        }

        /// <summary>Default up direction: model +z, or +y when the view looks (almost) vertically.</summary>
        public static double[] DefaultUp(double[] look) => Math.Abs(RebarMath.Unit(look)[2]) > 0.9 ? new[] { 0.0, 1, 0 } : new[] { 0.0, 0, 1 };

        /// <summary>View axes X, Y (model) for a view looking along look with up as screen up; null when up is (almost) parallel to look.</summary>
        public static double[][] Axes(double[] look, double[] up)
        {
            var z = RebarMath.Unit(look); var u = RebarMath.Unit(up);
            if (z == null || u == null) return null;
            z = new[] { -z[0], -z[1], -z[2] };
            double k = Dot(u, z);
            var y = RebarMath.Unit(new[] { u[0] - k * z[0], u[1] - k * z[1], u[2] - k * z[2] });
            if (y == null || Math.Abs(k) > 0.999) return null;
            return new[] { RebarMath.Cross(y, z), y };
        }

        /// <summary>Box in view coordinates (origin o, axes x, y; z = x × y) of the model box min..max: [min[3], max[3]].</summary>
        public static double[][] BoxInView(double[] min, double[] max, double[] o, double[] x, double[] y)
        {
            var z = RebarMath.Cross(x, y);
            var corners = from cx in new[] { min[0], max[0] } from cy in new[] { min[1], max[1] } from cz in new[] { min[2], max[2] } select new[] { cx - o[0], cy - o[1], cz - o[2] };
            var v = corners.Select(c => new[] { Dot(c, x), Dot(c, y), Dot(c, z) }).ToList();
            return new[] { Enumerable.Range(0, 3).Select(i => v.Min(c => c[i])).ToArray(), Enumerable.Range(0, 3).Select(i => v.Max(c => c[i])).ToArray() };
        }

        public static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    }
}
