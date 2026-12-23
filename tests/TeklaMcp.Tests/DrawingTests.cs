using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Drawing;
using Xunit;

namespace TeklaMcp.Tests
{
    public class DrawingTests
    {
        [Fact]
        public void DrawingId_IsTypeMarkAndCreationTime() =>
            Assert.Equal("cast_unit|[PF.13 - 1]|20261124224847", TeklaDrawing.Id("cast_unit", "[PF.13 - 1]", new DateTime(2026, 11, 24, 22, 48, 47)));

        [Fact]
        public void Tools_HaveExpectedLevels()
        {
            var tools = DrawingTools.Create(null).ToList();
            Assert.Equal(22, tools.Count);
            string[] read = { "tekla_list_drawings", "tekla_get_drawing", "tekla_open_drawing", "tekla_get_drawing_objects", "tekla_check_drawing_marks" };
            string[] destructive = { "tekla_delete_drawings", "tekla_delete_drawing_objects", "tekla_modify_drawing_view", "tekla_close_drawing" };
            Assert.All(tools, t =>
            {
                Assert.StartsWith("tekla_", t.Name);
                var expected = read.Contains(t.Name) ? ToolLevel.Read : destructive.Contains(t.Name) ? ToolLevel.Destructive : ToolLevel.Write;
                Assert.Equal(expected, t.Level);
                if (t.Level != ToolLevel.Read) Assert.DoesNotContain("mode", (t.InputSchema["required"] as JArray ?? new JArray()).Values<string>());
            });
            var reg = new ToolRegistry();
            foreach (var t in tools) reg.Add(t);
            var create = tools.Single(t => t.Name == "tekla_create_drawing").InputSchema["properties"];
            Assert.NotNull(create["part_guids"]); Assert.NotNull(create["uda"]);
            Assert.NotNull(tools.Single(t => t.Name == "tekla_modify_drawings").InputSchema["properties"]["set"]["properties"]["uda"]);
        }

        [Fact]
        public void DimensionKey_DoesNotDependOnSegmentOrder()
        {
            // segments [0-1000] [1000-2645] in both orders (apply test 2026-11-29: Tekla returned the second one first)
            string a = TeklaDrawing.PointsKey(new[] { (0.0, -125.0), (1000.0, -125.0), (1000.0, -125.0), (2645.0, -125.0) });
            string b = TeklaDrawing.PointsKey(new[] { (2645.0, -125.0), (1000.0, -125.0), (1000.0, -125.0), (0.0, -125.0) });
            Assert.Equal("0,-125;1000,-125;2645,-125", a);
            Assert.Equal(a, b);
            Assert.NotEqual(a, TeklaDrawing.PointsKey(new[] { (1000.0, -125.0), (2645.0, -125.0) }));   // another line with only the second segment
            Assert.Equal("?", TeklaDrawing.PointsKey(new (double, double)[0]));
        }

        [Fact]
        public void NewIndexes_FindsTheNewLineInAnyOrder()
        {
            // apply test 2026-11-29: the new line (600) came before the old one (450) with the same points
            Assert.Equal(new[] { 0 }, TeklaDrawing.NewIndexes(new[] { "A|450" }, new[] { "A|600", "A|450" }));
            Assert.Equal(new[] { 1 }, TeklaDrawing.NewIndexes(new[] { "A|450" }, new[] { "A|450", "A|450" }));   // exact duplicate
            Assert.Equal(new[] { 0, 1 }, TeklaDrawing.NewIndexes(new[] { "A|450" }, new[] { "A|600", "A|300" }));   // the old line changed too
            Assert.Empty(TeklaDrawing.NewIndexes(new[] { "A|450" }, new[] { "A|450" }));
        }

        [Fact]
        public void MoveConflict_FindsUsedAndRepeatedTargets()
        {
            var change = new JObject { ["object_id"] = "TopView@20,250/mark@id7@10,20", ["point_mm"] = new JObject { ["to"] = new JArray(30.04, -5) } };
            Assert.Equal("TopView@20,250/mark@id7@30,-5", TeklaDrawing.MovedKey(change));
            Assert.Equal("b", TeklaDrawing.MoveConflict(new[] { "a", "b" }, new[] { "c", "b" }));   // another object is there
            Assert.Equal("c", TeklaDrawing.MoveConflict(new[] { "a", "b" }, new[] { "c", "c" }));   // two moves to one id
            Assert.Null(TeklaDrawing.MoveConflict(new[] { "a", "b" }, new[] { "c", "d" }));
        }

        [Fact]
        public void ViewKey_RoundsToOneDecimalInvariant()
        {
            Assert.Equal("12.3", TeklaDrawing.R(12.345));
            Assert.Equal("-5", TeklaDrawing.R(-5.0001));
            Assert.Equal("200", TeklaDrawing.R(199.96));
        }
    }
}
