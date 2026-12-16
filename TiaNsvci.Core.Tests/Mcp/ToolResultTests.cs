using System.Collections.Generic;
using System.Text;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class ToolResultTests
    {
        private static Dictionary<string, object> Body(ToolResult r)
        {
            return (Dictionary<string, object>)JsonRead.Parse(Json.Write(r.Body, false));
        }

        private static ToolResult Child(int exit, string stdout = "{}", string stderr = "", bool timedOut = false, bool killed = false)
        {
            return ToolResult.FromChild(new ChildResult { ExitCode = exit, Stdout = stdout, Stderr = stderr, TimedOut = timedOut, Killed = killed }, 12);
        }

        [Theory]
        [InlineData(0, "ok", false)]
        [InlineData(1, "errors", true)]
        [InlineData(2, "refused", false)]
        [InlineData(3, "noConnection", true)]
        [InlineData(4, "usage", true)]
        [InlineData(7, "crashed", true)]
        public void Exit_code_maps_to_meaning_and_isError(int exit, string meaning, bool isError)
        {
            var r = Child(exit);
            Assert.Equal(meaning, Body(r)["meaning"]);
            Assert.Equal(isError, r.IsError);
            Assert.Equal(12L, System.Convert.ToInt64(Body(r)["durationMs"]));
        }

        [Fact]
        public void TimedOut_and_cancelled_are_timeout()
        {
            var t = Child(-1, "", "", timedOut: true, killed: true);
            Assert.Equal("timeout", Body(t)["meaning"]);
            Assert.True(t.IsError);
            var c = Child(-1, "", "", killed: true);
            Assert.Equal("timeout", Body(c)["meaning"]);
            Assert.True(c.IsError);
        }

        [Fact]
        public void Hints_for_refused_and_no_connection()
        {
            string h2 = (string)Body(Child(2))["hint"];
            Assert.Contains("--force-origin", h2);
            Assert.Contains("GUI", h2);
            Assert.Contains("open TIA", (string)Body(Child(3))["hint"]);
            Assert.False(Body(Child(0)).ContainsKey("hint"));
        }

        [Fact]
        public void Non_json_stdout_is_crashed_with_outputText()
        {
            var b = Body(Child(1, "Unhandled exception"));
            Assert.Equal("crashed", b["meaning"]);
            Assert.Equal("Unhandled exception", b["outputText"]);
            Assert.False(b.ContainsKey("output"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void Non_json_stdout_is_crashed_for_every_exit_code_without_hint(int exit)
        {
            var r = Child(exit, "garbage");
            var b = Body(r);
            Assert.Equal("crashed", b["meaning"]);
            Assert.True(r.IsError);
            Assert.False(b.ContainsKey("hint"));
            Assert.Equal("garbage", b["outputText"]);
        }

        [Theory]
        [InlineData("")]
        [InlineData("  \n ")]
        public void Empty_stdout_is_crashed_without_outputText(string stdout)
        {
            var r = Child(0, stdout);
            var b = Body(r);
            Assert.Equal("crashed", b["meaning"]);
            Assert.True(r.IsError);
            Assert.False(b.ContainsKey("outputText"));
            Assert.False(b.ContainsKey("output"));
        }

        [Fact]
        public void Timeout_wins_over_crashed()
        {
            Assert.Equal("timeout", Body(Child(2, "garbage", timedOut: true))["meaning"]);
        }

        [Fact]
        public void Stderr_and_outputText_are_trimmed()
        {
            var b = Body(Child(1, new string('x', 20000), new string('e', 10000)));
            Assert.Equal(4096 + 1, ((string)b["stderr"]).Length);
            Assert.EndsWith("…", (string)b["stderr"]);
            Assert.Equal(16384 + 1, ((string)b["outputText"]).Length);
            Assert.EndsWith("…", (string)b["outputText"]);
        }

        [Fact]
        public void Empty_stderr_is_omitted()
        {
            Assert.False(Body(Child(0)).ContainsKey("stderr"));
        }

        [Fact]
        public void Huge_output_stays_one_line_and_complete()
        {
            var sb = new StringBuilder("{\"rows\":[");
            for (int i = 0; i < 5000; i++)
            {
                if (i > 0) sb.Append(",\n");
                sb.Append("{\n  \"name\": \"Block_").Append(i).Append("\"\n}");
            }
            sb.Append("]}");
            var call = Child(0, sb.ToString()).ToCallResult();
            string json = Json.Write(call, false);
            Assert.DoesNotContain("\n", json);
            var parsed = (Dictionary<string, object>)JsonRead.Parse(json);
            var content = (object[])parsed["content"];
            string text = (string)((Dictionary<string, object>)content[0])["text"];
            Assert.DoesNotContain("\n", text);
            var inner = (Dictionary<string, object>)JsonRead.Parse(text);
            var rows = (object[])((Dictionary<string, object>)inner["output"])["rows"];
            Assert.Equal(5000, rows.Length);
            Assert.Equal(false, parsed["isError"]);
        }

        [Fact]
        public void Running_envelope()
        {
            var r = ToolResult.Running("j3", "nsvci_compare", 40100);
            var b = Body(r);
            Assert.Equal("running", b["meaning"]);
            Assert.Equal("j3", b["jobId"]);
            Assert.Equal("nsvci_compare", b["tool"]);
            Assert.Contains("nsvci_job", (string)b["hint"]);
            Assert.False(b.ContainsKey("exitCode"));
            Assert.False(r.IsError);
        }

        [Fact]
        public void In_server_factories()
        {
            Assert.Equal("refused", Body(ToolResult.Refused("m", "h"))["meaning"]);
            Assert.False(ToolResult.Refused("m", "h").IsError);
            Assert.False(Body(ToolResult.Refused("m", null)).ContainsKey("hint"));
            Assert.Equal("usage", Body(ToolResult.Usage("m", "h"))["meaning"]);
            Assert.True(ToolResult.Usage("m", "h").IsError);
            Assert.Equal("errors", Body(ToolResult.Errors("m"))["meaning"]);
            Assert.True(ToolResult.Errors("m").IsError);
            var ok = ToolResult.Ok(new Obj().Add("a", 1));
            Assert.Equal("ok", Body(ok)["meaning"]);
            Assert.False(ok.IsError);
            Assert.False(Body(ok).ContainsKey("durationMs"));
        }
    }
}
