using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class McpServerTests
    {
        private const string StatusJson = "{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p.ap20\"}";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        // ---- fakes --------------------------------------------------------

        private sealed class FakeProcess : IChildProcess
        {
            private readonly TaskCompletionSource<ChildResult> _tcs = new TaskCompletionSource<ChildResult>();
            public int KillCount;
            public IList<string> Args;
            public string WorkDir;
            public Task<ChildResult> Completion => _tcs.Task;

            public void KillTree()
            {
                Interlocked.Increment(ref KillCount);
                _tcs.TrySetResult(new ChildResult { ExitCode = 1, Stdout = "", Stderr = "", Killed = true });
            }

            public void Complete(string stdout = "{}", int exitCode = 0)
            {
                _tcs.TrySetResult(new ChildResult { ExitCode = exitCode, Stdout = stdout, Stderr = "" });
            }
        }

        private sealed class FakeRunner : IChildRunner
        {
            private readonly List<FakeProcess> _started = new List<FakeProcess>();
            // Command (first CLI arg) → stdout of an immediate exit-0 completion; others stay pending.
            public readonly Dictionary<string, string> Immediate = new Dictionary<string, string>();
            // Exit code for an Immediate completion (default 0).
            public readonly Dictionary<string, int> ImmediateExit = new Dictionary<string, int>();
            public Exception ThrowOnStart;

            public IChildProcess Start(IList<string> args, string workingDirectory)
            {
                if (ThrowOnStart != null) throw ThrowOnStart;
                var p = new FakeProcess { Args = args.ToList(), WorkDir = workingDirectory };
                string stdout;
                int exit;
                if (Immediate.TryGetValue(args[0], out stdout))
                    p.Complete(stdout, ImmediateExit.TryGetValue(args[0], out exit) ? exit : 0);
                lock (_started) _started.Add(p);
                return p;
            }

            public List<FakeProcess> Started { get { lock (_started) return _started.ToList(); } }

            // The nth (1-based) child started with this command.
            public FakeProcess WaitFor(string command, int nth = 1)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.Elapsed < Timeout)
                {
                    var p = Started.Where(s => s.Args[0] == command).Skip(nth - 1).FirstOrDefault();
                    if (p != null) return p;
                    Thread.Sleep(10);
                }
                throw new TimeoutException("child " + command + " not started");
            }
        }

        // TextReader whose lines arrive one by one; ReadLine blocks until a line or End().
        private sealed class BlockingReader : TextReader
        {
            private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();
            public void Send(string line) { _lines.Add(line); }
            public void End() { _lines.CompleteAdding(); }

            public override string ReadLine()
            {
                string line;
                return _lines.TryTake(out line, System.Threading.Timeout.Infinite) ? line : null;
            }
        }

        // Collects written text; complete lines become available through Next().
        private sealed class LineWriter : TextWriter
        {
            private readonly object _lock = new object();
            private readonly StringBuilder _raw = new StringBuilder();
            private readonly StringBuilder _pending = new StringBuilder();
            private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();

            public override Encoding Encoding => new UTF8Encoding(false);

            public override void Write(char value)
            {
                lock (_lock)
                {
                    _raw.Append(value);
                    if (value == '\n') { _lines.Add(_pending.ToString()); _pending.Clear(); }
                    else _pending.Append(value);
                }
            }

            public override void Write(string value)
            {
                if (value == null) return;
                foreach (char c in value) Write(c);
            }

            public string Raw { get { lock (_lock) return _raw.ToString(); } }

            public Dictionary<string, object> Next()
            {
                string line;
                if (!_lines.TryTake(out line, Timeout)) throw new TimeoutException("no output line");
                return (Dictionary<string, object>)JsonRead.Parse(line);
            }

            public bool TryNext(TimeSpan wait, out Dictionary<string, object> msg)
            {
                string line;
                msg = _lines.TryTake(out line, wait) ? (Dictionary<string, object>)JsonRead.Parse(line) : null;
                return msg != null;
            }
        }

        private sealed class Session
        {
            public readonly BlockingReader In = new BlockingReader();
            public readonly LineWriter Out = new LineWriter();
            public readonly StringWriter Stderr = new StringWriter();
            public Task<int> Run;

            public Session(McpServer server)
            {
                Run = Task.Run(() => server.Run(In, Out));
            }

            public void Send(Obj msg) { In.Send(Json.Write(msg, false)); }

            public int End()
            {
                In.End();
                Assert.True(Run.Wait(Timeout), "Run did not return");
                return Run.Result;
            }
        }

        private readonly FakeRunner _runner = new FakeRunner();
        private readonly StringWriter _stderr = new StringWriter();
        private readonly AppSettings _settings = new AppSettings();

        private McpServer NewServer(TimeSpan inlineWait, TimeSpan? progressInterval = null)
        {
            return new McpServer(_runner, () => _settings, inlineWait, _stderr,
                progressInterval ?? TimeSpan.FromSeconds(10));
        }

        private Session NewSession(TimeSpan inlineWait, TimeSpan? progressInterval = null)
        {
            return new Session(NewServer(inlineWait, progressInterval));
        }

        // ---- message helpers -----------------------------------------------

        private static Obj Req(object id, string method, Obj prms = null)
        {
            var o = new Obj().Add("jsonrpc", "2.0");
            if (id != null) o.Add("id", id);
            o.Add("method", method);
            if (prms != null) o.Add("params", prms);
            return o;
        }

        private static Obj Call(object id, string tool, Obj args = null, object progressToken = null)
        {
            var p = new Obj().Add("name", tool).Add("arguments", args ?? new Obj());
            if (progressToken != null) p.Add("_meta", new Obj().Add("progressToken", progressToken));
            return Req(id, "tools/call", p);
        }

        private List<Dictionary<string, object>> RunAll(params Obj[] msgs)
        {
            return RunLines(msgs.Select(m => Json.Write(m, false)).ToArray());
        }

        private List<Dictionary<string, object>> RunLines(params string[] lines)
        {
            var output = new StringWriter();
            int rc = NewServer(TimeSpan.FromSeconds(2)).Run(new StringReader(string.Join("\n", lines) + "\n"), output);
            Assert.Equal(0, rc);
            return output.ToString().Split('\n').Where(l => l.Length > 0)
                .Select(l => (Dictionary<string, object>)JsonRead.Parse(l)).ToList();
        }

        private static Dictionary<string, object> D(object o) { return (Dictionary<string, object>)o; }

        private static int ErrorCode(Dictionary<string, object> msg) { return Convert.ToInt32(D(msg["error"])["code"]); }

        // The tool result envelope inside a tools/call response.
        private static Dictionary<string, object> Envelope(Dictionary<string, object> msg)
        {
            var result = D(msg["result"]);
            var block = D(((object[])result["content"])[0]);
            return D(JsonRead.Parse((string)block["text"]));
        }

        private static bool IsError(Dictionary<string, object> msg) { return (bool)D(msg["result"])["isError"]; }

        private static string Message(Dictionary<string, object> env) { return (string)D(env["output"])["message"]; }

        // Next message that is not a progress notification.
        private static Dictionary<string, object> NextResponse(LineWriter w)
        {
            while (true)
            {
                var m = w.Next();
                if (!m.ContainsKey("method")) return m;
            }
        }

        // ---- protocol -----------------------------------------------------

        [Fact]
        public void Initialize_negotiates_known_version_and_falls_back()
        {
            var lines = RunAll(
                Req(1, "initialize", new Obj().Add("protocolVersion", "2025-03-26")),
                Req(2, "initialize", new Obj().Add("protocolVersion", "1999-01-01")));
            Assert.Equal(2, lines.Count);
            var r1 = D(lines[0]["result"]);
            Assert.Equal("2025-03-26", r1["protocolVersion"]);
            Assert.Equal("2025-06-18", D(lines[1]["result"])["protocolVersion"]);
            Assert.Contains("nsvci_status", (string)r1["instructions"]);
            Assert.Equal("nsvci", D(r1["serverInfo"])["name"]);
            Assert.Equal(AppVersion.Current, D(r1["serverInfo"])["version"]);
            Assert.True(D(r1["capabilities"]).ContainsKey("tools"));
        }

        [Fact]
        public void Responses_echo_string_and_number_ids()
        {
            var lines = RunAll(Req("a-1", "ping"), Req(42, "ping"));
            Assert.Equal("a-1", lines[0]["id"]);
            Assert.Equal(42, Convert.ToInt32(lines[1]["id"]));
            Assert.Empty(D(lines[1]["result"]));
        }

        [Fact]
        public void Every_output_line_is_single_json()
        {
            var output = new StringWriter();
            string input = string.Join("\n", new[]
            {
                Json.Write(Req(1, "initialize", new Obj().Add("protocolVersion", "2025-06-18")), false),
                Json.Write(Req(null, "notifications/initialized"), false),
                Json.Write(Req(2, "tools/list"), false),
                "{not json",
                Json.Write(Req(3, "ping"), false),
            }) + "\n";
            NewServer(TimeSpan.FromSeconds(2)).Run(new StringReader(input), output);

            string raw = output.ToString();
            Assert.EndsWith("\n", raw);
            var lines = raw.Substring(0, raw.Length - 1).Split('\n');
            Assert.Equal(4, lines.Length);
            foreach (string l in lines)
            {
                Assert.NotEqual("", l.Trim());
                Assert.IsType<Dictionary<string, object>>(JsonRead.Parse(l));
            }
        }

        [Fact]
        public void Unknown_method_is_32601()
        {
            var lines = RunAll(Req(5, "resources/list"));
            Assert.Equal(-32601, ErrorCode(lines.Single()));
            Assert.Equal(5, Convert.ToInt32(lines[0]["id"]));
        }

        [Fact]
        public void Malformed_json_is_32700()
        {
            var lines = RunLines("{\"jsonrpc\":\"2.0\",\"id\":1,");
            Assert.Equal(-32700, ErrorCode(lines.Single()));
            Assert.True(lines[0].ContainsKey("id"));
            Assert.Null(lines[0]["id"]);
        }

        [Fact]
        public void Unknown_tool_is_32602()
        {
            var lines = RunAll(Call(1, "nsvci_format_disk"));
            Assert.Equal(-32602, ErrorCode(lines.Single()));
            Assert.Empty(_runner.Started);
        }

        [Fact]
        public void Bad_tool_arguments_are_32602()
        {
            var lines = RunAll(Call(1, "nsvci_where_used", new Obj().Add("name", 5)));
            Assert.Equal(-32602, ErrorCode(lines.Single()));
        }

        [Fact]
        public void Notification_gets_no_response()
        {
            var lines = RunAll(Req(null, "notifications/initialized"), Req(null, "something/else"), Req(9, "ping"));
            Assert.Single(lines);
            Assert.Equal(9, Convert.ToInt32(lines[0]["id"]));
        }

        [Fact]
        public void Tools_list_has_12_tools()
        {
            var lines = RunAll(Req(1, "tools/list"));
            var tools = (object[])D(lines.Single()["result"])["tools"];
            Assert.Equal(12, tools.Length);
        }

        // ---- calls, busy rule, master -------------------------------------

        [Fact]
        public void Ping_answered_while_call_waits()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_compare"));
            _runner.WaitFor("compare");
            s.Send(Req(2, "ping"));

            var first = s.Out.Next();
            Assert.Equal(2, Convert.ToInt32(first["id"]));
            var second = s.Out.Next();
            Assert.Equal(1, Convert.ToInt32(second["id"]));
            Assert.Equal("running", Envelope(second)["meaning"]);
            Assert.Equal(0, s.End());
        }

        [Fact]
        public void Second_tia_call_refused_while_first_runs()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromMilliseconds(100));
            s.Send(Call(1, "nsvci_compare"));
            var first = Envelope(s.Out.Next());
            Assert.Equal("running", first["meaning"]);
            Assert.Equal("j2", first["jobId"]);

            s.Send(Call(2, "nsvci_export"));
            var second = Envelope(s.Out.Next());
            Assert.Equal("refused", second["meaning"]);
            Assert.Equal("job j2 (nsvci_compare) still running – poll it with nsvci_job", Message(second));
            Assert.Equal(0, _runner.Started.Count(p => p.Args[0] == "export"));
            s.End();
        }

        [Fact]
        public void Compare_without_master_runs_status_first_and_passes_master()
        {
            _runner.Immediate["status"] = StatusJson;
            _runner.Immediate["compare"] = "{\"rows\":[]}";
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_compare"));
            var env = Envelope(s.Out.Next());
            Assert.Equal("ok", env["meaning"]);

            var started = _runner.Started;
            Assert.Equal(2, started.Count);
            Assert.Equal("status", started[0].Args[0]);
            Assert.DoesNotContain("--master", started[0].Args);
            Assert.Equal(Environment.CurrentDirectory, started[0].WorkDir);
            var compare = started[1].Args;
            Assert.Equal("compare", compare[0]);
            Assert.Equal(new[] { "--master", "C:\\m" }, compare.Skip(compare.Count - 2));
            Assert.Equal("C:\\m", started[1].WorkDir);
            s.End();
        }

        [Fact]
        public void Status_first_still_running_returns_its_job_with_hint()
        {
            var s = NewSession(TimeSpan.FromMilliseconds(100));
            s.Send(Call(1, "nsvci_compare"));
            var env = Envelope(s.Out.Next());
            Assert.Equal("running", env["meaning"]);
            Assert.Equal("j1", env["jobId"]);
            Assert.Equal("nsvci_status", env["tool"]);
            Assert.Equal("master folder unknown – started nsvci_status as job j1; poll it, then call nsvci_compare again", env["hint"]);
            Assert.Single(_runner.Started);
            s.End();
        }

        [Fact]
        public void Status_without_master_in_output_gives_usage()
        {
            _runner.Immediate["status"] = "{\"tia\":null}";
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_list_files"));
            var env = Envelope(s.Out.Next());
            Assert.Equal("usage", env["meaning"]);
            Assert.Equal("no master folder – pass `master` or set it in the GUI", Message(env));
            s.End();
        }

        private static string ArgAfter(IList<string> args, string flag)
        {
            int i = args.IndexOf(flag);
            return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
        }

        private static Obj ImportApply(Obj extra = null)
        {
            var o = new Obj().Add("files", new object[] { "Blocks\\a.scl" }).Add("apply", true);
            if (extra != null) o.AddRange(extra);
            return o;
        }

        [Fact]
        public void Compare_without_master_and_project_is_pinned_but_status_is_not()
        {
            _runner.Immediate["status"] = StatusJson;
            _runner.Immediate["compare"] = "{}";
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_compare"));
            s.Out.Next();
            s.Send(Call(2, "nsvci_status"));
            s.Out.Next();

            var started = _runner.Started;
            Assert.Equal(new[] { "status", "compare", "status" }, started.Select(p => p.Args[0]));
            Assert.Equal("C:\\p.ap20", ArgAfter(started[1].Args, "--project"));
            Assert.Equal("C:\\m", ArgAfter(started[1].Args, "--master"));
            Assert.DoesNotContain("--project", started[2].Args);
            s.End();
        }

        [Fact]
        public void Import_with_master_and_project_passes_both_without_the_cache()
        {
            _runner.Immediate["import"] = "{}";
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_import", ImportApply(new Obj().Add("master", "D:\\x").Add("project", "B"))));
            Assert.Equal("ok", Envelope(s.Out.Next())["meaning"]);

            var import = _runner.Started.Single().Args;
            Assert.Equal("import", import[0]);
            Assert.Equal("D:\\x", ArgAfter(import, "--master"));
            Assert.Equal("B", ArgAfter(import, "--project"));
            Assert.Equal("D:\\x\\Blocks\\a.scl", import[1]);
            s.End();
        }

        [Fact]
        public void Import_with_project_matching_the_cached_one_is_pinned_to_it()
        {
            _runner.Immediate["status"] = StatusJson;
            _runner.Immediate["import"] = "{}";
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_import", ImportApply(new Obj().Add("project", "P.AP"))));
            Assert.Equal("ok", Envelope(s.Out.Next())["meaning"]);

            var import = _runner.WaitFor("import").Args;
            Assert.Equal("C:\\p.ap20", ArgAfter(import, "--project"));
            Assert.Equal("C:\\m", ArgAfter(import, "--master"));
            s.End();
        }

        [Fact]
        public void Import_with_project_not_matching_the_cached_one_starts_no_child()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_import", ImportApply(new Obj().Add("project", "B"))));
            var env = Envelope(s.Out.Next());
            Assert.Equal("usage", env["meaning"]);
            Assert.Equal("`project` does not match the project nsvci_status reported \u2013 pass both `master` and `project`, or call nsvci_status",
                Message(env));
            Assert.Equal(new[] { "status" }, _runner.Started.Select(p => p.Args[0]));
            s.End();
        }

        [Theory]
        [InlineData("nsvci_compare")]
        [InlineData("nsvci_import")]
        [InlineData("nsvci_compile")]
        [InlineData("nsvci_export")]
        public void Pinned_tool_with_only_master_starts_no_child(string tool)
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromSeconds(2));
            var args = tool == "nsvci_import" ? ImportApply(new Obj().Add("master", "D:\\x")) : new Obj().Add("master", "D:\\x");
            s.Send(Call(1, tool, args));
            var env = Envelope(s.Out.Next());
            Assert.Equal("usage", env["meaning"]);
            Assert.Equal("pass both `master` and `project`, or neither", Message(env));
            Assert.Empty(_runner.Started);
            s.End();
        }

        [Fact]
        public void Only_status_without_explicit_master_feeds_the_cache()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_status"));
            s.Out.Next();

            // Explicit master+project compare and explicit-master status report other paths.
            _runner.Immediate["compare"] = "{\"master\":\"D:\\\\x\",\"projectFile\":\"D:\\\\o.ap20\"}";
            s.Send(Call(2, "nsvci_compare", new Obj().Add("master", "D:\\x").Add("project", "O")));
            Assert.False(Envelope(s.Out.Next()).ContainsKey("masterChanged"));
            _runner.Immediate["status"] = "{\"master\":\"D:\\\\x\",\"projectFile\":\"D:\\\\o.ap20\"}";
            s.Send(Call(3, "nsvci_status", new Obj().Add("master", "D:\\x")));
            Assert.False(Envelope(s.Out.Next()).ContainsKey("masterChanged"));
            // A pinned compare reporting another master does not feed the cache either.
            s.Send(Call(4, "nsvci_compare"));
            Assert.False(Envelope(s.Out.Next()).ContainsKey("masterChanged"));

            s.Send(Call(5, "nsvci_compare"));
            s.Out.Next();
            var last = _runner.WaitFor("compare", 3).Args;
            Assert.Equal("C:\\m", ArgAfter(last, "--master"));
            Assert.Equal("C:\\p.ap20", ArgAfter(last, "--project"));
            Assert.Equal(2, _runner.Started.Count(p => p.Args[0] == "status"));
            s.End();
        }

        [Fact]
        public void File_tool_falls_back_to_settings_master_when_tia_is_closed()
        {
            string dir = Path.Combine(Path.GetTempPath(), "nsvci_mcp_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "a.scl"), "x");
                _settings.MasterRootPath = dir;
                _runner.Immediate["status"] = "{}";
                _runner.ImmediateExit["status"] = 3;
                var s = NewSession(TimeSpan.FromSeconds(2));
                s.Send(Call(1, "nsvci_list_files"));
                var env = Envelope(s.Out.Next());
                Assert.Equal("ok", env["meaning"]);
                Assert.Contains("a.scl", Json.Write(env["output"], false));

                // Not cached: the next file call asks nsvci_status again.
                s.Send(Call(2, "nsvci_read_file", new Obj().Add("path", "a.scl")));
                Assert.Equal("x", D(Envelope(s.Out.Next())["output"])["content"]);
                Assert.Equal(new[] { "status", "status" }, _runner.Started.Select(p => p.Args[0]));
                s.End();
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void File_tool_without_tia_and_settings_master_passes_the_status_hint()
        {
            _settings.MasterRootPath = Path.Combine(Path.GetTempPath(), "nsvci_missing_" + Guid.NewGuid().ToString("N"));
            _runner.Immediate["status"] = "{}";
            _runner.ImmediateExit["status"] = 3;
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_list_files"));
            var env = Envelope(s.Out.Next());
            Assert.Equal("usage", env["meaning"]);
            Assert.Equal("no master folder – pass `master` or set it in the GUI", Message(env));
            Assert.Equal(ToolResult.NoConnectionHint, env["hint"]);
            s.End();
        }

        [Theory]
        [InlineData("nsvci_import", "import")]
        [InlineData("nsvci_compile", "compile")]
        [InlineData("nsvci_export", "export")]
        public void Write_capable_tools_are_pinned_to_cached_project(string tool, string command)
        {
            _runner.Immediate["status"] = StatusJson;
            _runner.Immediate[command] = "{}";
            var s = NewSession(TimeSpan.FromSeconds(2));
            var args = tool == "nsvci_import" ? new Obj().Add("files", new object[] { "Blocks\\a.scl" }) : new Obj();
            s.Send(Call(1, tool, args));
            Assert.Equal("ok", Envelope(s.Out.Next())["meaning"]);

            var child = _runner.WaitFor(command).Args;
            int i = child.IndexOf("--project");
            Assert.True(i > 0, string.Join(" ", child));
            Assert.Equal("C:\\p.ap20", child[i + 1]);
            Assert.Equal("C:\\m", child[child.IndexOf("--master") + 1]);
            s.End();
        }

        [Fact]
        public void Import_without_known_project_starts_no_child()
        {
            _runner.Immediate["status"] = "{\"master\":\"C:\\\\m\"}";
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_import", new Obj().Add("files", new object[] { "Blocks\\a.scl" }).Add("apply", true)));
            var env = Envelope(s.Out.Next());
            Assert.Equal("usage", env["meaning"]);
            Assert.Equal("no TIA project with a master folder is known – call nsvci_status (TIA must have the project open), or pass `master` and `project`",
                Message(env));
            Assert.Equal(new[] { "status" }, _runner.Started.Select(p => p.Args[0]));
            s.End();
        }

        [Fact]
        public void Pinned_call_exiting_3_invalidates_master_and_says_so()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_compare"));
            _runner.WaitFor("compare").Complete("{}", 3);
            var env = Envelope(s.Out.Next());
            Assert.Equal("noConnection", env["meaning"]);
            Assert.Equal("the TIA project changed or was closed – call nsvci_status", env["hint"]);

            // Cache is gone: the next TIA call resolves the master again.
            s.Send(Call(2, "nsvci_compare"));
            _runner.WaitFor("compare", 2);
            Assert.Equal(new[] { "status", "compare", "status", "compare" }, _runner.Started.Select(p => p.Args[0]));
            s.End();
        }

        [Fact]
        public void Polled_pinned_result_exiting_3_invalidates_master()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromMilliseconds(100));
            s.Send(Call(1, "nsvci_compare"));
            Assert.Equal("running", Envelope(s.Out.Next())["meaning"]);
            _runner.WaitFor("compare").Complete("{}", 3);

            s.Send(Call(2, "nsvci_job", new Obj().Add("jobId", "j2").Add("waitSeconds", 5)));
            var env = Envelope(s.Out.Next());
            Assert.Equal("noConnection", env["meaning"]);
            Assert.Equal("the TIA project changed or was closed – call nsvci_status", env["hint"]);

            s.Send(Call(3, "nsvci_list_files"));
            _runner.WaitFor("status", 2);
            Assert.Equal(new[] { "status", "compare", "status" }, _runner.Started.Select(p => p.Args[0]));
            s.End();
        }

        [Fact]
        public void Master_change_is_reported_on_the_result()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_status"));
            Assert.False(Envelope(s.Out.Next()).ContainsKey("masterChanged"));

            _runner.Immediate["status"] = "{\"master\":\"C:\\\\m2\",\"projectFile\":\"C:\\\\q.ap20\"}";
            s.Send(Call(2, "nsvci_status"));
            var env = Envelope(s.Out.Next());
            var change = D(env["masterChanged"]);
            Assert.Equal("C:\\p.ap20", change["from"]);
            Assert.Equal("C:\\q.ap20", change["to"]);
            s.End();
        }

        [Fact]
        public void Write_file_refused_while_tia_job_runs()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromMilliseconds(100));
            s.Send(Call(1, "nsvci_compare"));
            Assert.Equal("running", Envelope(s.Out.Next())["meaning"]);

            s.Send(Call(2, "nsvci_write_file", new Obj().Add("path", "a.scl").Add("content", "x")));
            var env = Envelope(s.Out.Next());
            Assert.Equal("refused", env["meaning"]);
            Assert.Equal("job j2 (nsvci_compare) still running – poll it with nsvci_job", Message(env));
            s.End();
        }

        [Fact]
        public void File_tools_use_explicit_master()
        {
            string dir = Path.Combine(Path.GetTempPath(), "nsvci_mcp_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var s = NewSession(TimeSpan.FromSeconds(2));
                s.Send(Call(1, "nsvci_write_file", new Obj().Add("master", dir).Add("path", "Blocks\\a.scl").Add("content", "x")));
                Assert.Equal("ok", Envelope(s.Out.Next())["meaning"]);
                s.Send(Call(2, "nsvci_read_file", new Obj().Add("master", dir).Add("path", "Blocks\\a.scl")));
                Assert.Equal("x", D(Envelope(s.Out.Next())["output"])["content"]);
                Assert.Empty(_runner.Started);
                s.End();
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---- progress, cancellation, failures, shutdown --------------------

        [Fact]
        public void Progress_sent_only_with_token()
        {
            var s = NewSession(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(50));
            s.Send(Call(1, "nsvci_where_used", new Obj().Add("name", "FB_A"), "tok"));
            var progress = new List<Dictionary<string, object>>();
            Dictionary<string, object> msg;
            while ((msg = s.Out.Next()).ContainsKey("method")) progress.Add(msg);
            Assert.Equal("running", Envelope(msg)["meaning"]);
            Assert.NotEmpty(progress);
            var p = D(progress[0]["params"]);
            Assert.Equal("notifications/progress", progress[0]["method"]);
            Assert.Equal("tok", p["progressToken"]);
            Assert.True(p.ContainsKey("progress"));
            Assert.StartsWith("still running (", (string)p["message"]);
            s.End();

            var s2 = NewSession(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(50));
            s2.Send(Call(1, "nsvci_where_used", new Obj().Add("name", "FB_A")));
            Assert.False(s2.Out.Next().ContainsKey("method"));
            s2.End();
        }

        [Fact]
        public void Cancelled_notification_kills_read_call()
        {
            var s = NewSession(TimeSpan.FromSeconds(5));
            s.Send(Call(7, "nsvci_where_used", new Obj().Add("name", "FB_A")));
            var child = _runner.WaitFor("where-used");
            s.Send(Req(null, "notifications/cancelled", new Obj().Add("requestId", 7)));
            s.Send(Req(8, "ping"));

            Assert.Equal(8, Convert.ToInt32(s.Out.Next()["id"]));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (child.KillCount == 0 && clock.Elapsed < Timeout) Thread.Sleep(10);
            Assert.Equal(1, child.KillCount);
            s.End();
            Dictionary<string, object> extra;
            Assert.False(s.Out.TryNext(TimeSpan.FromMilliseconds(100), out extra), "no response for a cancelled request");
        }

        [Fact]
        public void Process_start_failure_becomes_errors_result()
        {
            _runner.ThrowOnStart = new InvalidOperationException("boom");
            var s = NewSession(TimeSpan.FromSeconds(2));
            s.Send(Call(1, "nsvci_where_used", new Obj().Add("name", "FB_A")));
            var msg = s.Out.Next();
            Assert.True(IsError(msg));
            var env = Envelope(msg);
            Assert.Equal("errors", env["meaning"]);
            Assert.Equal("InvalidOperationException: boom", Message(env));
            s.End();
            Assert.Contains("InvalidOperationException", _stderr.ToString());
        }

        [Fact]
        public void Run_waits_for_write_children_after_input_ends()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromMilliseconds(100));
            s.Send(Call(1, "nsvci_compile"));
            Assert.Equal("running", Envelope(s.Out.Next())["meaning"]);
            var compile = _runner.WaitFor("compile");

            s.In.End();
            Assert.False(s.Run.Wait(300), "Run must wait for the write child");
            Assert.Equal(0, compile.KillCount);
            compile.Complete();
            Assert.True(s.Run.Wait(Timeout));
            Assert.Equal(0, s.Run.Result);
        }

        [Fact]
        public void Input_end_kills_running_read_child()
        {
            _runner.Immediate["status"] = StatusJson;
            var s = NewSession(TimeSpan.FromMilliseconds(100));
            s.Send(Call(1, "nsvci_compare"));
            Assert.Equal("running", Envelope(s.Out.Next())["meaning"]);
            Assert.Equal(0, s.End());
            Assert.Equal(1, _runner.WaitFor("compare").KillCount);
        }
    }
}
