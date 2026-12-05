using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tools.Modify;
using Xunit;

namespace TeklaMcp.Tests
{
    public class Phase19Tests
    {
        [Fact]
        public void StandsOnTop_PedestalOnTheFaceOrSetIntoIt()   // review 2026-12-06: an embedded column was missed
        {
            Assert.True(FootingRebar.StandsOnTop(300, 1500, 300));    // on the face
            Assert.True(FootingRebar.StandsOnTop(0, 3000, 300));      // set into the footing
            Assert.False(FootingRebar.StandsOnTop(-500, 300, 300));   // beside or below, ends at the face
            Assert.False(FootingRebar.StandsOnTop(302, 1500, 300));   // above the face, not touching
        }

        // ---------- C2 ----------

        [Fact]
        public void Covers_GlobalAndLocalFields()
        {
            var (cs, c) = RebarCovers.Parse(JObject.Parse("{coordinate_system:'global', top_mm:50, bottom_mm:75, sides_mm:40}"));
            Assert.Equal("global", cs);
            Assert.Equal(new Dictionary<string, double> { ["top"] = 50, ["bottom"] = 75, ["sides"] = 40 }, c);
            Assert.Equal(1, RebarCovers.CoordValue("local"));
            Assert.Equal(0, RebarCovers.CoordValue("global"));
            Assert.Equal("__CovThickStart", RebarCovers.Uda("start"));
            Assert.Equal("__CovThickSides", RebarCovers.Uda("sides"));
            var (_, l) = RebarCovers.Parse(JObject.Parse("{coordinate_system:'local', front_mm:41, end_mm:44}"));
            Assert.Equal(2, l.Count);
        }

        [Theory]
        [InlineData("{coordinate_system:'global', front_mm:40}", "front_mm is not used")]
        [InlineData("{coordinate_system:'local', sides_mm:40}", "sides_mm is not used")]
        [InlineData("{coordinate_system:'global'}", "at least one")]
        [InlineData("{coordinate_system:'both', top_mm:40}", "coordinate_system")]
        [InlineData("{coordinate_system:'global', top_mm:-1}", "0-1000")]
        public void Covers_Refused(string json, string why)
        {
            var e = Assert.Throws<ArgumentException>(() => RebarCovers.Parse(JObject.Parse(json)));
            Assert.Contains(why, e.Message);
        }

        // ---------- C3 ----------

        [Fact]
        public void Column_TakesSizesWithoutProfile()
        {
            var t = WriteTools.Create(null).First(x => x.Name == "tekla_create_column");
            var req = t.InputSchema["required"].Values<string>().ToList();
            Assert.DoesNotContain("profile", req);
            Assert.NotNull(t.InputSchema["properties"]["size_x_mm"]);
            Assert.NotNull(t.InputSchema["properties"]["size_y_mm"]);
        }

        // ---------- C4 ----------

        [Fact]
        public void RebarName_FromGradePrefix()
        {
            var map = new Dictionary<string, string> { ["SD"] = "DB", ["SR"] = "RB", ["SD5"] = "X" };
            Assert.Equal("DB", (string)RebarNames.Apply(JObject.Parse("{grade:'SD40'}"), map)["name"]);
            Assert.Equal("RB", (string)RebarNames.Apply(JObject.Parse("{grade:'sr24'}"), map)["name"]);
            Assert.Equal("X", (string)RebarNames.Apply(JObject.Parse("{grade:'SD50'}"), map)["name"]);   // longest prefix
            Assert.Equal("MINE", (string)RebarNames.Apply(JObject.Parse("{grade:'SD40', name:'MINE'}"), map)["name"]);
            Assert.Null(RebarNames.Apply(JObject.Parse("{grade:'B500'}"), map)["name"]);
            Assert.Null(RebarNames.Apply(JObject.Parse("{grade:'SD40'}"), null)["name"]);
            var p = JObject.Parse("{grade:'SD40'}"); RebarNames.Apply(p, map); Assert.Null(p["name"]);      // input unchanged
        }

        [Fact]
        public void RebarName_WarnsOnDigits()
        {
            Assert.Contains("DB12", RebarNames.Warning("DB12"));
            Assert.Null(RebarNames.Warning("DB"));
            Assert.Null(RebarNames.Warning(null));
        }

        [Fact]
        public void Settings_ReadsTheMap()
        {
            string f = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(f, "{\"rebarNameByGradePrefix\": {\"SD\": \"DB\"}}");
                Assert.Equal("DB", Settings.Load(f).RebarNameByGradePrefix["SD"]);
                Assert.Empty(new Settings().RebarNameByGradePrefix);
            }
            finally { System.IO.File.Delete(f); }
        }

        // ---------- C1 ----------

        // Rebar-from-MCP F1: 1000 x 1500 x 800 at (0,0), Z -500..300; DB20 (actual 22), R 60, cover 50, modifier 100 mm from the bar end.
        private static readonly FootingRebar.Box F1 = new FootingRebar.Box { X0 = -500, X1 = 500, Y0 = -750, Y1 = 750, Zb = -500, Zt = 300 };

