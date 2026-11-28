using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tools.Modify;
using Xunit;

namespace TeklaMcp.Tests
{
    public class PartTests
    {
        private static void Near(double[] expected, double[] actual)
        {
            for (int i = 0; i < 3; i++) Assert.Equal(expected[i], actual[i], 6);
        }

        [Fact]
        public void Rotate_AboutVerticalAxisThroughPoint()
        {
            // 90 deg about Z through (100, 0, 0): (200, 0, 5) -> (100, 100, 5)
            Near(new[] { 100.0, 100, 5 }, Transform3.Rotate(new[] { 200.0, 0, 5 }, new[] { 100.0, 0, 0 }, new[] { 0.0, 0, 2 }, 90));
            Near(new[] { 0.0, 0, 1 }, Transform3.RotateVector(new[] { 1.0, 0, 0 }, new[] { 0.0, -1, 0 }, 90));   // right-hand rule about -Y
            Assert.Throws<System.ArgumentException>(() => Transform3.Rotate(new[] { 1.0, 0, 0 }, new[] { 0.0, 0, 0 }, new[] { 0.0, 0, 0 }, 10));
        }

        [Fact]
        public void Mirror_InVerticalPlaneThroughLine()
        {
            Near(new[] { 100.0, -50, 7 }, Transform3.Mirror(new[] { 100.0, 50, 7 }, 0, 0, 0));          // line = global X axis
            Near(new[] { 300.0, 0, 0 }, Transform3.Mirror(new[] { 100.0, 0, 0 }, 200, 0, 90));          // vertical line x = 200
            Near(new[] { 0.0, 100, 0 }, Transform3.Mirror(new[] { 100.0, 0, 0 }, 0, 0, 45));            // diagonal swaps x and y
        }

        [Fact]
        public void Tools_Phase12AreRegisteredAndBatchable()
        {
            var tools = WriteTools.Create(null).ToList();
            foreach (var n in new[] { "tekla_create_cut", "tekla_create_fitting", "tekla_create_edge_chamfer" })
            {
                Assert.Contains(n, WriteTools.BatchStepNames);
                Assert.Contains(n, BatchTool.CreatingTools);
            }
            Assert.Contains("tekla_remove_from_assembly", WriteTools.BatchStepNames);
            Assert.DoesNotContain("tekla_remove_from_assembly", BatchTool.CreatingTools);
            var plate = tools.Single(t => t.Name == "tekla_create_plate").InputSchema;
            Assert.NotNull(plate["properties"]["contour_points"]);
            Assert.DoesNotContain("contour_mm", ((JArray)plate["required"]).Values<string>());   // contour_mm or contour_points
            Assert.NotNull(tools.Single(t => t.Name == "tekla_modify_objects").InputSchema["properties"]["set"]["properties"]["contour_points"]);
            Assert.Contains(TeklaMcp.Tools.Query.QueryTools.Create(null), t => t.Name == "tekla_get_part_features");
        }

        [Fact]
        public void Tools_Phase13AreRegisteredAndBatchable()
        {
            var tools = WriteTools.Create(null).ToList();
            Assert.Contains("tekla_create_component", WriteTools.BatchStepNames);
            Assert.Contains("tekla_create_component", BatchTool.CreatingTools);
            var create = tools.Single(t => t.Name == "tekla_create_component").InputSchema;
            foreach (var k in new[] { "kind", "number", "attributes_file" }) Assert.Contains(k, ((JArray)create["required"]).Values<string>());
            Assert.DoesNotContain("primary_guid", ((JArray)create["required"]).Values<string>());   // a component kind takes input points instead
            Assert.Equal(4, ((JArray)create["properties"]["kind"]["enum"]).Count);
            var set = tools.Single(t => t.Name == "tekla_modify_objects").InputSchema["properties"]["set"]["properties"];
            foreach (var k in new[] { "bolt_standard", "bolt_size_mm", "tolerance_mm", "size_above_mm", "type_above", "shop_weld", "attributes", "attributes_file" }) Assert.NotNull(set[k]);
            Assert.Contains(TeklaMcp.Tools.Query.QueryTools.Create(null), t => t.Name == "tekla_get_component");
        }

