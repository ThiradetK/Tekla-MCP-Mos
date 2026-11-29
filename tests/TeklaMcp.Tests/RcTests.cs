using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tools.Data;
using TeklaMcp.Tools.Validation;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Phase 15: mark conflicts, floors, overlap volume, reinforced concrete sums, tool schemas.</summary>
    public class RcTests
    {
        private static RcChecks.MarkedObject Bar(string mark, string key, double length) => new RcChecks.MarkedObject { Mark = mark, Key = key, Length = length, Guid = mark + length };

        [Fact]
        public void MarkConflicts_DifferentPropertiesOrLength()
        {
            var c = RcChecks.MarkConflicts(new[]
            {
                Bar("1", "SD40, 16", 1000), Bar("1", "SD40, 16", 1000.9),   // within 1 mm
                Bar("2", "SD40, 16", 1000), Bar("2", "SD40, 12", 1000),     // other size
                Bar("3", "SD40, 16", 1000), Bar("3", "SD40, 16", 1002),     // other length
                Bar("(?)", "SD40, 16", 1), Bar("(?)", "SD40, 12", 2)        // not numbered: reported elsewhere
            }, 1, m => m.Contains("?"));
            Assert.Equal(new[] { "2", "3" }, c.Select(x => (string)x["mark"]));
            Assert.All(c, x => Assert.Equal(2, ((JArray)x["variants"]).Count));
        }

        [Fact]
        public void Floors_UseTheTopLevel()
        {
            var floors = RcChecks.ParseFloors(JArray.Parse("[{\"name\":\"Ground\",\"min_mm\":0,\"max_mm\":3000},{\"name\":\"Foundation\",\"min_mm\":-5000,\"max_mm\":0}]"));
            Assert.Equal("Ground", RcChecks.FloorOf(0, floors));
            Assert.Equal("Ground", RcChecks.FloorOf(-0.00001, floors));        // rounding noise
            Assert.Equal("Foundation", RcChecks.FloorOf(-200, floors));
            Assert.Equal(RcChecks.NoFloor, RcChecks.FloorOf(3000, floors));    // max is not included
            Assert.Equal(RcChecks.NotAPart, RcChecks.FloorOf(null, floors));
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("[{\"name\":\" \",\"min_mm\":0,\"max_mm\":1}]")]
        [InlineData("[{\"name\":\"A\",\"min_mm\":1,\"max_mm\":1}]")]
        [InlineData("[{\"name\":\"A\",\"min_mm\":0,\"max_mm\":1},{\"name\":\"a\",\"min_mm\":1,\"max_mm\":2}]")]
        [InlineData("[{\"name\":\"A\",\"min_mm\":0,\"max_mm\":10},{\"name\":\"B\",\"min_mm\":5,\"max_mm\":20}]")]
        public void Floors_RejectBadInput(string json) => Assert.Throws<ArgumentException>(() => RcChecks.ParseFloors(JArray.Parse(json)));

        [Fact]
        public void OverlapVolume_RejectsUnusableCuts()
        {
            Assert.Equal(27e6, RcChecks.OverlapVolume(90e6, 63e6, 2, 27e6, false));    // two 300x300 beams crossing (spike S15b)
            Assert.Equal(0.0, RcChecks.OverlapVolume(90e6, 90e6, 1, 27e6, false));
            Assert.Equal(90e6, RcChecks.OverlapVolume(90e6, 0, 0, 90e6, true));        // A is completely inside B
            Assert.Null(RcChecks.OverlapVolume(90e6, 0, 0, 27e6, false));              // nothing left, but A is not inside B
            Assert.Null(RcChecks.OverlapVolume(90e6, 10e6, 1, 27e6, false));           // more than the boxes allow
            Assert.Null(RcChecks.OverlapVolume(90e6, 95e6, 1, 27e6, false));           // grew
        }

        [Fact]
        public void Quantity_SumsExtraFields()
        {
            var rows = new[]
            {
                JObject.Parse("{\"floor\":\"1\",\"concrete_volume_mm3\":10,\"formwork_side_mm2\":5,\"rebar_weight_kg\":1.5,\"rebar_bar_count\":4}"),
                JObject.Parse("{\"floor\":\"1\",\"rebar_bar_count\":2}"),
                JObject.Parse("{\"floor\":\"2\",\"concrete_volume_mm3\":7}")
            };
            var s = Quantity.Summarize(rows, new[] { "floor" }, Quantity.RcFields);
            var first = s["groups"].First(g => (string)g["floor"] == "1");
            Assert.Equal(10.0, (double)first["concrete_volume_mm3"]);
            Assert.Equal(JTokenType.Integer, first["rebar_bar_count"].Type);
            Assert.Equal(6, (int)first["rebar_bar_count"]);
            Assert.Equal(17.0, (double)s["total"]["concrete_volume_mm3"]);
            Assert.Equal(1.5, (double)s["total"]["rebar_weight_kg"]);
            Assert.Null(Quantity.Summarize(rows, new[] { "floor" })["total"]["concrete_volume_mm3"]);   // unchanged without rc_quantities
        }

        [Fact]
        public void Tools_HaveThePhase15Arguments()
        {
            var settings = new Settings { TeklaTimeoutSeconds = 60 };
            var tools = DataTools.Create(null, settings).Concat(ValidationTools.Create(null, settings)).ToDictionary(t => t.Name);
            Assert.All(tools.Values, t => Assert.Equal(ToolLevel.Read, t.Level));
            void Has(string tool, params string[] names) { foreach (var n in names) Assert.NotNull(tools[tool].InputSchema["properties"][n]); }
            Has("tekla_validate_model", "checks", "expected_cast_unit_type", "length_tolerance_mm", "min_overlap_mm3");
            Has("tekla_clash_check", "include_rebar", "include_bolts");
            Has("tekla_quantity_summary", "rc_quantities", "formwork_faces", "floors");
            var kinds = tools["tekla_export_data"].InputSchema["properties"]["kind"]["enum"].Values<string>().ToList();
            Assert.Contains("rebar_schedule", kinds); Assert.Contains("drawing_list", kinds);
            Assert.Contains("cast-in-place", tools["tekla_clash_check"].Description);
        }

        [Fact]
        public void Quantity_RefusesArgumentsThatWouldBeIgnored()
        {
            var tool = (IReadTool)DataTools.Create(null, new Settings { TeklaTimeoutSeconds = 60 }).Single(t => t.Name == "tekla_quantity_summary");
            foreach (var json in new List<string>
            {
                "{\"formwork_faces\":[\"side\"]}",
                "{\"group_by\":[\"floor\"]}",
                "{\"floors\":[{\"name\":\"A\",\"min_mm\":0,\"max_mm\":1}]}",
                "{\"group_by\":[\"floor\"],\"floors\":[{\"name\":\"A\",\"min_mm\":2,\"max_mm\":1}]}"
            })
                Assert.True(tool.Execute(JObject.Parse(json)).IsError, json);
        }
    }
}
