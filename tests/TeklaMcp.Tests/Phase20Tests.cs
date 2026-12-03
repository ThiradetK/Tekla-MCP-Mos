using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Core;
using TeklaMcp.Mcp;
using TeklaMcp.Tekla;
using TeklaMcp.Tools.Export;
using Xunit;

namespace TeklaMcp.Tests
{
    public class Phase20Tests
    {
        [Fact]
        public void PngName_OnePageKeepsTheName_MorePagesGetANumber()
        {
            Assert.Equal("PF13 - 1 - standard.png", PdfImages.PngName(@"C:\x\PF13 - 1 - standard.pdf", 0, 1));
            Assert.Equal("GA_p1.png", PdfImages.PngName("GA.pdf", 0, 3));
            Assert.Equal("GA_p3.png", PdfImages.PngName("GA.pdf", 2, 3));
        }

        [Fact]
        public void ToMcp_AddsImagesAfterTheText()
        {
            var r = ToolResult.Ok("done", new JObject { ["a"] = 1 });
            r.Images.Add("QUJD");
            var c = (JArray)McpServer.ToMcp(r)["content"];
            Assert.Equal(2, c.Count);
            Assert.Equal("text", (string)c[0]["type"]);
            Assert.Equal("image", (string)c[1]["type"]);
            Assert.Equal("QUJD", (string)c[1]["data"]);
            Assert.Equal("image/png", (string)c[1]["mimeType"]);
            Assert.Single((JArray)McpServer.ToMcp(ToolResult.Ok("x", new JObject()))["content"]);
        }

        private static FolderExportTool Drawings() =>
            ExportTools.Create(null, new Settings()).OfType<FolderExportTool>().Single(t => t.Name == "tekla_export_drawings");

        [Fact]
        public void ExportDrawings_PngGoesToTheWorkerAsPdf()
        {
            var t = Drawings();
            Assert.Contains("png", t.InputSchema["properties"]["format"]["enum"].Select(x => (string)x));
            var m = t.MapArgs(new JObject { ["format"] = "png", ["image_width_px"] = 1000, ["include_images"] = false, ["drawing_ids"] = new JArray("a") });
            Assert.Equal("pdf", (string)m["format"]);
            Assert.Null(m["image_width_px"]); Assert.Null(m["include_images"]);
            Assert.Equal("dwg", (string)t.MapArgs(new JObject { ["format"] = "dwg" })["format"]);
            var e = Assert.Throws<TeklaException>(() => t.MapArgs(new JObject { ["format"] = "pdf", ["image_width_px"] = 1000 }));
            Assert.Equal("invalid_arguments", e.Code);
        }

        [Fact]
        public void CaptureView_PicksByNameOrTheOnlyView()
        {
            var one = new List<WindowCapture.View> { new WindowCapture.View { Name = "View 1 - 3d" } };
            Assert.Same(one[0], WindowCapture.Pick(IntPtr.Zero, one, null));
            Assert.Same(one[0], WindowCapture.Pick(IntPtr.Zero, one, "view 1 - 3D"));
            var e = Assert.Throws<ArgumentException>(() => WindowCapture.Pick(IntPtr.Zero, one, "Plan"));
            Assert.Contains("View 1 - 3d", e.Message);
            Assert.Throws<InvalidOperationException>(() => WindowCapture.Pick(IntPtr.Zero, new List<WindowCapture.View>(), null));
        }
    }
}
