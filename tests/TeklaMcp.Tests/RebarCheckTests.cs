using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tools.Modify;
using Xunit;

namespace TeklaMcp.Tests
{
    public class RebarCheckTests
    {
        // Box 6000 x 300 x 500 (x 0..6000, y -150..150, z -500..0) as 6 faces.
        private static IList<IList<double[]>> Box()
        {
            double x0 = 0, x1 = 6000, y0 = -150, y1 = 150, z0 = -500, z1 = 0;
            IList<double[]> F(params double[][] p) => p.ToList();
            return new List<IList<double[]>>
            {
                F(new[] { x0, y0, z0 }, new[] { x1, y0, z0 }, new[] { x1, y1, z0 }, new[] { x0, y1, z0 }),
                F(new[] { x0, y0, z1 }, new[] { x1, y0, z1 }, new[] { x1, y1, z1 }, new[] { x0, y1, z1 }),
                F(new[] { x0, y0, z0 }, new[] { x1, y0, z0 }, new[] { x1, y0, z1 }, new[] { x0, y0, z1 }),
                F(new[] { x0, y1, z0 }, new[] { x1, y1, z0 }, new[] { x1, y1, z1 }, new[] { x0, y1, z1 }),
                F(new[] { x0, y0, z0 }, new[] { x0, y1, z0 }, new[] { x0, y1, z1 }, new[] { x0, y0, z1 }),
                F(new[] { x1, y0, z0 }, new[] { x1, y1, z0 }, new[] { x1, y1, z1 }, new[] { x1, y0, z1 })
            };
        }

        [Fact]
        public void FaceDistance_OnlyWhenProjectingInside()
        {
            var bottom = Box()[0];
            Assert.Equal(32, RebarMath.FaceDistance(new[] { 1000.0, 0, -468 }, bottom).Value, 6);
            Assert.Null(RebarMath.FaceDistance(new[] { 7000.0, 0, -468 }, bottom));      // beyond the end of the face
            Assert.Equal(32, RebarMath.FaceDistance(new[] { 6000.0, 150, -468 }, bottom).Value, 6); // on the boundary
        }

        [Fact]
        public void CoverToFaces_FindsClosestFaceAlongTheBar()
        {
            // bottom bar tips 20 mm from the end faces: tip cover 20 (spike S18: no bar radius at a straight tip); bottom gives 32 - 7 = 25 mm
            var bar = new List<double[]> { new[] { 20.0, -50, -468 }, new[] { 5980.0, -50, -468 } };
            Assert.Equal(20, RebarMath.CoverToFaces(bar, 14, Box()).Value, 6);
            var detail = RebarMath.CoverDetail(bar, 14, Box());
            Assert.Equal(20.0, detail.at[0], 6);   // at the start tip
            Assert.Equal(4, detail.face);           // the x = 0 end face
            // a bar that dips to 10 mm from the bottom in the middle (vertex) is caught
            var dip = new List<double[]> { new[] { 1000.0, 0, -460 }, new[] { 3000.0, 0, -483 }, new[] { 5000.0, 0, -460 } };
            Assert.Equal(10, RebarMath.CoverToFaces(dip, 14, Box()).Value, 6);
        }

        [Fact]
        public void CoverDetail_PerFaceDirection()   // report M-04
        {
            var normals = new List<double[]> { new[] { 0.0, 0, -1 }, new[] { 0.0, 0, 1 }, new[] { 0.0, -1, 0 }, new[] { 0.0, 1, 0 }, new[] { -1.0, 0, 0 }, new[] { 1.0, 0, 0 } };
            Assert.Equal(new[] { "bottom", "top", "side", "side", "side", "side" }, normals.Select(RebarMath.FaceDirection).ToArray());
            // bar along x, 82 mm above the bottom (cover 75), 57 mm from the y = -150 side (cover 50), tips 50 from the end faces
            var bar = new List<double[]> { new[] { 50.0, -93, -418 }, new[] { 5950.0, -93, -418 } };
            double? Dir(string d) => RebarMath.CoverDetail(bar, 14, Box(), 50, normals, null, i => RebarMath.FaceDirection(normals[i]) == d).cover;
            Assert.Equal(75, Dir("bottom").Value, 6);
            Assert.Equal(50, Dir("side").Value, 6);
            Assert.Equal(418 - 7, Dir("top").Value, 6);
            Assert.Equal(50, RebarMath.CoverToFaces(bar, 14, Box(), 50, normals).Value, 6);   // without a filter: the smallest of all
        }

