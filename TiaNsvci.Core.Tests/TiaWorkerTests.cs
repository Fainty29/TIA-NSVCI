using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // TiaWorker (audit F-18 Teil 2, Schritt 4): serial queue on one STA
    // thread, or inline on the creating thread. No TIA needed.
    public class TiaWorkerTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        private static T Result<T>(Task<T> task)
        {
            Assert.True(task.Wait(Wait), "task did not finish");
            return task.Result;
        }

        // Run throws these synchronously (programming errors), not via the Task.
        private static void ThrowsSync<TException>(Func<Task> call) where TException : Exception
        {
            Exception caught = null;
            try { call(); }
            catch (Exception ex) { caught = ex; }
            Assert.IsType<TException>(caught);
        }

        private static void WaitCanceled(Task task)
        {
            var ex = Assert.Throws<AggregateException>(() => task.Wait(Wait));
            Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
            Assert.True(task.IsCanceled);
        }

        // ---- worker mode ------------------------------------------------------

        [Fact]
        public void worker_runs_on_one_dedicated_sta_thread()
        {
            using (var w = new TiaWorker())
            {
                int caller = Thread.CurrentThread.ManagedThreadId;
                var ids = Enumerable.Range(0, 5)
                    .Select(_ => w.Run(t => Thread.CurrentThread.ManagedThreadId)).ToList();
                ApartmentState apartment = Result(w.Run(t => Thread.CurrentThread.GetApartmentState()));

                var distinct = ids.Select(Result).Distinct().ToList();
                Assert.Single(distinct);
                Assert.NotEqual(caller, distinct[0]);
                Assert.Equal(ApartmentState.STA, apartment);
            }
        }

        [Fact]
        public void worker_keeps_order_and_never_overlaps()
        {
            using (var w = new TiaWorker())
            {
                var order = new List<int>();
                int running = 0, maxRunning = 0;
                var tasks = Enumerable.Range(0, 20).Select(i => w.Run(t =>
                {
                    int now = Interlocked.Increment(ref running);
                    maxRunning = Math.Max(maxRunning, now);
                    Thread.Sleep(2);
                    order.Add(i);
                    Interlocked.Decrement(ref running);
                })).ToArray();

                Assert.True(Task.WaitAll(tasks, Wait));
                Assert.Equal(Enumerable.Range(0, 20), order);
                Assert.Equal(1, maxRunning);
            }
        }

        [Fact]
        public void worker_exception_faults_the_task_and_the_queue_goes_on()
        {
            using (var w = new TiaWorker())
            {
                Task<int> bad = w.Run<int>(t => { throw new InvalidOperationException("boom"); });
                Task<int> next = w.Run(t => 42);

                var ex = Assert.Throws<AggregateException>(() => bad.Wait(Wait));
                Assert.IsType<InvalidOperationException>(ex.InnerException);
                Assert.Equal("boom", ex.InnerException.Message);
                Assert.Equal(42, Result(next));
            }
        }

        [Fact]
        public void worker_cancel_before_start_skips_the_work()
        {
            using (var w = new TiaWorker())
            using (var gate = new ManualResetEventSlim())
            using (var cts = new CancellationTokenSource())
            {
                Task blocker = w.Run(t => gate.Wait(Wait));
                bool ran = false;
                Task queued = w.Run(t => { ran = true; }, cts.Token);

                cts.Cancel();   // while still queued
                gate.Set();

                Assert.True(blocker.Wait(Wait));
                WaitCanceled(queued);
                Assert.False(ran);
            }
        }

        [Fact]
        public void worker_cancel_while_running_is_up_to_the_work()
        {
            using (var w = new TiaWorker())
            using (var started = new ManualResetEventSlim())
            using (var cts = new CancellationTokenSource())
            {
                Task<int> task = w.Run(t =>
                {
                    started.Set();
                    while (!t.IsCancellationRequested) Thread.Sleep(1);
                    t.ThrowIfCancellationRequested();   // safe point
                    return 0;
                }, cts.Token);

                Assert.True(started.Wait(Wait));
                cts.Cancel();
                WaitCanceled(task);
            }
        }

        [Fact]
        public void worker_shutdown_cancels_queued_items_and_ends_the_thread()
        {
            var w = new TiaWorker();
            using (var gate = new ManualResetEventSlim())
            using (var started = new ManualResetEventSlim())
            {
                Task running = w.Run(t => { started.Set(); gate.Wait(Wait); });
                Task queued = w.Run(t => { });
                Assert.True(started.Wait(Wait));

                // Running work is not interrupted: the thread is still busy.
                Assert.False(w.Shutdown(TimeSpan.FromMilliseconds(50)));
                gate.Set();

                Assert.True(running.Wait(Wait));
                WaitCanceled(queued);
                Assert.True(w.Shutdown(Wait));
                ThrowsSync<ObjectDisposedException>(() => w.Run(t => 1));
            }
        }

        [Fact]
        public void worker_access_check_allows_only_the_worker_thread()
        {
            using (var w = new TiaWorker())
            {
                Assert.False(w.CheckAccess());
                Assert.Throws<InvalidOperationException>(() => w.VerifyAccess());
                Assert.True(Result(w.Run(t => { w.VerifyAccess(); return w.CheckAccess(); })));
            }
        }

        [Fact]
        public void work_started_from_the_worker_runs_right_away()
        {
            // Queueing it would wait for itself; it runs on the same thread.
            using (var w = new TiaWorker())
            {
                int inner = Result(w.Run(t => Result(w.Run(t2 => Thread.CurrentThread.ManagedThreadId))));
                int outer = Result(w.Run(t => Thread.CurrentThread.ManagedThreadId));
                Assert.Equal(outer, inner);
            }
        }

        [Fact]
        public void continuations_do_not_run_on_the_worker_thread()
        {
            using (var w = new TiaWorker())
            {
                int workerId = Result(w.Run(t => Thread.CurrentThread.ManagedThreadId));
                int continuationId = Result(w.Run(t => 0)
                    .ContinueWith(_ => Thread.CurrentThread.ManagedThreadId,
                        TaskContinuationOptions.ExecuteSynchronously));
                Assert.NotEqual(workerId, continuationId);
            }
        }

        [Fact]
        public void null_work_is_rejected()
        {
            using (var w = new TiaWorker())
            {
                ThrowsSync<ArgumentNullException>(() => w.Run((Func<CancellationToken, int>)null));
                ThrowsSync<ArgumentNullException>(() => w.Run((Action<CancellationToken>)null));
            }
        }

        // ---- Watchdog (Schritt 10) -------------------------------------------

        [Fact]
        public void RunningSince_IsSetOnlyWhileWorkRuns()
        {
            using (var w = new TiaWorker())
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                Assert.Null(w.RunningSinceUtc);
                DateTime before = DateTime.UtcNow;

                Task job = w.Run(t => { started.Set(); release.Wait(); });
                Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
                DateTime? running = w.RunningSinceUtc;
                Assert.NotNull(running);
                Assert.True(running.Value >= before.AddSeconds(-1));

                release.Set();
                Assert.True(job.Wait(TimeSpan.FromSeconds(5)));
                Assert.Null(w.RunningSinceUtc);
            }
        }

        [Fact]
        public void RunningSince_IsClearedAfterFailingWork()
        {
            using (var w = new TiaWorker())
            {
                Task job = w.Run(t => { throw new InvalidOperationException("x"); });
                Assert.Throws<AggregateException>(() => job.Wait(TimeSpan.FromSeconds(5)));
                Assert.Null(w.RunningSinceUtc);
            }
        }
    }
}
