using System;
using System.IO;
using System.Linq;
using TeklaMcp.Core;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Thai rebar grades SD40 / SR24 for the SE_Asia rebar catalog ("--rebar-grades check|add").</summary>
    public class RebarGradesTests
    {
        // not Assembly.Location: xUnit shadow-copies the assembly without the templates folder
        private static readonly string Exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TeklaMcp.exe");

        [Fact]
        public void DataFile_Has26Rows_SD40AndSR24_NoDuplicates()
        {
            var rows = File.ReadAllLines(RebarGrades.DataFile(Exe)).Select(RebarGrades.Fields).Where(f => f != null).ToList();
            Assert.Equal(26, rows.Count);
            Assert.Equal(14, rows.Count(f => f[1] == "SD40"));
            Assert.Equal(12, rows.Count(f => f[1] == "SR24"));
            Assert.Equal(26, rows.Select(f => f[1] + f[2] + f[3]).Distinct().Count());
        }

        [Fact]
        public void Compare_ByGradeSizeUsage()
        {
            var catalog = new[]
            {
                "/* comment SD40 10 main */",
                "OTHER   SD40       10     main                   10        12        120       0.617     78.540       90     120      50      135     120      50      180     120      50",   // other code, same values
                "B4\tSD40\t12\tmain\t12\t14\t999\t0.888\t113.097\t90\t144\t60\t135\t144\t60\t180\t144\t60"                                                                                  // other bend radius
            };
            var ours = new[]
            {
                "/* ours */",
                "B4      SD40       10     main                   10        12        120       0.617     78.540       90     120      50      135     120      50      180     120      50",
                "B4      SD40       12     main                   12        14        144       0.888    113.097       90     144      60      135     144      60      180     144      60",
                "B4      SR24       6      main                    6         8         72       0.222     28.274       90      72      30      135      72      30      180      72      30"
            };
            var (missing, different) = RebarGrades.Compare(catalog, ours);
            Assert.Single(missing); Assert.Contains("SR24", missing[0]);
            Assert.Single(different); Assert.Contains("SD40       12", different[0]);
        }

        [Fact]
        public void Addition_KeepsNewlineStyle_AddsMissingFinalNewline()
        {
            Assert.Equal("\r\n\r\n/* c */\r\nrow\r\n", RebarGrades.Addition("a\r\nb", new[] { "/* c */" }, new[] { "row" }));
            Assert.Equal("\n/* c */\nrow\n", RebarGrades.Addition("a\nb\n", new[] { "/* c */" }, new[] { "row" }));
        }

        [Fact]
        public void Run_CheckAddCheck_OnACopy_KeepsOldBytes_MakesBackup()
        {
            string dir = Path.Combine(Path.GetTempPath(), "TeklaMcpRebarGrades_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "rebar_database.inp");
                // a stock-like file: one SD40 row already there, no final newline
                string old = "/* header */\r\nBS8666   H   6   main   6   8   12   0.222   28.300   90   12   90   135   12   90   180   12   90\r\n" +
                             "B4      SD40       10     main                   10        12        120       0.617     78.540       90     120      50      135     120      50      180     120      50";
                File.WriteAllText(path, old);
                var o = new StringWriter();
                Assert.Equal(RebarGrades.Missing, RebarGrades.Run(new[] { RebarGrades.Switch, "check", path }, Exe, o));
                Assert.Contains("25 of 26 rows missing", o.ToString());
                Assert.Equal(0, RebarGrades.Run(new[] { RebarGrades.Switch, "add", path }, Exe, o));
                string now = File.ReadAllText(path);
                Assert.StartsWith(old + "\r\n", now);
                Assert.Contains("added by TeklaMcp", now);
                var rows = now.Split('\n').Select(RebarGrades.Fields).Where(f => f != null).ToList();
                Assert.Equal(27, rows.Count);                                                            // 1 BS8666 + 26, SD40 10 main not twice
                Assert.Single(rows, f => f[1] == "SD40" && f[2] == "10" && f[3] == "main");
                Assert.Equal(old, File.ReadAllText(Directory.GetFiles(dir, "rebar_database.inp.TeklaMcp-backup-*").Single()));
                Assert.Equal(0, RebarGrades.Run(new[] { RebarGrades.Switch, "check", path }, Exe, o));
                Assert.Equal(0, RebarGrades.Run(new[] { RebarGrades.Switch, "add", path }, Exe, o));     // nothing to add: no second backup
                Assert.Single(Directory.GetFiles(dir, "*.TeklaMcp-backup-*"));
                Assert.Equal(2, RebarGrades.Run(new[] { RebarGrades.Switch, "remove" }, Exe, o));
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