        [Fact]
        public void AttributeFile_ParsesNamesTypesAndDefaults()
        {
            var a = AttributeFile.Parse(new[]
            {
                "joint_attributes.mat \"S275\"", "joint_attributes.tpl1 -2147483648.000000", "joint_attributes.tpl2 12.000000",
                "joint_attributes.nb 3", "joint_attributes.weld -2147483648", "garbage line", ""
            });
            Assert.Equal(5, a.Count);
            Assert.Equal("string", a["mat"].Type); Assert.False(a["mat"].IsDefault);
            Assert.Equal("double", a["TPL1"].Type); Assert.True(a["tpl1"].IsDefault);   // names are case-insensitive
            Assert.False(a["tpl2"].IsDefault);
            Assert.Equal("integer", a["nb"].Type); Assert.True(a["weld"].IsDefault);
        }

        [Fact]
        public void AttributeFile_ParsesPluginXml()
        {
            var a = AttributeFile.ParseAny("<?xml version=\"1.0\"?>\n<config>\n <TopAsBott>0</TopAsBott>\n <SpacBarsBottSec><Millimeters>200</Millimeters></SpacBarsBottSec>\n" +
                                           " <BottGradeSec>Undefined</BottGradeSec>\n <NumberBarsBottSec>-2147483648</NumberBarsBottSec>\n <Ratio>0.5</Ratio>\n</config>");
            Assert.Equal(5, a.Count);
            Assert.Equal("integer", a["TopAsBott"].Type);
            Assert.Equal("double", a["SpacBarsBottSec"].Type); Assert.Equal("200", a["SpacBarsBottSec"].Raw);
            Assert.Equal("string", a["BottGradeSec"].Type);
            Assert.True(a["NumberBarsBottSec"].IsDefault);
            Assert.Equal("double", a["Ratio"].Type);
            Assert.Equal(2, AttributeFile.ParseAny("joint_attributes.a 1\r\njoint_attributes.b \"x\"\r\n").Count);   // text file by content
        }

        [Fact]
        public void Tools_Phase10AreRegisteredAndBatchable()
        {
            var tools = WriteTools.Create(null).ToList();
            foreach (var n in new[] { "tekla_create_polybeam", "tekla_transform_objects" }) Assert.Contains(n, WriteTools.BatchStepNames);
            Assert.Contains("tekla_create_polybeam", BatchTool.CreatingTools);
            Assert.DoesNotContain("tekla_transform_objects", BatchTool.CreatingTools);   // a move returns existing objects
            Assert.DoesNotContain("tekla_set_project_info", WriteTools.BatchStepNames);
            var beam = tools.Single(t => t.Name == "tekla_create_beam").InputSchema["properties"];
            foreach (var k in new[] { "cast_unit_type", "part_number", "assembly_number", "pour_phase", "phase", "start_offset_mm", "end_offset_mm" }) Assert.NotNull(beam[k]);
            Assert.Null(tools.Single(t => t.Name == "tekla_create_plate").InputSchema["properties"]["start_offset_mm"]);   // offsets are beam/column only
            var info = tools.Single(t => t.Name == "tekla_set_project_info").InputSchema["properties"];
            Assert.All(TeklaMcp.Tekla.TeklaText.ProjectFields, f => Assert.NotNull(info[f]));
            var set = tools.Single(t => t.Name == "tekla_modify_objects").InputSchema["properties"]["set"]["properties"];
            foreach (var k in new[] { "start_mm", "contour_mm", "coordinate_x", "cast_unit_type", "phase" }) Assert.NotNull(set[k]);
        }
    }
}
