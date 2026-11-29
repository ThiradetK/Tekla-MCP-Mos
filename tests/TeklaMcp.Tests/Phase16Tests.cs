using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Data;
using TeklaMcp.Tools.Export;
using Xunit;

namespace TeklaMcp.Tests
{
    public class Phase16Tests
    {
        private static readonly Settings Dirs = new Settings { ExportDir = @"C:\exports", AllowedExportDirs = new[] { @"D:\Jobs\", @"relative\dir", null, @"\\server\share\out" } };

        [Theory]
        [InlineData(null, @"C:\exports")]
        [InlineData("  ", @"C:\exports")]
        [InlineData(@"C:\exports\sub", @"C:\exports\sub")]
        [InlineData(@"d:\jobs", @"d:\jobs")]
        [InlineData(@"D:/Jobs/A/../B", @"D:\Jobs\B")]
        [InlineData(@"\\server\share\out\x", @"\\server\share\out\x")]
        public void ResolveDir_AllowsExportDirAndListedFolders(string input, string expected) => Assert.Equal(expected, TableExport.ResolveDir(Dirs, input));

        [Theory]
        [InlineData(@"D:\JobsOther")]            // same start, different folder
        [InlineData(@"D:\Jobs\..\Windows")]
        [InlineData(@"C:\")]
        [InlineData(@"relative\dir")]            // a relative entry in settings.json allows nothing
        [InlineData(@"D:Jobs")]
        [InlineData(@"\Jobs")]
        [InlineData(@"\\?\D:\Jobs\..\Windows")]
        [InlineData(@"\\.\D:\Jobs")]
        [InlineData(@"\\server\share\other")]
        [InlineData(@"D:\Jobs\a:b")]
        public void ResolveDir_RefusesOtherPaths(string input) => Assert.Throws<ArgumentException>(() => TableExport.ResolveDir(Dirs, input));

        [Fact]
        public void Settings_AllowedExportDirs_DefaultsToNone()
        {
            Assert.Empty(JsonConvert.DeserializeObject<Settings>("{}").AllowedExportDirs);
            var s = JsonConvert.DeserializeObject<Settings>("{\"exportDir\":\"C:\\\\e\",\"allowedExportDirs\":null}");
            Assert.Equal(@"C:\e\x", TableExport.ResolveDir(s, @"C:\e\x"));
            Assert.Equal(new[] { @"D:\J" }, JsonConvert.DeserializeObject<Settings>("{\"allowedExportDirs\":[\"D:\\\\J\"]}").AllowedExportDirs);
        }

        [Fact]
        public void Report_OutputDir_IsCheckedByTheServer()
        {
            var none = new JObject { ["template"] = "Part List" };
            Assert.Same(none, DataTools.ReportArgs(Dirs, none));
            Assert.Equal(@"D:\Jobs\R", (string)DataTools.ReportArgs(Dirs, new JObject { ["output_dir"] = @"D:\Jobs\x\..\R" })["output_dir"]);
            Assert.Throws<TeklaException>(() => DataTools.ReportArgs(Dirs, new JObject { ["output_dir"] = @"C:\Windows" }));
        }

        [Fact]
        public void ExportTools_RefuseOtherOutputDirs_BeforeTheWorkerIsCalled()
        {
            foreach (var tool in ExportTools.Create(null, Dirs).OfType<IReadTool>())
            {
                var r = tool.Execute(new JObject { ["file_name"] = "x", ["folder_name"] = "x", ["output_dir"] = @"C:\Windows" });
                Assert.True(r.IsError, tool.Name);
                Assert.Contains("output_dir is not allowed", r.Summary);
            }
        }

        // selected, reverse, parts, pour, rebar, bolts, surface treatments, welds, edges
        [Fact]
        public void SkpArguments_KeepTheOrderOfTheExporter()
        {
            Assert.Equal("\"C:\\a b\\x.skp\" 1 0 1 0 0 0 0 0 1", SkpFile.Arguments(@"C:\a b\x.skp", true, false, false, false, false, false));
            Assert.Equal("\"f\" 0 0 1 1 0 0 0 0 1", SkpFile.Arguments("f", false, true, false, false, false, false));
            Assert.Equal("\"f\" 0 0 1 0 1 0 0 0 1", SkpFile.Arguments("f", false, false, true, false, false, false));
            Assert.Equal("\"f\" 0 0 1 0 0 1 0 0 1", SkpFile.Arguments("f", false, false, false, true, false, false));
            Assert.Equal("\"f\" 0 0 1 0 0 0 1 0 1", SkpFile.Arguments("f", false, false, false, false, true, false));
            Assert.Equal("\"f\" 0 0 1 0 0 0 0 1 1", SkpFile.Arguments("f", false, false, false, false, false, true));
        }

        [Theory]
        [InlineData("{\"checked\":true,\"complete\":true,\"parts_expected\":1,\"rebar_objects_expected\":40}", "Found all 1 part(s) and 40 rebar object(s)")]
        [InlineData("{\"checked\":true,\"complete\":false,\"parts_expected\":1,\"parts_missing\":0,\"rebar_objects_expected\":40,\"rebar_objects_missing\":40}", "WARNING: 0 of 1 part(s) and 40 of 40 rebar object(s) are missing")]
        [InlineData("{\"checked\":false,\"reason\":\"no dll\"}", "NOT checked (no dll)")]
        public void SkpSummary_DoesNotHideMissingOrUncheckedObjects(string verification, string expected) =>
            Assert.Contains(expected, ExportTools.SkpSummary(new JObject { ["skp_file"] = "f", ["skp_size_bytes"] = 1, ["elapsed_ms"] = 1, ["verification"] = JObject.Parse(verification) }));

        [Theory]
        [InlineData("PF13 - 1 - standard.dxf", "", "", "PF13 - 1 - standard")]
        [InlineData("S16P_PF13 - 1 - standard_S16S.dxf", "S16P_", "_S16S", "PF13 - 1 - standard")]
        [InlineData("P_1 - Standard - Rev .dwg", "P_", "", "1 - Standard - Rev")]
        [InlineData("PF13 - 1 - standard.dxf", "S16P_", "_S16S", null)]   // the settings were not used: never accept the file
        [InlineData("S16P_PF13 - 1 - standard.dxf", "S16P_", "_S16S", null)]
        [InlineData("AB.dxf", "AB", "B", null)]
        public void PlotNameOf_RemovesPrefixAndSuffix(string file, string prefix, string suffix, string expected) =>
            Assert.Equal(expected, TeklaDrawingExport.PlotNameOf(file, prefix, suffix));

        [Fact]
        public void ReadSettings_FirstFolderWins_AndUnknownNameListsTheFiles()
        {
            string root = Path.Combine(Path.GetTempPath(), "teklamcp_" + Guid.NewGuid().ToString("N"));
            string a = Path.Combine(root, "a"), b = Path.Combine(root, "b");
            Directory.CreateDirectory(a); Directory.CreateDirectory(b);
            try
            {
                string Xml(string attributes) => "<DwgExportOptions Version=\"1.1\"><FileAttributes " + attributes + " /></DwgExportOptions>";
                File.WriteAllText(Path.Combine(a, "Standard.dwgsetting"), Xml("FilePrefix=\"A_\" FileSuffix=\"_Z\""));
                File.WriteAllText(Path.Combine(b, "Standard.dwgsetting"), Xml("FilePrefix=\"B_\""));
                File.WriteAllText(Path.Combine(b, "Other.dwgsetting"), Xml(""));
                File.WriteAllText(Path.Combine(b, "Broken.dwgsetting"), "<x");
                var folders = new[] { Path.Combine(root, "missing"), a, b };
                var first = TeklaDrawingExport.ReadSettings(folders, " standard ");
                Assert.Equal(("Standard", "A_", "_Z"), (first.Name, first.Prefix, first.Suffix));
                var other = TeklaDrawingExport.ReadSettings(folders, "Other");
                Assert.Equal(("Other", "", "", (string)null), (other.Name, other.Prefix, other.Suffix, other.Version));
                Assert.Contains("Available: Standard, ", Assert.Throws<TeklaException>(() => TeklaDrawingExport.ReadSettings(folders, "None")).Message);
                Assert.Contains("cannot be read", Assert.Throws<TeklaException>(() => TeklaDrawingExport.ReadSettings(folders, "Broken")).Message);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