        [Fact]
        public void CoverToFaces_IgnoresPointsOutsideThePart()
        {
            var normals = new List<double[]> { new[] { 0.0, 0, -1 }, new[] { 0.0, 0, 1 }, new[] { 0.0, -1, 0 }, new[] { 0.0, 1, 0 }, new[] { -1.0, 0, 0 }, new[] { 1.0, 0, 0 } };
            // starter bar: 80 mm above the bottom inside, then 400 mm out through the top face
            var starter = new List<double[]> { new[] { 3000.0, 0, -420 }, new[] { 3000.0, 0, 400 } };
            // inside part: side faces give 150 - 7; the bar tip 80 mm above the bottom gives the end cover 80 (spike S18: a tip has no radius); the exit through the top is not a cover
            Assert.Equal(80, RebarMath.CoverToFaces(starter, 14, Box(), 50, normals).Value, 6);
            var straightUp = new List<double[]> { new[] { 3000.0, 0, -600 }, new[] { 3000.0, 0, 400 } };   // passes right through: only side cover
            Assert.Equal(143, RebarMath.CoverToFaces(straightUp, 14, Box(), 50, normals).Value, 6);
        }

        [Fact]
        public void FaceDistance_OpeningIsNotSurface()
        {
            var top = Box()[1];   // z = 0
            IList<IList<double[]>> hole = new List<IList<double[]>> { new List<double[]> { new[] { 2000.0, -50, 0 }, new[] { 4000.0, -50, 0 }, new[] { 4000.0, 50, 0 }, new[] { 2000.0, 50, 0 } } };
            Assert.Null(RebarMath.SignedFaceDistance(new[] { 3000.0, 0, -40 }, top, null, hole));                       // over the opening
            Assert.Equal(40, RebarMath.SignedFaceDistance(new[] { 1000.0, 0, -40 }, top, null, hole).Value, 6);          // beside it
            Assert.Equal(40, RebarMath.SignedFaceDistance(new[] { 2000.0, 0, -40 }, top, null, hole).Value, 6);          // on the opening edge
            var faces = Box(); var holes = faces.Select(f => (IList<IList<double[]>>)new List<IList<double[]>>()).ToList(); holes[1] = hole;
            var bar = new List<double[]> { new[] { 2500.0, 0, -40 }, new[] { 3500.0, 0, -40 } };   // runs under the opening only
            Assert.Equal(143, RebarMath.CoverToFaces(bar, 14, faces, 50, null, holes).Value, 6);    // top face does not count; sides 150 - 7
        }

