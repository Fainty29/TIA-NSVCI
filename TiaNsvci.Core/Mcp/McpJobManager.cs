using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TiaNsvci
{
    /// <summary>
    /// Runs every MCP tool call as a child nsvci.exe job: waits inline for a
    /// while, then hands out a job id the AI polls. Two safety rules live here:
    /// at most one TIA job at a time (Openness on one project does not take
    /// parallel callers), and write jobs are never killed - the CLI import has
    /// no rollback, so a kill could leave a half-imported project.
    /// </summary>
    public sealed class McpJobManager
    {
        private const int MaxRetained = 20;
        private static readonly TimeSpan Retention = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan MaxPollWait = TimeSpan.FromSeconds(40);
        private static readonly TimeSpan DefaultProgressInterval = TimeSpan.FromSeconds(10);
        private const string UnknownJob = "unknown or expired job id";
        // Must not invite a blind re-run: the result may have been delivered to
        // another call already, and re-running a write tool would import twice.
        private const string UnknownJobHint =
            "the result was already delivered or expired – check the state with nsvci_status/nsvci_compare before running a write tool again";

        private readonly IChildRunner _runner;
        private readonly TimeSpan _inlineWait;
        private readonly Func<DateTime> _utcNow;
        private readonly TextWriter _stderr;
        private readonly TimeSpan _progressInterval;
        private readonly object _lock = new object();
        private readonly Dictionary<string, Job> _jobs = new Dictionary<string, Job>();
        private int _nextId;

        // The invocation tells listeners which tool and arguments produced the result.
        public event Action<ToolInvocation, ChildResult> ChildFinished;

        public McpJobManager(IChildRunner runner, TimeSpan inlineWait, Func<DateTime> utcNow)
            : this(runner, inlineWait, utcNow, Console.Error)
        {
        }

        public McpJobManager(IChildRunner runner, TimeSpan inlineWait, Func<DateTime> utcNow, TextWriter stderr)
            : this(runner, inlineWait, utcNow, stderr, DefaultProgressInterval)
        {
        }

        internal McpJobManager(IChildRunner runner, TimeSpan inlineWait, Func<DateTime> utcNow, TextWriter stderr, TimeSpan progressInterval)
        {
            _runner = runner;
            _inlineWait = inlineWait;
            _utcNow = utcNow;
            _stderr = stderr;
            _progressInterval = progressInterval;
        }

        public string BusyJobId
        {
            get { lock (_lock) return RunningTiaJob()?.Id; }
        }

        public string BusyTool
        {
            get { lock (_lock) return RunningTiaJob()?.Tool; }
        }

        public async Task<ToolResult> StartAsync(ToolInvocation inv, string workDir, CancellationToken clientCancel, Action<long> onWaitingMs)
        {
            Job job;
            lock (_lock)
            {
                Purge();
                Job busy = inv.TouchesTia ? RunningTiaJob() : null;
                if (busy != null)
                    return ToolResult.Refused("job " + busy.Id + " (" + busy.Tool + ") still running – poll it with nsvci_job", null);
                job = new Job("j" + (++_nextId), inv, _utcNow());
                // Started under the lock so a second TIA call cannot slip in
                // between the busy check and the registration.
                job.Process = _runner.Start(inv.CliArgs, workDir);
                _jobs.Add(job.Id, job);
                if (inv.Kind == JobKind.Read && inv.HardTimeout.HasValue)
                    job.HardTimer = new Timer(_ => OnHardTimeout(job), null, inv.HardTimeout.Value, Timeout.InfiniteTimeSpan);
            }
            _ = job.Process.Completion.ContinueWith(t => OnChildDone(job, t),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            bool done = await WaitAsync(job, _inlineWait, clientCancel, onWaitingMs).ConfigureAwait(false);
            if (!done && clientCancel.IsCancellationRequested && job.Kind == JobKind.Read)
            {
                job.KillRequested = true;
                job.Process.KillTree();
                await job.Done.Task.ConfigureAwait(false);
                done = true;
            }
            return done ? Deliver(job) : Running(job);
        }

        public async Task<ToolResult> PollAsync(string jobId, TimeSpan wait)
        {
            Job job;
            lock (_lock)
            {
                Purge();
                job = Find(jobId);
            }
            if (job == null) return ToolResult.Usage(UnknownJob, UnknownJobHint);
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            if (wait > MaxPollWait) wait = MaxPollWait;

            bool done = await WaitAsync(job, wait, CancellationToken.None, null).ConfigureAwait(false);
            if (!done) return Running(job);
            return Deliver(job);
        }

        public ToolResult Cancel(string jobId)
        {
            Job job;
            bool kill;
            lock (_lock)
            {
                Purge();
                job = Find(jobId);
                if (job == null) return ToolResult.Usage(UnknownJob, UnknownJobHint);
                if (job.Kind == JobKind.Write)
                    return ToolResult.Refused("cannot be stopped safely – wait for it", "poll it with nsvci_job");
                // Hidden from poll/cancel at once; it stays registered (and keeps
                // the TIA slot) until the child has actually exited.
                job.Cancelled = true;
                kill = job.Result == null;
                if (kill) job.KillRequested = true;
                else _jobs.Remove(job.Id);
            }
            if (kill) job.Process.KillTree();
            return ToolResult.Ok(new Obj().Add("cancelled", jobId));
        }

        /// <summary>
        /// Server exit (stdin closed): read children are killed, write children
        /// are left to finish - their end is logged to stderr since nobody polls any more.
        /// The returned task completes when every running write child has finished;
        /// the server must await it before exiting, because the child's pipes die
        /// with the server and its next write would crash it mid-import.
        /// </summary>
        public Task Shutdown()
        {
            List<Job> toKill;
            List<Task> writes;
            lock (_lock)
            {
                var running = _jobs.Values.Where(j => j.Result == null).ToList();
                var orphans = running.Where(j => j.Kind == JobKind.Write).ToList();
                foreach (Job w in orphans) w.Orphaned = true;
                writes = orphans.Select(w => (Task)w.Done.Task).ToList();
                toKill = running.Where(j => j.Kind == JobKind.Read).ToList();
                foreach (Job r in toKill) r.KillRequested = true;
            }
            foreach (Job r in toKill) r.Process.KillTree();
            return Task.WhenAll(writes);
        }

        // Waits for the job until `wait` elapses or the client cancels; reports
        // the elapsed time every progress interval. True when the child is done.
        private async Task<bool> WaitAsync(Job job, TimeSpan wait, CancellationToken cancel, Action<long> onWaitingMs)
        {
            var clock = Stopwatch.StartNew();
            // Asynchronous continuations: the client cancels from the server's stdin
            // reader thread, and the kill that follows must not run on it.
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancel.Register(() => cancelled.TrySetResult(true)))
            {
                while (!job.Done.Task.IsCompleted && !cancel.IsCancellationRequested)
                {
                    TimeSpan remaining = wait - clock.Elapsed;
                    if (remaining <= TimeSpan.Zero) break;
                    TimeSpan slice = remaining < _progressInterval ? remaining : _progressInterval;
                    await Task.WhenAny(job.Done.Task, cancelled.Task, Task.Delay(slice)).ConfigureAwait(false);
                    if (!job.Done.Task.IsCompleted && !cancel.IsCancellationRequested && clock.Elapsed < wait)
                        onWaitingMs?.Invoke((long)clock.Elapsed.TotalMilliseconds);
                }
            }
            return job.Done.Task.IsCompleted;
        }

        private void OnHardTimeout(Job job)
        {
            lock (_lock)
            {
                if (job.Result != null) return;
                job.TimedOut = true;
                job.KillRequested = true;
            }
            job.Process.KillTree();
        }

        private void OnChildDone(Job job, Task<ChildResult> completion)
        {
            ChildResult r = completion.Status == TaskStatus.RanToCompletion && completion.Result != null
                ? completion.Result
                : new ChildResult { ExitCode = -1, Stdout = "", Stderr = "child run failed: " + completion.Exception?.GetBaseException().Message };
            job.HardTimer?.Dispose();
            bool orphaned;
            lock (_lock)
            {
                if (job.TimedOut) r.TimedOut = true;
                if (job.KillRequested) r.Killed = true;
                job.FinishedUtc = _utcNow();
                orphaned = job.Orphaned;
            }
            RaiseChildFinished(job.Invocation, r);
            lock (_lock)
            {
                job.Result = ToolResult.FromChild(r, (long)(job.FinishedUtc - job.StartedUtc).TotalMilliseconds);
                if (job.Cancelled) _jobs.Remove(job.Id);
            }
            if (orphaned)
            {
                // Nobody polls any more: stderr is the only record of what the import did.
                _stderr.WriteLine("nsvci mcp: write job " + job.Id + " (" + job.Tool + ") finished after shutdown, exit code " + r.ExitCode);
                string stdout = (r.Stdout ?? string.Empty).Trim();
                if (stdout.Length > 0) _stderr.WriteLine(ToolResult.Trim(stdout, ToolResult.StderrLimit));
            }
            job.Done.TrySetResult(true);
        }

        private void RaiseChildFinished(ToolInvocation inv, ChildResult r)
        {
            try { ChildFinished?.Invoke(inv, r); }
            catch (Exception ex)
            {
                // A failing listener must not lose the job result.
                _stderr.WriteLine("nsvci mcp: ChildFinished handler failed: " + ex.Message);
            }
        }

        // Removes the finished job and returns its result. A caller that was
        // already waiting on the job (inline call racing a poll, or a cancel
        // during the inline wait) still gets the real, terminal result - never
        // `running` for a job that no longer exists.
        private ToolResult Deliver(Job job)
        {
            lock (_lock) _jobs.Remove(job.Id);
            return job.Result;
        }

        private ToolResult Running(Job job)
        {
            return ToolResult.Running(job.Id, job.Tool, (long)(_utcNow() - job.StartedUtc).TotalMilliseconds);
        }

        // Caller holds _lock.
        private Job Find(string jobId)
        {
            Job job;
            return jobId != null && _jobs.TryGetValue(jobId, out job) && !job.Cancelled ? job : null;
        }

        // Caller holds _lock.
        private Job RunningTiaJob()
        {
            return _jobs.Values.FirstOrDefault(j => j.TouchesTia && j.Result == null);
        }

        // Caller holds _lock. Drops finished-unfetched results past retention
        // or above the cap (oldest first). Running jobs are never dropped.
        private void Purge()
        {
            DateTime now = _utcNow();
            var finished = _jobs.Values.Where(j => j.Result != null).OrderBy(j => j.FinishedUtc).ToList();
            int excess = finished.Count - MaxRetained;
            foreach (Job j in finished)
            {
                if (excess-- > 0 || now - j.FinishedUtc > Retention) _jobs.Remove(j.Id);
            }
        }

        private sealed class Job
        {
            public Job(string id, ToolInvocation inv, DateTime startedUtc)
            {
                Id = id;
                Invocation = inv;
                Tool = inv.Tool;
                Kind = inv.Kind;
                TouchesTia = inv.TouchesTia;
                StartedUtc = startedUtc;
            }

            public string Id { get; }
            public ToolInvocation Invocation { get; }
            public string Tool { get; }
            public JobKind Kind { get; }
            public bool TouchesTia { get; }
            public DateTime StartedUtc { get; }
            public IChildProcess Process;
            public Timer HardTimer;
            public DateTime FinishedUtc;
            public ToolResult Result;
            public bool TimedOut;
            public bool KillRequested;
            public bool Cancelled;
            public bool Orphaned;

            // Completes after Result is set and ChildFinished was raised.
            public readonly TaskCompletionSource<bool> Done =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
