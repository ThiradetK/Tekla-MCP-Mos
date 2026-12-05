using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Drawing;
using TeklaMcp.Tools.Modify;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Phase 21 (speed-up report): layout warnings, drawing steps in a batch, sequence step colours, tool schemas.</summary>
    public class Phase21Tests
    {
        // ---------- item 5: layout ----------

        [Fact]
        public void Layout_WarnsOffSheetAndOverlap_NotTouching()
        {
            var frames = new List<DrawingLayout.Frame>
            {
                new DrawingLayout.Frame("A", 10, 10, 100, 100),
                new DrawingLayout.Frame("B", 100, 10, 200, 100),    // touches A: fine
                new DrawingLayout.Frame("C", 190, 50, 300, 120),    // overlaps B by 10 x 50
                new DrawingLayout.Frame("D", 350, 200, 420, 290)    // off a 410 x 287 sheet
            };
            var w = DrawingLayout.Warnings(410, 287, frames);
            Assert.Equal(2, w.Count);
            Assert.Contains(w, x => x.StartsWith("views B and C overlap by 10 x 50 mm"));
            Assert.Contains(w, x => x.StartsWith("view D is not completely on the sheet (410 x 287 mm)"));
            Assert.Empty(DrawingLayout.Warnings(410, 287, new[] { new DrawingLayout.Frame("E", -0.3, 0, 410.4, 287) }));   // within 0.5 mm
        }

        [Fact]
        public void MarkColumn_KeepsLeaderOrder_NoOverlap()
        {
            // 3 marks 40 x 20, leaders at y 100, 95, 0 (out of order), content x 0..300, gap 5
            var c = DrawingLayout.Column(new[] { (95.0, 40.0, 20.0), (100.0, 40.0, 20.0), (0.0, 40.0, 20.0) }, true, 0, 300, 5);
            Assert.All(c, z => Assert.Equal(325, z.x));                         // left edges at hi + gap
            Assert.True(c[1].y > c[0].y);                                       // leader order kept: 100 above 95
            Assert.Equal(25, c[1].y - c[0].y, 6);                               // pushed apart to h + gap
            Assert.Equal((100 + 95 + 0) / 3.0, c.Average(z => z.y), 6);         // column centred on the leaders
            var frames = c.Select((z, i) => new DrawingLayout.Frame("m" + i, z.x - 20, z.y - 10, z.x + 20, z.y + 10)).ToList();
            Assert.Empty(DrawingLayout.Overlaps(frames, "marks"));
            var left = DrawingLayout.Column(new[] { (50.0, 30.0, 10.0) }, false, -100, 100, 5);
            Assert.Equal((-120.0, 50.0), left[0]);                              // right edge at lo - gap, at its leader height
            Assert.Empty(DrawingLayout.Column(new (double, double, double)[0], true, 0, 1, 1));
        }

        // ---------- sequence drawing ----------

        private static Dictionary<int, Dictionary<string, int>> Seq(params (int seq, string colour, int n)[] rows) =>
            rows.GroupBy(r => r.seq).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.colour, r => r.n));

        [Fact]
        public void StepProblems_SharedColourAndLaterSteps()
        {
            Assert.Empty(TeklaDrawing.StepProblems("step_2", 2, Seq((1, "Blue", 2), (2, "Red", 2))));
            Assert.Empty(TeklaDrawing.StepProblems("step_1", 1, Seq((1, "Red", 2))));
            // right after a deploy into the open model (2026-12-04): every bar red
            var p = TeklaDrawing.StepProblems("step_2", 2, Seq((1, "Red", 2), (2, "Red", 2)));
            Assert.Single(p);
            Assert.Contains("share the colour Red", p[0]);
            Assert.Contains("reopen the model", p[0]);
            var later = TeklaDrawing.StepProblems("step_2", 2, Seq((1, "Blue", 2), (2, "Red", 2), (3, "Red", 1)));
            Assert.Single(later);
            Assert.Contains("1 rebar object(s) of later steps", later[0]);
            Assert.Empty(TeklaDrawing.StepProblems("step_2", 2, Seq((0, "Red", 3), (1, "Blue", 2), (2, "Red", 2))));   // seq 0 = no step: not compared
        }

        // ---------- item 3: drawing steps in a batch ----------

        /// <summary>Step tool double: affected = one id per call; create_drawing_view also returns view_key.</summary>
        private sealed class Step : IWriteTool
        {
            private int _n;
            public readonly List<JObject> Applied = new List<JObject>();
            public Step(string name) { Name = name; }
            public string Name { get; }
            public string Title => Name;
            public string Description => Name;
            public ToolLevel Level => ToolLevel.Write;
            public JObject InputSchema => SchemaBuilder.ForWrite(new JObject
            {
                ["drawing_id"] = SchemaBuilder.String("d"), ["view_key"] = SchemaBuilder.String("v"), ["from_view_key"] = SchemaBuilder.String("v"),
                ["guid"] = SchemaBuilder.String("g"), ["delete"] = SchemaBuilder.Boolean("x"),
                ["view_keys"] = SchemaBuilder.Array(SchemaBuilder.String("v"), "v"), ["part_guids"] = SchemaBuilder.Array(SchemaBuilder.String("g"), "g")
            });
            public ToolResult Preview(JObject a) => ToolResult.Ok("preview " + Name, new JObject());
            public ToolResult Apply(JObject a)
            {
                Applied.Add(a); _n++;
                var r = new JObject { ["affected"] = new JArray(Name + "|" + _n), ["verification"] = new JObject { ["ok"] = true, ["mismatches"] = new JArray() } };
                if (Name == BatchTool.ViewCreatingTool) r["view_key"] = "Section@" + _n + ",0";
                return ToolResult.Ok("applied " + Name, r);
            }
        }

        private static JObject Steps(params (string tool, JObject args)[] s) =>
            new JObject { ["steps"] = new JArray(s.Select(x => new JObject { ["tool"] = x.tool, ["args"] = x.args })) };

        [Fact]
        public void Batch_DrawingAndViewReferences()
        {
            var seq = new Step("tekla_create_sequence_drawing"); var view = new Step("tekla_create_drawing_view"); var dim = new Step("tekla_add_drawing_dimensions");
            var b = new BatchTool(new IWriteTool[] { seq, view, dim });
            var args = Steps(
                ("tekla_create_sequence_drawing", new JObject()),
                ("tekla_create_drawing_view", new JObject { ["drawing_id"] = "{{step1.drawing_id}}" }),
                ("tekla_create_drawing_view", new JObject { ["drawing_id"] = "{{step1.drawing_id}}", ["from_view_key"] = "{{step2.view_key}}" }),
                ("tekla_add_drawing_dimensions", new JObject { ["drawing_id"] = "{{step1.drawing_id}}", ["view_key"] = "{{step3.view_key}}" }));
            var pv = b.Preview(args);
            Assert.False(pv.IsError, pv.Summary);
            Assert.Equal(3, (int)pv.Data["deferred_steps"]);
            var r = b.Apply(args);
            Assert.False(r.IsError, r.Summary);
            Assert.Equal("tekla_create_sequence_drawing|1", (string)view.Applied[0]["drawing_id"]);
            Assert.Equal("Section@1,0", (string)view.Applied[1]["from_view_key"]);
            Assert.Equal("Section@2,0", (string)dim.Applied[0]["view_key"]);
        }

        [Theory]
        [InlineData("tekla_create_beam", "{{step1.drawing_id}}", "creates no drawing")]
        [InlineData("tekla_create_sequence_drawing", "{{step1.view_key}}", "creates no view")]
        [InlineData("tekla_create_drawing_view", "{{step1.guid}}", "creates no new objects")]
        [InlineData("tekla_create_drawing_view", "{{step1.sheet}}", "Bad reference")]
        public void Batch_RefusesWrongReference(string first, string reference, string message)
        {
            var b = new BatchTool(new IWriteTool[] { new Step(first), new Step("tekla_add_drawing_marks") });
            var r = b.Preview(Steps((first, new JObject()), ("tekla_add_drawing_marks", new JObject { ["view_key"] = reference })));
            Assert.True(r.IsError);
            Assert.Contains(message, r.Summary + r.Data);
        }

        [Fact]
        public void Batch_RefusesViewDelete()
        {
            var b = new BatchTool(new IWriteTool[] { new Step("tekla_modify_drawing_view") });
            var r = b.Preview(Steps(("tekla_modify_drawing_view", new JObject { ["drawing_id"] = "x", ["delete"] = true })));
            Assert.True(r.IsError);
            Assert.Contains("deleting drawing views is not allowed", r.Summary + r.Data);
        }

        [Fact]
        public void Batch_RefusesNonBooleanDelete_AsInvalidArguments()
        {
            var b = new BatchTool(new IWriteTool[] { new Step("tekla_modify_drawing_view") });
            var r = b.Preview(Steps(("tekla_modify_drawing_view", new JObject { ["drawing_id"] = "x", ["delete"] = new JObject() })));
            Assert.True(r.IsError);
            Assert.Equal("invalid_arguments", (string)r.Data["error"]["code"]);
        }

        private static BatchTool DrawingBatch() => new BatchTool(new[] { "tekla_create_drawing", "tekla_create_sequence_drawing", "tekla_create_drawing_view",
            "tekla_arrange_drawing", "tekla_modify_drawing_view", "tekla_modify_drawing_objects", "tekla_add_drawing_marks" }.Select(n => (IWriteTool)new Step(n)));

        [Fact]
        public void Batch_RefusesViewKeyAfterAStepThatMayMoveViewsOfThatDrawing()
        {
            var b = DrawingBatch();
            var view = ("tekla_create_drawing_view", new JObject { ["drawing_id"] = "{{step1.drawing_id}}" });
            var marks = ("tekla_add_drawing_marks", new JObject { ["drawing_id"] = "{{step1.drawing_id}}", ["view_key"] = "{{step2.view_key}}" });
            foreach (var mover in new[] { "tekla_arrange_drawing", "tekla_modify_drawing_view" })
            {
                var r = b.Preview(Steps(("tekla_create_sequence_drawing", new JObject()), view, (mover, new JObject { ["drawing_id"] = "{{step1.drawing_id}}" }), marks));
                Assert.True(r.IsError);
                Assert.Contains("step 3 (" + mover + ") may move views of that drawing", r.Summary + r.Data);
            }
            // marks before the arrange step, or an arrange of another drawing: fine
            Assert.False(b.Preview(Steps(("tekla_create_sequence_drawing", new JObject()), view, marks, ("tekla_arrange_drawing", new JObject { ["drawing_id"] = "{{step1.drawing_id}}" }))).IsError);
            Assert.False(b.Preview(Steps(("tekla_create_sequence_drawing", new JObject()), view, ("tekla_arrange_drawing", new JObject { ["drawing_id"] = "other" }), marks)).IsError);
        }

        [Fact]
        public void Batch_DeferredDrawingChange_MustActOnWhatTheBatchMade()
        {
            var b = DrawingBatch();
            var view = ("tekla_create_drawing_view", new JObject { ["drawing_id"] = "existing" });
            // an existing view next to a new one, in an existing drawing: refused (no preview for the existing view)
            var r = b.Preview(Steps(view, ("tekla_modify_drawing_view", new JObject { ["drawing_id"] = "existing", ["view_keys"] = new JArray("{{step1.view_key}}", "Front@120,150") })));
            Assert.True(r.IsError);
            Assert.Contains("changes an existing drawing (existing)", r.Summary + r.Data);
            // only the new view: fine; a deferred change of objects in an existing drawing: refused
            Assert.False(b.Preview(Steps(view, ("tekla_modify_drawing_view", new JObject { ["drawing_id"] = "existing", ["view_keys"] = new JArray("{{step1.view_key}}") }))).IsError);
            Assert.True(b.Preview(Steps(view, ("tekla_modify_drawing_objects", new JObject { ["drawing_id"] = "existing", ["guid"] = "{{step1.view_key}}" }))).IsError);
            // a new drawing: fine
            Assert.False(b.Preview(Steps(("tekla_create_sequence_drawing", new JObject()), ("tekla_arrange_drawing", new JObject { ["drawing_id"] = "{{step1.drawing_id}}" }))).IsError);
        }

        [Fact]
        public void Batch_MarksOnANewViewOfAnExistingDrawing_OnlyInThatDrawing()   // report P-03
        {
            var b = DrawingBatch();
            var view = ("tekla_create_drawing_view", new JObject { ["drawing_id"] = "existing" });
            Assert.False(b.Preview(Steps(view, ("tekla_add_drawing_marks", new JObject { ["drawing_id"] = "existing", ["view_key"] = "{{step1.view_key}}" }))).IsError);
            var r = b.Preview(Steps(view, ("tekla_add_drawing_marks", new JObject { ["drawing_id"] = "other", ["view_key"] = "{{step1.view_key}}" })));
            Assert.True(r.IsError);
            Assert.Contains("not in this step's drawing other", r.Summary + r.Data);
        }

        [Fact]
        public void Batch_RefusesDrawingIdOfAStepWithSeveralDrawings()
        {
            var b = DrawingBatch();
            var arrange = ("tekla_arrange_drawing", new JObject { ["drawing_id"] = "{{step1.drawing_id}}" });
            var r = b.Preview(Steps(("tekla_create_drawing", new JObject { ["part_guids"] = new JArray("a", "b") }), arrange));
            Assert.True(r.IsError);
            Assert.Contains("which makes 2 drawings", r.Summary + r.Data);
            Assert.False(b.Preview(Steps(("tekla_create_drawing", new JObject { ["part_guids"] = new JArray("a") }), arrange)).IsError);
        }

        [Fact]
        public void LeaderCrossings_FoundOnlyWhenSegmentsCross()
        {
            // leaders from (0, 0) and (900, -1) into a column at x = 1000, marks pushed down to y -100 and -150 (order kept): at x 900 A is below B, at 1000 above
            var w = DrawingLayout.Crossings(new[] { ("A", 0.0, 0.0, 1000.0, -100.0), ("B", 900.0, -1.0, 1000.0, -150.0) });
            Assert.Single(w);
            Assert.Contains("A and B cross", w[0]);
            Assert.Empty(DrawingLayout.Crossings(new[] { ("A", 0.0, 0.0, 1000.0, 100.0), ("B", 900.0, -1.0, 1000.0, 50.0) }));   // order kept
            Assert.Empty(DrawingLayout.Crossings(new[] { ("A", 0.0, 0.0, 1000.0, 100.0), ("B", 1000.0, 100.0, 1100.0, 0.0) }));   // touch at an end
        }

        [Fact]
        public void Batch_OldResolveStillWorks()
        {
            var created = new List<JArray> { new JArray("g1", "g2") };
            Assert.Equal("g2", (string)BatchTool.Resolve(new JValue("{{step1.guids[1]}}"), created));
        }

        [Fact]
        public void DrawingBatchSteps_AreTheListedTools_NoDeletes()
        {
            var steps = DrawingTools.BatchSteps(DrawingTools.Create(null)).ToList();
            Assert.Equal(DrawingTools.BatchStepNames.Length, steps.Count);
            Assert.DoesNotContain(steps, t => t.Name.Contains("delete"));
            Assert.Empty(DrawingTools.BatchStepNames.Intersect(WriteTools.BatchStepNames));
            foreach (var n in BatchTool.DrawingCreatingTools.Concat(new[] { BatchTool.ViewCreatingTool })) Assert.Contains(n, DrawingTools.BatchStepNames);
        }

        // ---------- schemas (items 1, 2, 4) ----------

        [Fact]
        public void Schemas_AllowNewInputs()
        {
            var drawing = DrawingTools.Create(null).ToDictionary(t => t.Name);
            var marks = drawing["tekla_add_drawing_marks"].InputSchema;
            Assert.DoesNotContain("insertion_point_mm", ((JArray)marks["required"]).Values<string>());   // all unmarked rebar without points
            Assert.NotNull(marks["properties"]["mark_side"]);
            Assert.NotNull(marks["properties"]["mark_gap_mm"]);
            var dims = drawing["tekla_add_drawing_dimensions"].InputSchema;
            Assert.DoesNotContain("points_mm", ((JArray)dims["required"]).Values<string>());
            Assert.NotNull(dims["properties"]["points_model_mm"]);
            Assert.NotNull(drawing["tekla_create_drawing_view"].InputSchema["properties"]["start_model_mm"]);
            var footing = WriteTools.Create(null).Single(t => t.Name == "tekla_create_footing_rebar").InputSchema;
            Assert.NotNull(footing["properties"]["father_part_guids"]);
            Assert.DoesNotContain("father_part_guid", ((JArray)footing["required"]).Values<string>());
        }
    }
}
