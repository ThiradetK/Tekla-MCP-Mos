using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Export;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Fixes of the Phase 16 code review (2026-11-30).</summary>
    public class ReviewFixTests
    {
        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "teklamcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void Write_FailedContent_LeavesNoFile()
        {
            string path = Path.Combine(TempDir(), "t.xlsx");
            var tooLong = new JObject { ["a"] = new string('x', 40000) };   // an Excel cell holds at most 32,767 characters
            Assert.ThrowsAny<Exception>(() => TableExport.Write(path, "xlsx", new[] { "a" }, new[] { tooLong }, new JObject()));
            Assert.False(File.Exists(path));
            TableExport.Write(path, "xlsx", new[] { "a" }, new[] { JObject.Parse("{\"a\":1}") }, new JObject());   // the same name works again
            Assert.True(new FileInfo(path).Length > 0);
        }

        [Fact]
        public void ReadSettings_SkipsUnreadableFolders_AndWarnsOnlyWhenTheyComeFirst()
        {
            string root = TempDir(), locked = Path.Combine(root, "locked"), good = Path.Combine(root, "good");
            Directory.CreateDirectory(locked); Directory.CreateDirectory(good);
            File.WriteAllText(Path.Combine(good, "Standard.dwgsetting"), "<DwgExportOptions><FileAttributes FilePrefix=\"P_\" FileVersion=\"Dwg.UI.DwgFileVersion.vAC27\" /></DwgExportOptions>");
            string[] List(string d) => d == locked ? throw new UnauthorizedAccessException("no access") : Directory.GetFiles(d, "*.dwgsetting");

            var s = TeklaDrawingExport.ReadSettings(new[] { locked, good }, "standard", List);
            Assert.Equal(("Standard", "P_", "", "AC1027"), (s.Name, s.Prefix, s.Suffix, s.Version));
            Assert.Contains(locked, s.Warning);
            Assert.Null(TeklaDrawingExport.ReadSettings(new[] { good, locked }, "Standard", List).Warning);
            Assert.Contains("could not be read: " + locked, Assert.Throws<TeklaException>(() => TeklaDrawingExport.ReadSettings(new[] { good, locked }, "None", List)).Message);
        }

        [Theory]
        [InlineData("AC1027\0\0\0binary", "AC1027")]
        [InlineData("  0\r\nSECTION\r\n  2\r\nHEADER\r\n  9\r\n$ACADVER\r\n  1\r\nAC1024\r\n", "AC1024")]
        [InlineData("not a drawing AC1024", null)]
        [InlineData("", null)]
        public void CadVersion_ReadsDwgAndDxf(string content, string expected)
        {
            string file = Path.Combine(TempDir(), "f");
            File.WriteAllText(file, content, Encoding.ASCII);
            Assert.Equal(expected, TeklaDrawingExport.CadVersion(file));
        }

        [Fact]
        public void SettingsCheck_SaysWhatWasNotChecked()
        {
            var plain = new TeklaDrawingExport.DwgSettings { Name = "Standard", Prefix = "", Suffix = "", Version = "AC1024" };
            Assert.Contains("Checked in the files: file version. NOT checked: layer rules", TeklaDrawingExport.SettingsCheck(plain, true));
            Assert.Contains("look the same", TeklaDrawingExport.SettingsCheck(plain, true));
            Assert.Contains("Checked in the files: nothing", TeklaDrawingExport.SettingsCheck(plain, false));
            plain.Prefix = "P_"; plain.Warning = "Folder X.";
            string text = TeklaDrawingExport.SettingsCheck(plain, true);
            Assert.Contains("prefix/suffix and file version", text); Assert.EndsWith("Folder X.", text);
            Assert.DoesNotContain("look the same", text);
        }

        [Fact]
        public void Restore_ReportsRefusalsAndErrors_AndNeverThrows()
        {
            var problems = new List<string>();
            TeklaSkp.Restore("selection", () => throw new InvalidOperationException("lost"), problems);
            TeklaSkp.Restore("work plane", () => false, problems);
            TeklaSkp.Restore("other", () => true, problems);
            Assert.Equal(2, problems.Count);
            Assert.Contains("selection could not be restored (lost)", problems[0]);
            Assert.Contains("work plane could not be restored", problems[1]);
            var r = new JObject { ["verification"] = JObject.Parse("{\"checked\":true,\"complete\":true}"), ["restore_problems"] = new JArray(problems) };
            Assert.Contains("WARNING: The selection could not be restored", ExportTools.SkpSummary(r));
        }

        [Fact]
        public void Worker_ExpiredRequestsAreNotStarted()
        {
            var now = DateTime.UtcNow;
            Assert.True(WorkerHost.IsExpired(new JObject { ["start_before"] = now.Ticks - 1 }, now));
            Assert.False(WorkerHost.IsExpired(new JObject { ["start_before"] = now.Ticks + 1 }, now));
            Assert.False(WorkerHost.IsExpired(new JObject(), now));   // request from an older server
        }

        /// <summary>
        /// Fake worker: says "started" for its first request and answers it when the file "release" exists. It reads no other request before that.
        /// </summary>
        private static string FakeWorker(out string release)
        {
            string dir = TempDir(), cmd = Path.Combine(dir, "fake.cmd");
            release = Path.Combine(dir, "release");
            File.WriteAllText(Path.Combine(dir, "fake.ps1"),
                "$id = ([Console]::In.ReadLine() | ConvertFrom-Json).id\r\n" +
                "[Console]::Out.WriteLine('{\"id\":' + $id + ',\"started\":true}')\r\n" +
                "while (-not (Test-Path '" + release + "')) { Start-Sleep -Milliseconds 100 }\r\n" +
                "[Console]::Out.WriteLine('{\"id\":' + $id + ',\"ok\":true,\"result\":{}}')\r\n" +
                "$null = [Console]::In.ReadToEnd()\r\n", Encoding.ASCII);
            File.WriteAllText(cmd, "@powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0fake.ps1\"\r\n", Encoding.ASCII);
            return cmd;
        }

        /// <summary>A retry of a timed-out one-call write would create duplicates.</summary>
        [Fact]
        public void Worker_TimeoutOfAStartedWrite_SaysToCheckBeforeRetrying()
        {
            string cmd = FakeWorker(out string release);
            using (var worker = new TeklaWorker(cmd, TimeSpan.FromSeconds(15)))
            {
                var ex = Assert.Throws<TeklaException>(() => worker.Call("write", new JObject { ["mode"] = "apply" }, false));
                File.WriteAllText(release, "");
                Assert.Equal("tekla_timeout", ex.Code);
                Assert.Contains("may still apply it", ex.Message);
            }
        }

        [Fact]
        public void Worker_TellsStartedAndWaitingCallsApart()
        {
            string cmd = FakeWorker(out string release);
            using (var worker = new TeklaWorker(cmd, TimeSpan.FromSeconds(15)))
            {
                Assert.False(worker.IsBusy("export_skp"));
                var first = Task.Run(() => Assert.Throws<TeklaException>(() => worker.Call("export_skp")));
                Assert.True(SpinWait.SpinUntil(() => worker.IsBusy("export_skp"), 5000));
                Assert.Equal("tekla_busy", Assert.Throws<TeklaException>(() => worker.Call("write", null, false, TimeSpan.FromSeconds(1))).Code);
                Assert.False(worker.IsBusy("write"));            // never started, so nothing is left running
                Assert.Equal("tekla_timeout", first.Result.Code);
                Assert.DoesNotContain("may still apply it", first.Result.Message);   // not a model change
                Assert.True(worker.IsBusy("export_skp"));        // it did start and is still running
                File.WriteAllText(release, "");
                Assert.True(SpinWait.SpinUntil(() => !worker.IsBusy("export_skp"), 10000));
            }
        }
    }
}
