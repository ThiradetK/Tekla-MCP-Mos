using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TeklaMcp.Core
{
    /// <summary>Speed-up report item 5: views off the sheet and views that overlap, from view frames in sheet mm.</summary>
    internal static class DrawingLayout
    {
        internal struct Frame
        {
            public string Key; public double X0, Y0, X1, Y1;
            public Frame(string key, double x0, double y0, double x1, double y1) { Key = key; X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
        }

        /// <summary>Tolerance in sheet mm: touching frames and frames on the sheet edge are fine.</summary>
        private const double Tol = 0.5;

        public static List<string> Warnings(double sheetW, double sheetH, IList<Frame> frames)
        {
            var w = new List<string>();
            foreach (var f in frames)
                if (f.X0 < -Tol || f.Y0 < -Tol || f.X1 > sheetW + Tol || f.Y1 > sheetH + Tol)
                    w.Add("view " + f.Key + " is not completely on the sheet (" + R(sheetW) + " x " + R(sheetH) + " mm): frame " + Box(f) + ".");
            w.AddRange(Overlaps(frames, "views"));
            return w;
        }

        /// <summary>Pairs of frames that overlap by more than the tolerance; touching frames are fine.</summary>
        public static List<string> Overlaps(IList<Frame> frames, string what)
        {
            var w = new List<string>();
            for (int i = 0; i < frames.Count; i++)
                for (int j = i + 1; j < frames.Count; j++)
                {
                    double dx = Math.Min(frames[i].X1, frames[j].X1) - Math.Max(frames[i].X0, frames[j].X0);
                    double dy = Math.Min(frames[i].Y1, frames[j].Y1) - Math.Max(frames[i].Y0, frames[j].Y0);
                    if (dx > Tol && dy > Tol)
                        w.Add(what + " " + frames[i].Key + " and " + frames[j].Key + " overlap by " + R(dx) + " x " + R(dy) + " mm (frames " + Box(frames[i]) + " and " + Box(frames[j]) + ").");
                }
            return w;
        }

        /// <summary>
        /// Speed-up report item 2: mark centres in a column beside the content (x range lo..hi), gap apart. Marks keep the order of their leader
        /// heights (top first, ties in the given order); each sits as close to its leader height as the marks above allow, then the column moves up
        /// so that on average the marks sit at their leader heights. One unit for all values (view mm). Leaders can still cross when they start far
        /// apart in x and marks are pushed away from their leader heights: see Crossings.
        /// </summary>
        public static List<(double x, double y)> Column(IList<(double leaderY, double w, double h)> marks, bool right, double lo, double hi, double gap)
        {
            var y = new double[marks.Count];
            double bottom = double.PositiveInfinity;
            foreach (var i in Enumerable.Range(0, marks.Count).OrderByDescending(i => marks[i].leaderY))
            {
                y[i] = Math.Min(marks[i].leaderY, bottom - gap - marks[i].h / 2);
                bottom = y[i] - marks[i].h / 2;
            }
            double up = marks.Count == 0 ? 0 : marks.Average(m => m.leaderY) - y.Average();
            return Enumerable.Range(0, marks.Count).Select(i => (right ? hi + gap + marks[i].w / 2 : lo - gap - marks[i].w / 2, y[i] + up)).ToList();
        }

        /// <summary>Pairs of line segments (leader lines) that cross; segments that only touch at an end are fine.</summary>
        public static List<string> Crossings(IList<(string key, double x0, double y0, double x1, double y1)> s)
        {
            double Side(double ax, double ay, double bx, double by, double px, double py) => (bx - ax) * (py - ay) - (by - ay) * (px - ax);
            var w = new List<string>();
            for (int i = 0; i < s.Count; i++)
                for (int j = i + 1; j < s.Count; j++)
                {
                    var a = s[i]; var b = s[j];
                    if (Side(a.x0, a.y0, a.x1, a.y1, b.x0, b.y0) * Side(a.x0, a.y0, a.x1, a.y1, b.x1, b.y1) < 0 &&
                        Side(b.x0, b.y0, b.x1, b.y1, a.x0, a.y0) * Side(b.x0, b.y0, b.x1, b.y1, a.x1, a.y1) < 0)
                        w.Add("the leader lines of " + a.key + " and " + b.key + " cross; move one of the marks with tekla_modify_drawing_objects.");
                }
            return w;
        }

        public static string Box(Frame f) => "[" + R(f.X0) + ", " + R(f.Y0) + "] - [" + R(f.X1) + ", " + R(f.Y1) + "]";
        private static string R(double v) => Math.Round(v, 1).ToString("0.#", CultureInfo.InvariantCulture);
    }
}
