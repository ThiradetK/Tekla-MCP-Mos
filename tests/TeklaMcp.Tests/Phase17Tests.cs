using System;
using System.IO;
using System.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Drawing;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Phase 17: drawing template deploy (T2), existing drawing check (T5), new tool schemas.</summary>
    public class Phase17Tests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "teklamcp_p17_" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private string Write(string rel, string text) { string p = Path.Combine(_dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, text); return p; }

        [Fact]
        public void Deploy_CopiesMissingFilesAndNeverOverwrites()
        {
            Write(@"root\T1\attributes\step_1.vi", "a");
            Write(@"root\T1\attributes\standard.cud", "template");
            Write(@"root\T1\attributes\same.vr", "x");
            Write(@"root\T1\templates\t.tpl", "tpl");
            string model = Path.Combine(_dir, "model");
            Write(@"model\attributes\standard.cud", "users own");
            Write(@"model\attributes\same.vr", "x");
            string tdir = DrawingTemplate.Folder(Path.Combine(_dir, "root"), "T1");

            var plan = DrawingTemplate.Plan(tdir, model);
            Assert.Equal("copy", plan.Single(i => i.Path == @"attributes\step_1.vi").Action);
            Assert.Equal("skip_different", plan.Single(i => i.Path == @"attributes\standard.cud").Action);
            Assert.Equal("skip_same", plan.Single(i => i.Path == @"attributes\same.vr").Action);
            Assert.Equal("copy", plan.Single(i => i.Path == @"templates\t.tpl").Action);   // folder created

            // a file that appears between preview and apply is not overwritten
            Write(@"model\attributes\step_1.vi", "appeared");
            var problems = DrawingTemplate.Copy(tdir, model, plan);
            Assert.Single(problems);
            Assert.Equal("appeared", File.ReadAllText(Path.Combine(model, @"attributes\step_1.vi")));
            Assert.Equal("users own", File.ReadAllText(Path.Combine(model, @"attributes\standard.cud")));
            Assert.Equal("tpl", File.ReadAllText(Path.Combine(model, @"templates\t.tpl")));
        }

        [Fact]
        public void TemplateName_CannotLeaveTheRoot()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "root", "T1"));
            string root = Path.Combine(_dir, "root");
            Assert.Throws<ArgumentException>(() => DrawingTemplate.Folder(root, @"..\root"));
            Assert.Throws<ArgumentException>(() => DrawingTemplate.Folder(root, "missing"));
            Assert.Contains("T1", Assert.Throws<ArgumentException>(() => DrawingTemplate.Folder(root, "")).Message);
        }

        [Fact]
        public void ShippedTemplate_IsInTheBuildOutput()
        {
            var plan = DrawingTemplate.Plan(DrawingTemplate.Folder(DrawingTemplate.Root, "REBAR_sequence"), Path.Combine(_dir, "empty"));
            Assert.Equal(59, plan.Count);   // 58 attributes files (with general.cud, general_vertical.cud from report D-16) + 1 table template
            Assert.All(plan, i => Assert.Equal("copy", i.Action));
            Assert.Contains(plan, i => i.Path == @"attributes\step_6.vi.copt");
            Assert.DoesNotContain(plan, i => i.Path.Contains("new_standard") || i.Path.EndsWith("README.md"));
            // MOS_marks.vi (spike S22) = standard.vi with the reinforcement mark block (vrm.*) of step_2.vi and marks in all views
            string attr = Path.Combine(DrawingTemplate.Folder(DrawingTemplate.Root, "REBAR_sequence"), "attributes");
            var std = File.ReadAllLines(Path.Combine(attr, "standard.vi"));
            var mos = File.ReadAllLines(Path.Combine(attr, "MOS_marks.vi"));
            Assert.Equal(std.Length, mos.Length);
            Assert.All(std.Zip(mos, (a, b) => (a, b)).Where(x => x.a != x.b), x => Assert.StartsWith("vrm.", x.a));
            Assert.Contains("vrm.in_all_views 1", mos);
            Assert.Contains("vrm.in_file \" MOS\"", mos);
            Assert.Contains(mos, l => l.StartsWith("vrm.ContentString2 \"<?xml"));
        }

        [Theory]
        [InlineData("[PF.13 - 1]", "PF.13")]
        [InlineData("[A.1 - 12]", "A.1")]
        [InlineData("PF.10", "PF.10")]
        [InlineData("[C - 1 - 2]", "C - 1")]
        public void MarkPosition_DropsTheSheetNumber(string mark, string pos) => Assert.Equal(pos, TeklaDrawing.MarkPosition(mark));

        [Fact]
        public void ExistingNote_NamesClonedDrawingsAsAGuess()
        {
            string s = TeklaDrawing.ExistingNote(new[] { ("cast_unit|[PF.13 - 1]|20261124224847", "DrawingWasCloned") });
            Assert.Contains("[PF.13 - 1]", s); Assert.Contains("cloned", s); Assert.Contains("not certain", s);
        }

        [Fact]
        public void NewTools_HaveSchemas()
        {
            var tools = DrawingTools.Create(null).ToList();
            var deploy = tools.Single(t => t.Name == "tekla_deploy_drawing_template");
            Assert.Equal(ToolLevel.Write, deploy.Level);
            Assert.Contains("template", deploy.InputSchema["required"].Values<string>());
            var seq = tools.Single(t => t.Name == "tekla_create_sequence_drawing");
            Assert.Contains("part_guid", seq.InputSchema["required"].Values<string>());
            Assert.NotNull(seq.InputSchema["properties"]["steps"]);
            Assert.NotNull(tools.Single(t => t.Name == "tekla_modify_drawing_view").InputSchema["properties"]["set"]["properties"]["view_attributes"]);
        }
    }
}
