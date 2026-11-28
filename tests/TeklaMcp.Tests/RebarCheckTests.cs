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
            // bottom bar 25 mm from the ends: end faces give 25 - 7 = 18 mm; bottom gives 32 - 7 = 25 mm
            var bar = new List<double[]> { new[] { 25.0, -50, -468 }, new[] { 5975.0, -50, -468 } };
            Assert.Equal(18, RebarMath.CoverToFaces(bar, 14, Box()).Value, 6);
            // a bar that dips to 10 mm from the bottom in the middle (vertex) is caught
            var dip = new List<double[]> { new[] { 1000.0, 0, -460 }, new[] { 3000.0, 0, -483 }, new[] { 5000.0, 0, -460 } };
            Assert.Equal(10, RebarMath.CoverToFaces(dip, 14, Box()).Value, 6);
        }

        [Fact]
        public void CoverToFaces_IgnoresPointsOutsideThePart()
        {
            var normals = new List<double[]> { new[] { 0.0, 0, -1 }, new[] { 0.0, 0, 1 }, new[] { 0.0, -1, 0 }, new[] { 0.0, 1, 0 }, new[] { -1.0, 0, 0 }, new[] { 1.0, 0, 0 } };
            // starter bar: 80 mm above the bottom inside, then 400 mm out through the top face
            var starter = new List<double[]> { new[] { 3000.0, 0, -420 }, new[] { 3000.0, 0, 400 } };
            // inside part: side faces give 150 - 7; the bar end 80 mm above the bottom gives the end cover 80 - 7 = 73; the exit through the top is not a cover
            Assert.Equal(73, RebarMath.CoverToFaces(starter, 14, Box(), 50, normals).Value, 6);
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
    }
}