        [Fact]
        public void Sample_KeepsVerticesAndStep()
        {
            var s = RebarMath.Sample(new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 100.0, 0, 0 } }, 30);
            Assert.Equal(new[] { 0.0, 30, 60, 90, 100 }, s.Select(p => p[0]));
        }

        [Fact]
        public void Tools_Phase11AreRegistered()
        {
            var tools = WriteTools.Create(null).ToList();
            foreach (var n in new[] { "tekla_create_rebar_mesh", "tekla_create_rebar_splice" })
            {
                Assert.Contains(tools, t => t.Name == n);
                Assert.Contains(n, BatchTool.CreatingTools);
            }
            var mesh = tools.Single(t => t.Name == "tekla_create_rebar_mesh").InputSchema;
            Assert.Contains("on_plane_offsets_mm", ((JArray)mesh["required"]).Values<string>());   // cover only from the caller
            var rebar = tools.Single(t => t.Name == "tekla_create_rebar").InputSchema["properties"];
            foreach (var k in new[] { "start_hook", "end_offset", "exclude_type", "spacing_type", "numbering_series", "on_plane_offsets_mm" }) Assert.NotNull(rebar[k]);
            var reads = TeklaMcp.Tools.Query.QueryTools.Create(null).ToList();
            Assert.Contains("min_cover_mm", ((JArray)reads.Single(t => t.Name == "tekla_check_rebar").InputSchema["required"]).Values<string>());
        }
        // ===== Phase 18 (spike S18 values, PLAN 11.2.2) =====

        [Theory]
        [InlineData(892.4, 175, 5)]   // fraction 0.0994: rounded down
        [InlineData(892.5, 175, 6)]   // fraction 0.1: one more space
        [InlineData(875, 175, 5)]     // exact
        [InlineData(510, 100, 6)]
        [InlineData(509, 100, 5)]
        [InlineData(50, 175, 1)]      // shorter than one space
        public void TargetSpaces_MatchesTekla(double span, double s, int spaces) => Assert.Equal(spaces, RebarMath.TargetSpaces(span, s));

        [Fact]
        public void CoverDetail_HookLegUsesBarRadius()
        {
            // bottom bar with an up-going leg at x = 5939 (centre 61 from the end face, d 22): leg cover = 61 - 11 = 50; leg tip 100 below the top
            var bar = new List<double[]> { new[] { 61.0, 0, -439 }, new[] { 5939.0, 0, -439 }, new[] { 5939.0, 0, -100 } };
            Assert.Equal(50, RebarMath.CoverToFaces(bar, 22, Box()).Value, 6);
        }

        [Fact]
        public void LegWidths_StirrupAndU()
        {
            var b = Box();   // bottom 0, top 1, side y- 2, side y+ 3
            var loop = new List<IList<double[]>> { b[0], b[3], b[1], b[2] };
            var w = RebarMath.LegWidths(loop, new double[] { 40, 40, 40, 40 }, 14, true);
            Assert.Equal(4, w.Count);
            Assert.Equal(300 - 80 - 14, w.Single(x => x.face == 0).width, 6);   // bottom leg between the two sides
            Assert.Equal(500 - 80 - 14, w.Single(x => x.face == 1).width, 6);   // side leg between bottom and top
            var u = RebarMath.LegWidths(new List<IList<double[]>> { b[2], b[0], b[3] }, new double[] { 40, 50, 40 }, 14, false);
            Assert.Single(u);
            Assert.Equal(1, u[0].face);
        }

        [Fact]
        public void TrimAlong_MovesOnlyTheEnds()
        {
            var face = Box()[0];   // x 0..6000
            var t = RebarMath.TrimAlong(face, new[] { 1.0, 0, 0 }, 50, 5939);
            Assert.Equal(new[] { 50.0, 5939, 5939, 50 }, t.Select(p => p[0]).ToArray());
            Assert.Equal(face.Select(p => p[1]).ToArray(), t.Select(p => p[1]).ToArray());
        }

        [Fact]
        public void SpacingPrediction_WarnsWhenSpacingGrows()
        {
            JObject G(double width, string type) => new JObject
            {
                ["curve_mm"] = new JArray(new JArray(0.0, 0.0, 0.0), new JArray(0.0, width, 0.0)), ["start_offset_mm"] = 61.0, ["end_offset_mm"] = 61.0,
                ["start_offset_type"] = "exact", ["end_offset_type"] = "exact",
                ["zones"] = new JArray(new JObject { ["spacing_mm"] = 175.0, ["spacing_type"] = type, ["length"] = 100.0, ["length_type"] = "relative" })
            };
            var warnings = new JArray();
            var p = TeklaMcp.Tekla.TeklaRebar.SpacingPrediction(new JArray(G(1000, "target"), G(1014.4, "target"), G(1000, "exact")), warnings);
            Assert.Equal(6, (int)p[0]["bars"]);            // 878 / 175 = 5.017 -> 5 spaces, 175.6 mm
            Assert.Equal(175.6, (double)p[0]["spacing_mm"], 1);
            Assert.Equal(6, (int)p[1]["bars"]);            // 892.4 -> 5 spaces of 178.5 mm
            Assert.False((bool)p[2]["predicted"]);
            Assert.Equal(2, warnings.Count);
        }
    }
}
