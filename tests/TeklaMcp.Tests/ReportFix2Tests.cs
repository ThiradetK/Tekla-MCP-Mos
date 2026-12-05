using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tools;
using TeklaMcp.Tools.Drawing;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Tekla MCP 0.4.2 report, second part (2026-12-05): D-03, D-06/D-07, D-15, M-10. Values from spike S23 (Probe29) on Rebar-from-MCP.</summary>
    public class ReportFix2Tests
    {
        private static void Near(double[] want, double[] got) { for (int i = 0; i < 3; i++) Assert.Equal(want[i], got[i], 6); }

        [Fact]
        public void SectionLook_MatchesSpikeS23()
        {
            // F1 front view: X (0,0,1), Y (-1,0,0); top view: X (0,0,1), Y (0,1,0); cut points in view coordinates
            double[] fx = { 0, 0, 1 }, fy = { -1, 0, 0 }, tx = { 0, 0, 1 }, ty = { 0, 1, 0 };
            Near(new[] { 0.0, 0, 1 }, ViewMath.SectionLook(fx, fy, 400, 700, 400, -700));     // S1 horizontal cut, model x+: looks up (report D-03 case A)
            Near(new[] { 0.0, 0, -1 }, ViewMath.SectionLook(fx, fy, 400, -700, 400, 700));    // S2 the other order: looks down
            Near(new[] { 0.0, 0, -1 }, ViewMath.SectionLook(tx, ty, 400, -950, 400, 950));    // S3 top view along y+: looks down (case C)
            Near(new[] { 1.0, 0, 0 }, ViewMath.SectionLook(fx, fy, 1000, 0, -200, 0));       // S5 vertical cut from the top down
            Assert.Null(ViewMath.SectionLook(fx, fy, 1, 1, 1, 1));
        }

        [Fact]
        public void ModelViewAxes_PlanAndElevation_LikeTheSpikeViews()
        {
            var plan = ViewMath.Axes(new[] { 0.0, 0, -1 }, ViewMath.DefaultUp(new[] { 0.0, 0, -1 }));
            Near(new[] { 1.0, 0, 0 }, plan[0]); Near(new[] { 0.0, 1, 0 }, plan[1]);        // S23 GA / cast unit plan: X (1,0,0) Y (0,1,0)
            var elev = ViewMath.Axes(new[] { 0.0, 1, 0 }, ViewMath.DefaultUp(new[] { 0.0, 1, 0 }));
            Near(new[] { 1.0, 0, 0 }, elev[0]); Near(new[] { 0.0, 0, 1 }, elev[1]);        // S23 elevation: X (1,0,0) Y (0,0,1), look (0,1,0)
            Assert.Null(ViewMath.Axes(new[] { 0.0, 0, -1 }, new[] { 0.0, 0, 1 }));          // up parallel to look
            // the view looks along -Z of its axes
            var z = RebarMath.Cross(elev[0], elev[1]);
            Near(new[] { 0.0, 1, 0 }, new[] { -z[0], -z[1], -z[2] });
        }

        [Fact]
        public void BoxInView_IsTheModelBoxSeenFromTheView()
        {
            // plan of F1's box (5500,-750,-500)..(6500,750,300) around its centre
            var b = ViewMath.BoxInView(new[] { 5500.0, -750, -500 }, new[] { 6500.0, 750, 300 }, new[] { 6000.0, 0, -100 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 1, 0 });
            Near(new[] { -500.0, -750, -400 }, b[0]); Near(new[] { 500.0, 750, 400 }, b[1]);
            // elevation looking +y: view y = model z, view z = -model y
            var e = ViewMath.BoxInView(new[] { 5500.0, -750, -500 }, new[] { 6500.0, 750, 300 }, new[] { 6000.0, 0, -100 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 0, 1 });
            Near(new[] { -500.0, -400, -750 }, e[0]); Near(new[] { 500.0, 400, 750 }, e[1]);
        }

        [Fact]
        public void Spacings_FromBarCentres_InAnyOrder()   // report D-15
        {
            var centres = new List<double[]> { new[] { 0.0, 342, 0 }, new[] { 0.0, 0, 0 }, new[] { 0.0, 171, 0 }, new[] { 0.0, 513, 0 } };
            Assert.Equal(new[] { 171.0, 171, 171 }, RebarMath.Spacings(centres).Select(x => System.Math.Round(x, 6)).ToArray());
            Assert.Empty(RebarMath.Spacings(new List<double[]> { new[] { 1.0, 2, 3 } }));
            Assert.Empty(RebarMath.Spacings(new List<double[]> { new[] { 1.0, 2, 3 }, new[] { 1.0, 2, 3 } }));
            // the same bar positions twice (0.4.3 MCP test: 17 centres for 9 bars, min 0): one spacing per gap, no zeros
            var twice = centres.Concat(new List<double[]> { new[] { 50.0, 171.4, 0 }, new[] { 0.0, 342, 300 } }).ToList();
            Assert.Equal(new[] { 171.0, 171, 171 }, RebarMath.Spacings(twice).Select(x => System.Math.Round(x)).ToArray());
        }

        [Fact]
        public void SamePolygon_AnyStartAndOrder_WithinTolerance()   // report M-10
        {
            var a = new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 1000.0, 0, 0 }, new[] { 1000.0, 0, 800 }, new[] { 0.0, 0, 800 } };
            var b = new List<double[]> { new[] { 1000.0, 0, 800.4 }, new[] { 0.0, 0, 800 }, new[] { 0.0, 0, 0 }, new[] { 1000.0, 0, 0 } };
            Assert.True(RebarMath.SamePolygon(a, b, 1));
            Assert.False(RebarMath.SamePolygon(a, b.Take(3).ToList(), 1));
            Assert.False(RebarMath.SamePolygon(a, b.Select(p => new[] { p[0], p[1] + 5, p[2] }).ToList(), 1));
        }

        [Fact]
        public void Centroid_IsLengthWeighted()   // report M-07
        {
            var u = new List<IList<double[]>> { new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 100.0, 0, 0 }, new[] { 100.0, 0, 300 } } };
            Near(new[] { 87.5, 0, 112.5 }, RebarMath.Centroid(u));   // (100·(50,0,0) + 300·(100,0,150)) / 400
            Assert.Null(RebarMath.Centroid(new List<IList<double[]>>()));
        }

        [Fact]
        public void SizeMode_FromViewSettingsText()   // report D-04: step_6.vi has 1, MOS_marks.vi 0
        {
            Assert.Equal(1, ViewMath.SizeMode("x 1\r\nsize_mode 1\r\nsize_mode_en 0\r\n"));
            Assert.Equal(0, ViewMath.SizeMode("size_mode_en 1\nsize_mode 0\n"));
            Assert.Null(ViewMath.SizeMode("size_mode_en 1\n"));
        }

        [Fact]
        public void Schemas_OfferTheNewInputs()
        {
            var tools = DrawingTools.Create(null).ToDictionary(t => t.Name);
            var view = (JObject)tools["tekla_create_drawing_view"].InputSchema["properties"];
            Assert.Contains("model", view["kind"]["enum"].Values<string>());
            foreach (var k in new[] { "look_direction_model", "up_direction_model", "box_min_model_mm", "box_max_model_mm" }) Assert.NotNull(view[k]);
            Assert.NotNull(tools["tekla_open_drawing"].InputSchema["properties"]["show"]);
        }
    }
}
