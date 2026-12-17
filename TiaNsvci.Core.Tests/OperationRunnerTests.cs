using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // OperationRunner (audit F-18 Teil 2, Schritt 5): one TIA action at a
    // time, progress, cancel, one deferred request. Pure logic, no UI.
    public class OperationRunnerTests
    {
        // Collects posted callbacks; Drain runs them like a dispatcher would.
        private sealed class QueueContext : SynchronizationContext
        {
            public readonly Queue<Action> Posted = new Queue<Action>();
            public override void Post(SendOrPostCallback d, object state) { Posted.Enqueue(() => d(state)); }
            public void Drain() { while (Posted.Count > 0) Posted.Dequeue()(); }
        }

        [Fact]
        public void second_action_is_refused_while_one_runs()
        {
            var ops = new OperationRunner(null);
            bool innerRan = false, innerAccepted = true;

            bool outer = ops.TryRun("A", () =>
            {
                Assert.True(ops.IsBusy);
                Assert.Equal("A", ops.CurrentName);
                innerAccepted = ops.TryRun("B", () => innerRan = true);
            });

            Assert.True(outer);
            Assert.False(innerAccepted);
            Assert.False(innerRan);
            Assert.False(ops.IsBusy);
            Assert.Null(ops.CurrentName);
        }

        [Fact]
        public void exception_passes_through_and_releases_the_lock()
        {
            var ops = new OperationRunner(null);
            Assert.Throws<InvalidOperationException>(() =>
                ops.TryRun("A", () => { throw new InvalidOperationException(); }));
            Assert.False(ops.IsBusy);
            Assert.True(ops.TryRun("B", () => { }));
        }

        [Fact]
        public void state_changes_are_announced_on_begin_and_end()
        {
            var ops = new OperationRunner(null);
            var seen = new List<bool>();
            ops.StateChanged += (s, e) => seen.Add(ops.IsBusy);
            ops.TryRun("A", () => { });
            Assert.Equal(new[] { true, false }, seen);
        }

        [Fact]
        public void synchronous_action_cannot_be_cancelled()
        {
            var ops = new OperationRunner(null);
            ops.TryRun("A", () =>
            {
                Assert.False(ops.CanCancel);
                ops.Cancel();   // no effect
                Assert.False(ops.IsCancelling);
            });
        }

        [Fact]
        public void deferred_request_runs_once_after_the_action()
        {
            var ctx = new QueueContext();
            var ops = new OperationRunner(ctx);
            int runs = 0;

            ops.TryRun("A", () =>
            {
                ops.RunWhenIdle(() => runs += 1);
                ops.RunWhenIdle(() => runs += 10);   // replaces the first
                Assert.Equal(0, runs);
            });
            Assert.Equal(0, runs);   // posted, not run inside the action's finally

            ctx.Drain();
            Assert.Equal(10, runs);
            ctx.Drain();
            Assert.Equal(10, runs);
        }

        [Fact]
        public void request_when_idle_runs_right_away()
        {
            var ops = new OperationRunner(null);
            bool ran = false;
            ops.RunWhenIdle(() => ran = true);
            Assert.True(ran);
        }

        [Fact]
        public async Task async_action_reports_progress_and_can_be_cancelled()
        {
            var ops = new OperationRunner(null);
            var gate = new TaskCompletionSource<bool>();
            OperationContext seen = null;

            Task<bool> run = ops.TryRunAsync("A", true, async c =>
            {
                seen = c;
                c.Progress.Report(new OperationProgress("P", 3, 10));
                await gate.Task;
                c.Token.ThrowIfCancellationRequested();
            });

            Assert.True(ops.IsBusy);
            Assert.True(ops.CanCancel);
            Assert.Equal(3, ops.LastProgress.Done);
            Assert.False(await ops.TryRunAsync("B", false, c => Task.FromResult(0)));

            ops.Cancel();
            Assert.True(ops.IsCancelling);
            Assert.False(ops.CanCancel);
            gate.SetResult(true);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.False(ops.IsBusy);
            Assert.Null(ops.LastProgress);
            Assert.True(seen.Token.IsCancellationRequested);
        }

        [Fact]
        public async Task async_action_runs_with_the_tia_worker()
        {
            var ops = new OperationRunner(null);
            using (var worker = new TiaWorker())
            {
                int result = 0;
                bool accepted = await ops.TryRunAsync("A", true, async c =>
                {
                    result = await worker.Run(t => 7, c.Token);
                });
                Assert.True(accepted);
                Assert.Equal(7, result);
                Assert.False(ops.IsBusy);
            }
        }

        [Fact]
        public void progress_from_another_thread_goes_through_the_context()
        {
            var ctx = new QueueContext();
            var ops = new OperationRunner(ctx);
            var gate = new TaskCompletionSource<bool>();
            IProgress<OperationProgress> progress = null;

            Task<bool> run = ops.TryRunAsync("A", false, c => { progress = c.Progress; return gate.Task; });

            var t = new Thread(() => progress.Report(new OperationProgress("P", 1, 2)));
            t.Start();
            t.Join();
            Assert.Null(ops.LastProgress);   // not yet: posted to the context
            ctx.Drain();
            Assert.Equal(1, ops.LastProgress.Done);

            gate.SetResult(true);
            Assert.True(run.Wait(5000));
        }

        [Fact]
        public void late_progress_of_an_ended_action_is_dropped()
        {
            var ops = new OperationRunner(null);
            IProgress<OperationProgress> old = null;
            ops.TryRunAsync("A", false, c => { old = c.Progress; return Task.FromResult(0); }).Wait();

            ops.TryRun("B", () =>
            {
                old.Report(new OperationProgress("OLD", 1, 1));
                Assert.Null(ops.LastProgress);
            });
        }
    }
}