        [Fact]
        public void Footing_PlanMatchesTheRequestFormulas()
        {
            var l = FootingRebar.Plan(F1, 50, 22, 60, "x", 100).ToDictionary(x => x.Name);
            Assert.Equal(4, l.Count);
            var bo = l["bottom_outer"];
            Assert.Equal("x", bo.Direction); Assert.Equal(50, bo.Cover); Assert.Equal(-439, bo.CentreZ, 6);
            Assert.Equal(618, bo.HookLength, 6);                              // (300 − 50) − (−439 + 60 + 11)
            Assert.Equal(new[] { -439.0, -750, -500 }, bo.Contour[0]);
            Assert.Equal(new[] { 439.0, 750, -500 }, bo.Contour[2]);
            Assert.Equal(new[] { 0.0, -689, -500 }, bo.Guideline[0]);
            Assert.Equal(new[] { 0.0, 689, -500 }, bo.Guideline[1]);
            Assert.Equal(new[] { -339.0, -750, -500 }, bo.Modifiers[0][0]);
            Assert.Equal(new[] { 339.0, 750, -500 }, bo.Modifiers[1][1]);
            var bi = l["bottom_inner"];
            Assert.Equal("y", bi.Direction); Assert.Equal(72, bi.Cover); Assert.Equal(-417, bi.CentreZ, 6); Assert.Equal(596, bi.HookLength, 6);
            Assert.Equal(new[] { -500.0, -689, -500 }, bi.Contour[0]);
            Assert.Equal(new[] { -439.0, 0, -500 }, bi.Guideline[0]);
            var to = l["top_outer"];
            Assert.Equal(239, to.CentreZ, 6); Assert.Equal(618, to.HookLength, 6);   // (239 − 60 − 11) − (−500 + 50)
            Assert.Equal(300, to.Contour[0][2]);
            Assert.Equal(596, l["top_inner"].HookLength, 6);
        }

        [Fact]
        public void Footing_OuterDirectionY_SwapsLayers()
        {
            var l = FootingRebar.Plan(F1, 50, 22, 60, "y", 100).ToDictionary(x => x.Name);
            Assert.Equal("y", l["bottom_outer"].Direction); Assert.Equal("x", l["top_inner"].Direction);
            Assert.Equal(new[] { -500.0, -689, -500 }, l["bottom_outer"].Contour[0]);
        }

        [Fact]
        public void Footing_WarnsTheExpectedClashes()
        {
            var layers = FootingRebar.Plan(F1, 50, 22, 60, "x", 100);
            var w = FootingRebar.Warnings(F1, layers, 50, 22, 60);
            Assert.Contains(w, x => x.Contains("bottom_outer and top_outer lie in the same vertical lines"));
            Assert.Contains(w, x => x.Contains("bottom_inner and top_inner lie in the same vertical lines"));
            Assert.Contains(w, x => x.StartsWith("Bends of bottom_outer cross the edge bars of bottom_inner") && x.Contains("15.3"));
            Assert.Contains(w, x => x.StartsWith("Bends of top_outer cross the edge bars of top_inner"));
            Assert.DoesNotContain(w, x => x.StartsWith("Bends of bottom_inner"));
        }

        [Fact]
        public void Footing_BendGap()
        {
            Assert.Equal(15.27, FootingRebar.BendGap(61, 61, 60, 11, 61, 83), 2);   // sqrt(71² + 49²) − 71
            Assert.Equal(46.0, FootingRebar.BendGap(61, 83, 60, 11, 61, 61), 1);    // sqrt(71² + 93²) − 71
            Assert.Equal(100, FootingRebar.BendGap(0, 0, 10, 0, 110, 0), 6);       // beyond the arc: distance to its bar end
        }

        [Fact]
        public void Footing_ShortHooks()
        {
            var l = FootingRebar.Plan(F1, 50, 22, 60, "x", 100);   // hooks 618 (outer) and 596 (inner)
            Assert.Empty(FootingRebar.ShortHooks(l, 596));
            var w = FootingRebar.ShortHooks(l, 600);
            Assert.Equal(2, w.Count);
            Assert.All(w, x => Assert.Contains("_inner is 596 mm", x));
        }

        [Theory]
        [InlineData(50, 22, 60, 500, "modifier_inset_mm")]
        [InlineData(350, 22, 60, 100, "hook length")]
        public void Footing_Refused(double c, double d, double r, double inset, string why)
        {
            var e = Assert.Throws<ArgumentException>(() => FootingRebar.Plan(F1, c, d, r, "x", inset));
            Assert.Contains(why, e.Message);
        }

        [Fact]
        public void Footing_ToolSchema()
        {
            var t = WriteTools.Create(null).First(x => x.Name == "tekla_create_footing_rebar");
            var req = t.InputSchema["required"].Values<string>().ToList();
            foreach (var k in new[] { "cover_mm", "outer_direction", "spacing_mm", "hook_radius_mm", "modifier_inset_mm" }) Assert.Contains(k, req);
            Assert.Null(t.InputSchema["properties"]["_required_cover_mm"]);
            Assert.NotNull(WriteTools.Create(null).FirstOrDefault(x => x.Name == "tekla_set_rebar_set_covers"));
        }
    }
}
