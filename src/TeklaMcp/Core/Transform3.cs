using System;

namespace TeklaMcp.Core
{
    /// <summary>Rotation and mirror of points ([x, y, z] mm), without Tekla types, to predict where transformed objects must be.</summary>
    internal static class Transform3
    {
        /// <summary>Rotate p about the axis through o with direction axis by deg (right-hand rule, Rodrigues).</summary>
        public static double[] Rotate(double[] p, double[] o, double[] axis, double deg)
        {
            double len = Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
            if (len < 1e-9) throw new ArgumentException("axis must not be zero");
            double kx = axis[0] / len, ky = axis[1] / len, kz = axis[2] / len;
            double a = deg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            double vx = p[0] - o[0], vy = p[1] - o[1], vz = p[2] - o[2];
            double dot = kx * vx + ky * vy + kz * vz;
            double cx = ky * vz - kz * vy, cy = kz * vx - kx * vz, cz = kx * vy - ky * vx;
            return new[]
            {
                o[0] + vx * c + cx * s + kx * dot * (1 - c),
                o[1] + vy * c + cy * s + ky * dot * (1 - c),
                o[2] + vz * c + cz * s + kz * dot * (1 - c)
            };
        }

        /// <summary>Rotate a direction vector (no translation).</summary>
        public static double[] RotateVector(double[] v, double[] axis, double deg) => Rotate(v, new[] { 0.0, 0, 0 }, axis, deg);

        /// <summary>Mirror p in the vertical plane through the XY line at (x, y) with angle deg to the X axis (Tekla MoveObjectMirror in the global plane).</summary>
        public static double[] Mirror(double[] p, double x, double y, double deg)
        {
            double a = deg * Math.PI / 180, ux = Math.Cos(a), uy = Math.Sin(a);
            double dx = p[0] - x, dy = p[1] - y;
            double along = dx * ux + dy * uy;
            return new[] { x + 2 * along * ux - dx, y + 2 * along * uy - dy, p[2] };
        }
    }
}
