using System.Linq;
using Newtonsoft.Json.Linq;
using TeklaMcp.Tekla;
using TeklaMcp.Tools;
using Xunit;

namespace TeklaMcp.Tests
{
    /// <summary>Fixes from the Tekla MCP 0.4.2 test report (2026-12-04, RC-MCP): D-10, M-01, M-06, M-08. D-07, D-08, D-09 and D-13 need Tekla (integration test).</summary>
    public class ReportFixTests
    {
        [Fact]
        public void MovedElsewhere_FindsTheOneNewIdOfTheSameViewAndKind()
        {
            const string planned = "FrontView@18,240/mark@5764.4,270.2";
            var one = new[] { planned };
            // report D-10: Tekla put the mark at 6488.8,353.6 instead
            Assert.Equal("FrontView@18,240/mark@6488.8,353.6", TeklaDrawing.MovedElsewhere(planned, new[] { "FrontView@18,240/mark@6488.8,353.6", "FrontView@18,240/text@1,1" }, one));
            Assert.Null(TeklaDrawing.MovedElsewhere(planned, new[] { "FrontView@18,240/mark@1,1", "FrontView@18,240/mark@2,2" }, one));   // two candidates: no guess
            Assert.Null(TeklaDrawing.MovedElsewhere(planned, new[] { "TopView@18,240/mark@6488.8,353.6" }, one));                          // another view
            Assert.Null(TeklaDrawing.MovedElsewhere(planned, new string[0], one));
            // review 2026-12-06: a second mark moved in the same call landed at its planned id; it is not this mark (which did not move)
            const string other = "FrontView@18,240/mark@100,100";
            Assert.Null(TeklaDrawing.MovedElsewhere(planned, new[] { other }, new[] { planned, other }));
        }

        [Fact]
        public void Bbox_ModeIsCheckedAndPassedToTheWorker()
        {
            var w = ObjectFilter.ToWorker(JObject.Parse("{\"bbox\":{\"min\":[0,0,0],\"max\":[1,1,1],\"mode\":\"inside\"}}"));
            Assert.Equal("inside", (string)w["bbox"]["mode"]);
            Assert.Null(ObjectFilter.ToWorker(JObject.Parse("{\"bbox\":{\"min\":[0,0,0],\"max\":[1,1,1]}}"))["bbox"]["mode"]);   // default: Tekla's own (intersects)
            var ex = Assert.Throws<TeklaException>(() => ObjectFilter.ToWorker(JObject.Parse("{\"bbox\":{\"min\":[0,0,0],\"max\":[1,1,1],\"mode\":\"touching\"}}")));
            Assert.Equal("invalid_arguments", ex.Code);
            var mode = ObjectFilter.Properties()["bbox"]["properties"]["mode"];
            Assert.Equal(new[] { "intersects", "inside" }, mode["enum"].Values<string>());
        }

        [Fact]
        public void UdaValue_IsTypedAndRefusesBadNumbersBeforeInsert()
        {
            Assert.Equal(3, TeklaWrite.UdaValue(JObject.Parse("{\"name\":\"REBAR_SEQ_NO\",\"value\":\"3\",\"type\":\"integer\"}")));
            Assert.Equal(1.5, TeklaWrite.UdaValue(JObject.Parse("{\"name\":\"X\",\"value\":\"1.5\",\"type\":\"double\"}")));
            Assert.Equal("A", TeklaWrite.UdaValue(JObject.Parse("{\"name\":\"X\",\"value\":\"A\"}")));
            Assert.Equal("invalid_arguments", Assert.Throws<TeklaException>(() => TeklaWrite.UdaValue(JObject.Parse("{\"name\":\"X\",\"value\":\"three\",\"type\":\"integer\"}"))).Code);
            Assert.Equal("invalid_arguments", Assert.Throws<TeklaException>(() => TeklaWrite.UdaValue(JObject.Parse("{\"value\":\"1\"}"))).Code);
        }

        [Fact]
        public void NotFound_NamesBothCausesAndShortensLongLists()
        {
            string one = TeklaWrite.NotFound(new[] { "bb0e044b-0000-0000-0000-000000000000" });
            Assert.Contains("deleted already, or a wrong GUID", one);
            Assert.Contains("bb0e044b", one);
            string many = TeklaWrite.NotFound(Enumerable.Range(0, 25).Select(i => "g" + i).ToList());
            Assert.StartsWith("25 object(s)", many);
            Assert.Contains("g19, ...", many);
            Assert.DoesNotContain("g20", many);
        }
    }
}
