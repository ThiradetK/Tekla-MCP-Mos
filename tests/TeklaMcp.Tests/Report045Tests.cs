using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tools.Modify;
using TeklaMcp.Tools.Query;
using TeklaMcp.Tools.Validation;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Report "รายงานถึงผู้พัฒนา Tekla MCP ข้อที่ควรแก้ (0.4.5)", items 1-5.</summary>
    public class Report045Tests
    {
        [Fact]
        public void Pack_KeepsTouchingUnitsTogetherWithinTheLimit()
        {
            // 0-1-2 touch in a chain, 3-4 touch; 400 bars each, limit 1000
            var r = ClashRounds.Pack(new[] { 400, 400, 400, 400, 400 }, new[] { (0, 1), (1, 2), (3, 4) }, 1000);
            Assert.Equal(r[0], r[1]);
            Assert.NotEqual(r[1], r[2]);              // 1200 > 1000
            Assert.Equal(r[3], r[4]);
            foreach (var g in r.GroupBy(x => x)) Assert.True(g.Count() * 400 <= 1000);
        }

        [Fact]
        public void Pack_BfsOrderAndRefusal()
        {
            // 0 touches 3 only: BFS takes 0, 3 first, so they share round 0
            var r = ClashRounds.Pack(new[] { 600, 600, 600, 300 }, new[] { (0, 3) }, 1000);
            Assert.Equal(r[0], r[3]);
            Assert.Equal(3, r.Distinct().Count());
            Assert.Throws<ArgumentException>(() => ClashRounds.Pack(new[] { 1001 }, new (int, int)[0], 1000));
            Assert.Empty(ClashRounds.Pack(new int[0], new (int, int)[0], 1000));
        }

        [Fact]
        public void ByPair_GroupsBothOrders()
        {
            JObject O(string cls, string name) => new JObject { ["type"] = "RebarSet", ["class"] = cls, ["name"] = name };
            var rows = new[]
            {
                new JObject { ["type"] = "clash", ["object1"] = O("9", "DB"), ["object2"] = O("11", "RB"), ["same_father"] = true },
                new JObject { ["type"] = "clash", ["object1"] = O("11", "RB"), ["object2"] = O("9", "DB"), ["same_father"] = true },
                new JObject { ["type"] = "isinside", ["object1"] = O("9", "DB"), ["object2"] = O("11", "RB"), ["same_father"] = false },
                new JObject { ["type"] = "clash", ["object1"] = O("9", "DB"), ["object2"] = O("9", "DB"), ["same_father"] = null }
            };
            var g = ClashRounds.ByPair(rows);
            Assert.Equal(2, g.Count);
            Assert.Equal("RebarSet/11/RB × RebarSet/9/DB", (string)g[0]["pair"]);
            Assert.Equal(3, (int)g[0]["count"]);
            Assert.Equal(2, (int)g[0]["same_father"]);
            Assert.Equal(2, (int)g[0]["types"]["clash"]);
            Assert.Equal(0, (int)g[1]["same_father"]);
        }

        [Fact]
        public void Schemas_NewArguments()
        {
            var rebar = WriteTools.Create(null).First(x => x.Name == "tekla_create_rebar");
            var face = rebar.InputSchema["properties"]["leg_faces"]["items"];
            Assert.NotNull(face["properties"]["offset_type"]);
            Assert.NotNull(face["properties"]["additional_offset_mm"]);
            Assert.DoesNotContain("cover_mm", face["required"].Values<string>());
            var details = QueryTools.Create(null).First(x => x.Name == "tekla_get_rebar_details");
            Assert.NotNull(details.InputSchema["properties"]["guids"]);
            Assert.NotNull(QueryTools.Create(null).First(x => x.Name == "tekla_find_objects").InputSchema["properties"]["father_part_guids"]);
            var clash = ValidationTools.Create(null, new Settings()).First(x => x.Name == "tekla_clash_check");
            Assert.NotNull(clash.InputSchema["properties"]["auto_split"]);
            Assert.NotNull(clash.InputSchema["properties"]["summary_only"]);
        }
    }
}
