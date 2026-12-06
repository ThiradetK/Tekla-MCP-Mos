using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Modify;
using Xunit;

namespace TeklaMcp.Tests
{
    public class RebarTests
    {
        // Bottom face of a 500*300 beam from x 0..6000 (y -150..150, z = -500), as in spike S9.
        private static readonly IList<double[]> Bottom = new List<double[]> { new[] { 0.0, -150, -500 }, new[] { 6000.0, -150, -500 }, new[] { 6000.0, 150, -500 }, new[] { 0.0, 150, -500 } };

        [Fact]
        public void Cover_IsDistanceToBarSurface()
        {
            // Spike S9: size 12 has a 14 mm diameter; centre 32 mm above the face -> 25 mm cover.
            var bars = new List<(IList<double[]>, double)> { (new List<double[]> { new[] { 25.0, -50, -468 }, new[] { 5975.0, -50, -468 } }, 14) };
            Assert.Equal(25, RebarMath.Cover(Bottom, bars).Value, 6);
        }

        [Fact]
        public void Cover_TakesClosestBarPoint()
        {
            var stirrup = new List<(IList<double[]>, double)>
            {
                (new List<double[]> { new[] { 1000.0, -118, -468 }, new[] { 1000.0, 118, -468 }, new[] { 1000.0, 118, -32 }, new[] { 1000.0, -118, -32 } }, 14),
                (new List<double[]> { new[] { 2000.0, 0, -470 } }, 14)
            };
            Assert.Equal(23, RebarMath.Cover(Bottom, stirrup).Value, 6);
            Assert.Null(RebarMath.Cover(Bottom, new List<(IList<double[]>, double)>()));
        }

        [Fact]
        public void Cover_IgnoresTheTipOfTheNextLeg()
        {
            // Report 0.4.5 item 2 (Rebar-from-MCP): open stirrup without hooks, d 8, all legs at cover 30 in a 200 wide beam (y -100..100, z -500..0).
            // The last leg (y = -66) runs down to a tip at z -474 (26 from the bottom); the bottom leg itself is at z -466 -> cover 30, not 26.
            var open = new List<(IList<double[]>, double)>
            {
                (new List<double[]> { new[] { 1000.0, -74, -466 }, new[] { 1000.0, 66, -466 }, new[] { 1000.0, 66, -34 }, new[] { 1000.0, -66, -34 }, new[] { 1000.0, -66, -474 } }, 8)
            };
            Assert.Equal(30, RebarMath.Cover(Bottom.Select(p => new[] { p[0], p[1] * 100 / 150, p[2] }).ToList(), open).Value, 6);
        }

        [Fact]
        public void Flatness_DetectsNonPlanarFaces()
        {
            Assert.Equal(0, RebarMath.MaxOffPlane(Bottom), 6);
            var bent = Bottom.Select(p => (double[])p.Clone()).ToList(); bent[2][2] = -480;
            Assert.True(RebarMath.MaxOffPlane(bent) > 1);
            Assert.True(double.IsPositiveInfinity(RebarMath.MaxOffPlane(new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 2.0, 0, 0 } })));
        }

        [Fact]
        public void Guidelines_AreNormalizedAndValidated()
        {
            var g = new JArray(new JObject
            {
                ["curve_mm"] = new JArray(new JArray(0, -150, -500), new JArray(0, 150, -500)),
                ["start_offset_mm"] = 0, ["end_offset_mm"] = 0, ["end_offset_type"] = "MINIMUM",
                ["zones"] = new JArray(new JObject { ["spacing_mm"] = 50, ["spacing_type"] = "Exact", ["length"] = 100, ["length_type"] = "relative" })
            });
            var n = TeklaRebar.Guidelines(g);
            Assert.Equal("exact", (string)n[0]["start_offset_type"]);   // default, not a design value
            Assert.Equal("minimum", (string)n[0]["end_offset_type"]);
            Assert.Equal("exact", (string)n[0]["zones"][0]["spacing_type"]);
            ((JObject)g[0]).Remove("start_offset_mm");
            Assert.Contains("start_offset_mm is required", Assert.Throws<TeklaException>(() => TeklaRebar.Guidelines(g)).Message);
            ((JObject)g[0])["start_offset_mm"] = 0; g[0]["zones"][0]["spacing_mm"] = 0;
            Assert.Throws<TeklaException>(() => TeklaRebar.Guidelines(g));
        }

        [Fact]
        public void Match_ComparesEveryGivenValue()
        {
            var mism = new JArray();
            var expected = new JObject { ["size"] = "12", ["curve_mm"] = new JArray(new JArray(0, 0, 0)), ["hook"] = new JObject { ["length_mm"] = 200 } };
            TeklaRebar.Match(expected, new JObject { ["size"] = "12", ["curve_mm"] = new JArray(new JArray(0.3, 0, 0)), ["hook"] = new JObject { ["length_mm"] = 200.2, ["angle_deg"] = 90 } }, "", mism);
            Assert.Empty(mism);
            TeklaRebar.Match(expected, new JObject { ["size"] = "16", ["curve_mm"] = new JArray(), ["hook"] = new JObject { ["length_mm"] = 150 } }, "", mism);
            Assert.Equal(3, mism.Count);
        }

        [Fact]
        public void Tools_SetIsDefaultKindAndNewToolsAreBatchSteps()
        {
            var tools = WriteTools.Create(null).ToList();
            var rebar = tools.Single(t => t.Name == "tekla_create_rebar");
            var required = ((JArray)rebar.InputSchema["required"]).Values<string>().ToList();
            Assert.DoesNotContain("kind", required);          // existing calls with kind still work; default is set
            Assert.DoesNotContain("points_mm", required);
            Assert.Contains("set", rebar.InputSchema["properties"]["kind"]["enum"].Values<string>());
            foreach (var n in new[] { "tekla_create_rebar_end_detail", "tekla_create_rebar_splitter", "tekla_create_rebar_property_modifier", "tekla_create_rebar_set_addition" })
            {
                Assert.Contains(tools, t => t.Name == n);
                Assert.Contains(n, WriteTools.BatchStepNames);
                Assert.Contains(n, BatchTool.CreatingTools);   // {{stepN.guid}} may refer to them
            }
            Assert.Contains("contour_mm", ((JArray)rebar.InputSchema["properties"]["leg_faces"]["items"]["required"]).Values<string>());   // cover_mm: required only for from_legface_bar_edge (report 0.4.5 item 1)
        }
    }
}
