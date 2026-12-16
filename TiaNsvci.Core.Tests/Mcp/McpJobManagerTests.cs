using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class McpJobManagerTests
    {
        private static readonly TimeSpan InlineWait = TimeSpan.FromMilliseconds(100);

        private sealed class FakeProcess : IChildProcess
        {
            private readonly TaskCompletionSource<ChildResult> _tcs = new TaskCompletionSource<ChildResult>();
            public int KillCount;
            // When set, KillTree blocks until it is signalled.
            public ManualResetEventSlim KillGate;
            public Task<ChildResult> Completion => _tcs.Task;

            public void KillTree()
            {
                KillGate?.Wait();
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
            public readonly List<FakeProcess> Started = new List<FakeProcess>();
            public bool CompleteImmediately;

            public IChildProcess Start(IList<string> args, string workingDirectory)
            {
                var p = new FakeProcess();
                if (CompleteImmediately) p.Complete();
                lock (Started) Started.Add(p);
                return p;
            }
        }

        private DateTime _now = new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);
        private readonly FakeRunner _runner = new FakeRunner();
        private readonly StringWriter _stderr = new StringWriter();

        private McpJobManager NewManager()
        {
            return new McpJobManager(_runner, InlineWait, () => _now, _stderr);
        }

        private static ToolInvocation Inv(string tool = "nsvci_status", JobKind kind = JobKind.Read,
            bool touchesTia = true, TimeSpan? hardTimeout = null)
        {
            return new ToolInvocation
            {
                Tool = tool,
                CliArgs = new List<string> { "status" },
                Kind = kind,
                TouchesTia = touchesTia,
                HardTimeout = hardTimeout,
            };
        }

        private static Task<ToolResult> Start(McpJobManager m, ToolInvocation inv, CancellationToken ct = default(CancellationToken))
        {
            return m.StartAsync(inv, "C:\\work", ct, null);
        }

        private static Dictionary<string, object> Body(ToolResult r)
        {
            return (Dictionary<string, object>)JsonRead.Parse(Json.Write(r.Body, false));
        }

        private static string Meaning(ToolResult r) => (string)Body(r)["meaning"];

        private static string Message(ToolResult r) => (string)((Dictionary<string, object>)Body(r)["output"])["message"];

        [Fact]
        public async Task Fast_child_returns_result_inline()
        {
            _runner.CompleteImmediately = true;
            var r = await Start(NewManager(), Inv());
            Assert.Equal("ok", Meaning(r));
            Assert.Equal(0L, Convert.ToInt64(Body(r)["durationMs"]));
        }

        [Fact]
        public async Task Slow_child_returns_running_then_poll_returns_result()
        {
            var m = NewManager();
            var r = await Start(m, Inv());
            Assert.Equal("running", Meaning(r));
            Assert.Equal("j1", Body(r)["jobId"]);
            Assert.Equal("j1", m.BusyJobId);
            Assert.Equal("nsvci_status", m.BusyTool);

            _now = _now.AddSeconds(5);
            _runner.Started[0].Complete();
            var polled = await m.PollAsync("j1", TimeSpan.FromSeconds(2));
            Assert.Equal("ok", Meaning(polled));
            Assert.Equal(5000L, Convert.ToInt64(Body(polled)["durationMs"]));
            Assert.Null(m.BusyJobId);
            Assert.Null(m.BusyTool);
        }

        [Fact]
        public async Task Poll_waits_for_completion_within_wait()
        {
            var m = NewManager();
            await Start(m, Inv());
            var poll = m.PollAsync("j1", TimeSpan.FromSeconds(5));
            await Task.Delay(50);
            Assert.False(poll.IsCompleted);
            _runner.Started[0].Complete();
            Assert.Equal("ok", Meaning(await poll));
        }

        [Fact]
        public async Task Poll_returns_running_when_wait_elapses()
        {
            var m = NewManager();
            await Start(m, Inv());
            var r = await m.PollAsync("j1", TimeSpan.FromMilliseconds(50));
            Assert.Equal("running", Meaning(r));
            Assert.Equal("j1", Body(r)["jobId"]);
        }

        [Fact]
        public async Task Result_fetched_once_then_unknown()
        {
            var m = NewManager();
            await Start(m, Inv());
            _runner.Started[0].Complete();
            Assert.Equal("ok", Meaning(await m.PollAsync("j1", TimeSpan.FromSeconds(2))));

            var again = await m.PollAsync("j1", TimeSpan.Zero);
            Assert.Equal("usage", Meaning(again));
            Assert.Equal("unknown or expired job id", Message(again));
            Assert.Equal("the result was already delivered or expired – check the state with nsvci_status/nsvci_compare before running a write tool again",
                Body(again)["hint"]);
        }

        [Fact]
        public async Task Busy_refuses_second_tia_job_but_allows_non_tia()
        {
            var m = NewManager();
            await Start(m, Inv("nsvci_status"));

            var refused = await Start(m, Inv("nsvci_compare"));
            Assert.Equal("refused", Meaning(refused));
            Assert.Equal("job j1 (nsvci_status) still running – poll it with nsvci_job", Message(refused));
            Assert.Single(_runner.Started);

            var whereUsed = await Start(m, Inv("nsvci_where_used", touchesTia: false));
            Assert.Equal("running", Meaning(whereUsed));
            Assert.Equal("j2", Body(whereUsed)["jobId"]);
            Assert.Equal(2, _runner.Started.Count);
            Assert.Equal("j1", m.BusyJobId);
        }

        [Fact]
        public async Task Read_job_killed_on_hard_timeout()
        {
            var m = NewManager();
            var r = await Start(m, Inv(hardTimeout: TimeSpan.FromMilliseconds(200)));
            Assert.Equal("running", Meaning(r));

            var polled = await m.PollAsync("j1", TimeSpan.FromSeconds(5));
            Assert.Equal("timeout", Meaning(polled));
            Assert.Equal(1, _runner.Started[0].KillCount);
        }

        [Fact]
        public async Task Write_job_never_killed_and_cancel_refused()
        {
            var m = NewManager();
            // A HardTimeout on a write job must be ignored: write jobs get no timer.
            await Start(m, Inv("nsvci_import", JobKind.Write, hardTimeout: TimeSpan.FromMilliseconds(50)));

            var cancel = m.Cancel("j1");
            Assert.Equal("refused", Meaning(cancel));
            Assert.Equal("cannot be stopped safely – wait for it", Message(cancel));

            await Task.Delay(250);
            Assert.Equal(0, _runner.Started[0].KillCount);
            Assert.Equal("j1", m.BusyJobId);
        }

        [Fact]
        public async Task Cancel_kills_running_read_job()
        {
            var m = NewManager();
            await Start(m, Inv());

            var cancel = m.Cancel("j1");
            Assert.Equal("ok", Meaning(cancel));
            Assert.Equal("j1", ((Dictionary<string, object>)Body(cancel)["output"])["cancelled"]);
            Assert.Equal(1, _runner.Started[0].KillCount);
            Assert.Null(m.BusyJobId);
            Assert.Equal("usage", Meaning(await m.PollAsync("j1", TimeSpan.Zero)));
        }

        [Fact]
        public async Task Cancel_finished_read_job_drops_it_and_unknown_id_is_usage()
        {
            var m = NewManager();
            await Start(m, Inv());
            _runner.Started[0].Complete();

            var cancel = m.Cancel("j1");
            Assert.Equal("ok", Meaning(cancel));
            Assert.Equal(0, _runner.Started[0].KillCount);
            Assert.Equal("usage", Meaning(await m.PollAsync("j1", TimeSpan.Zero)));

            var unknown = m.Cancel("j99");
            Assert.Equal("usage", Meaning(unknown));
            Assert.Equal("unknown or expired job id", Message(unknown));
        }

        [Fact]
        public async Task Client_cancel_kills_read_but_not_write()
        {
            var m = NewManager();
            using (var cts = new CancellationTokenSource())
            {
                var read = Start(m, Inv(), cts.Token);
                cts.Cancel();
                var r = await read;
                Assert.Equal("timeout", Meaning(r));
                Assert.Equal(1, _runner.Started[0].KillCount);
            }

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var w = await Start(m, Inv("nsvci_import", JobKind.Write), cts.Token);
                Assert.Equal("running", Meaning(w));
                Assert.Equal(0, _runner.Started[1].KillCount);

                _runner.Started[1].Complete();
                Assert.Equal("ok", Meaning(await m.PollAsync((string)Body(w)["jobId"], TimeSpan.FromSeconds(2))));
            }
        }

        [Fact]
        public async Task Retention_drops_after_30_minutes_and_above_20()
        {
            var m = NewManager();
            await Start(m, Inv());
            _runner.Started[0].Complete();
            _now = _now.AddMinutes(30).AddSeconds(1);
            Assert.Equal("usage", Meaning(await m.PollAsync("j1", TimeSpan.Zero)));

            for (int i = 0; i < 21; i++)
                Assert.Equal("running", Meaning(await Start(m, Inv("nsvci_where_used", touchesTia: false))));
            for (int i = 1; i <= 21; i++)
            {
                _now = _now.AddSeconds(1);
                _runner.Started[i].Complete();
            }

            // 21 finished-unfetched results: the oldest (j2) is dropped, j3 survives.
            Assert.Equal("usage", Meaning(await m.PollAsync("j2", TimeSpan.Zero)));
            Assert.Equal("ok", Meaning(await m.PollAsync("j3", TimeSpan.Zero)));
            Assert.Equal("ok", Meaning(await m.PollAsync("j22", TimeSpan.Zero)));
        }

        [Fact]
        public async Task Shutdown_kills_read_leaves_write()
        {
            var m = NewManager();
            await Start(m, Inv("nsvci_import", JobKind.Write));
            await Start(m, Inv("nsvci_where_used", touchesTia: false));

            Task shutdown = m.Shutdown();
            Assert.Equal(0, _runner.Started[0].KillCount);
            Assert.Equal(1, _runner.Started[1].KillCount);
            await Task.Delay(50);
            Assert.False(shutdown.IsCompleted);

            _runner.Started[0].Complete();
            Assert.Same(shutdown, await Task.WhenAny(shutdown, Task.Delay(TimeSpan.FromSeconds(5))));
            string log = _stderr.ToString();
            Assert.Contains("j1", log);
            Assert.Contains("nsvci_import", log);
        }

        [Fact]
        public async Task Orphaned_write_job_logs_trimmed_stdout()
        {
            var m = NewManager();
            await Start(m, Inv("nsvci_import", JobKind.Write));
            Task shutdown = m.Shutdown();
            _runner.Started[0].Complete("{\"imported\":\"" + new string('a', 10000) + "\"}");
            Assert.Same(shutdown, await Task.WhenAny(shutdown, Task.Delay(TimeSpan.FromSeconds(5))));

            string log = _stderr.ToString();
            Assert.Contains("{\"imported\":\"aaa", log);
            Assert.True(log.Length < 4096 + 300, "stdout must be trimmed to 4 KB, log length " + log.Length);
        }

        [Fact]
        public async Task Client_cancel_does_not_kill_on_the_cancelling_thread()
        {
            // The server cancels from its stdin reader thread; a kill there would
            // stall ping and every other request until taskkill returns.
            var m = new McpJobManager(_runner, TimeSpan.FromSeconds(10), () => _now, _stderr);
            using (var gate = new ManualResetEventSlim(false))
            using (var cts = new CancellationTokenSource())
            {
                var read = Start(m, Inv(), cts.Token);
                await Task.Delay(50);
                _runner.Started[0].KillGate = gate;
                Task cancel = Task.Run(() => cts.Cancel());
                bool returned = await Task.WhenAny(cancel, Task.Delay(TimeSpan.FromSeconds(2))) == cancel;
                gate.Set();
                Assert.True(returned, "Cancel() blocked on KillTree");
                Assert.Equal("timeout", Meaning(await read));
                Assert.Equal(1, _runner.Started[0].KillCount);
            }
        }

        [Fact]
        public async Task Shutdown_without_write_jobs_completes_at_once()
        {
            var m = NewManager();
            await Start(m, Inv());
            Assert.True(m.Shutdown().IsCompleted);
            Assert.Equal(1, _runner.Started[0].KillCount);
        }

        [Fact]
        public async Task Inline_wait_and_poll_racing_on_one_job_both_get_the_result()
        {
            var m = new McpJobManager(_runner, TimeSpan.FromSeconds(10), () => _now, _stderr);
            var inline = Start(m, Inv("nsvci_import", JobKind.Write));
            var poll = m.PollAsync("j1", TimeSpan.FromSeconds(10));
            await Task.Delay(50);
            _runner.Started[0].Complete();

            Assert.Equal("ok", Meaning(await poll));
            Assert.Equal("ok", Meaning(await inline));
            Assert.Equal("usage", Meaning(await m.PollAsync("j1", TimeSpan.Zero)));
        }

        [Fact]
        public async Task Cancel_during_inline_wait_returns_terminal_result_inline()
        {
            var m = new McpJobManager(_runner, TimeSpan.FromSeconds(10), () => _now, _stderr);
            var inline = Start(m, Inv());
            await Task.Delay(50);
            Assert.Equal("ok", Meaning(m.Cancel("j1")));
            Assert.Equal("timeout", Meaning(await inline));
        }

        [Fact]
        public async Task ChildFinished_raised_for_every_child()
        {
            var m = NewManager();
            var seen = new List<ChildResult>();
            m.ChildFinished += (inv, r) => { lock (seen) seen.Add(r); };

            _runner.CompleteImmediately = true;
            await Start(m, Inv());
            _runner.CompleteImmediately = false;
            await Start(m, Inv());
            m.Cancel("j2");

            Assert.Equal(2, seen.Count);
        }

        [Fact]
        public async Task Progress_callback_every_10s()
        {
            var m = new McpJobManager(_runner, TimeSpan.FromMilliseconds(400), () => _now, _stderr, TimeSpan.FromMilliseconds(50));
            int calls = 0;
            var r = await m.StartAsync(Inv(), "C:\\work", CancellationToken.None, ms => Interlocked.Increment(ref calls));
            Assert.Equal("running", Meaning(r));
            Assert.InRange(calls, 3, 8);
        }
    }
}
