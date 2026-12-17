using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace TiaNsvci
{
    // Runs all TIA (Openness) work on ONE thread, one item at a time.
    //
    // Siemens does not document which thread may call Openness; the only
    // safe assumption is "create and use on the same thread". Prototype P1
    // (07.12.2026) showed V20 attach, read, export, import and compile on a
    // dedicated STA thread. The worker keeps that property and frees the UI
    // thread; it does NOT make Openness thread-safe - the serial queue makes
    // sure two calls never overlap.
    //
    // Since Schritt 11 this is the only mode: the former "inline" fallback
    // (TIA work on the UI thread) and its pilot setting are gone.
    //
    // Results always come as a Task: cancelled before start -> Canceled,
    // OperationCanceledException from the work -> Canceled, any other
    // exception -> Faulted with that exception. Nothing is swallowed.
    // A cancel never interrupts running work; the work checks its token at
    // safe points (see BlockExporter, ImportService).
    public sealed class TiaWorker : IDisposable
    {
        private readonly BlockingCollection<Action> _queue;
        private readonly Thread _thread;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly int _ownerThreadId;
        private int _disposed;

        // UTC ticks when the running work item started, 0 = idle (audit F-18
        // Teil 2, Schritt 10: watchdog). Written on the worker, read anywhere.
        private long _runningSinceTicks;

        public TiaWorker()
        {
            _queue = new BlockingCollection<Action>();
            _thread = new Thread(Loop)
            {
                Name = "TIA Openness",
                IsBackground = true   // never keeps the app alive (blocked TIA call)
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _ownerThreadId = _thread.ManagedThreadId;
        }

        // True on the thread that may touch TIA objects.
        public bool CheckAccess()
        {
            return Thread.CurrentThread.ManagedThreadId == _ownerThreadId;
        }

        // Guard for code that uses TIA objects: throws on any other thread.
        public void VerifyAccess()
        {
            if (!CheckAccess())
            {
                throw new InvalidOperationException(string.Format(Strings.Worker_WrongThread,
                    Thread.CurrentThread.ManagedThreadId, _ownerThreadId));
            }
        }

        public Task Run(Action<CancellationToken> work,
            CancellationToken cancel = default(CancellationToken))
        {
            if (work == null) throw new ArgumentNullException("work");
            return Run<bool>(t => { work(t); return true; }, cancel);
        }

        public Task<T> Run<T>(Func<CancellationToken, T> work,
            CancellationToken cancel = default(CancellationToken))
        {
            if (work == null) throw new ArgumentNullException("work");
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException("TiaWorker");

            // Continuations never run on the TIA thread.
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            // Already on the worker (work that starts more work): run now -
            // queueing it would wait for itself.
            if (CheckAccess())
            {
                Execute(tcs, work, cancel);
                return tcs.Task;
            }

            try
            {
                _queue.Add(() => Execute(tcs, work, cancel));
            }
            catch (InvalidOperationException)
            {
                // Shut down between the check above and Add.
                throw new ObjectDisposedException("TiaWorker");
            }
            return tcs.Task;
        }

        private void Execute<T>(TaskCompletionSource<T> tcs, Func<CancellationToken, T> work,
            CancellationToken cancel)
        {
            if (cancel.IsCancellationRequested || _shutdown.IsCancellationRequested)
            {
                tcs.TrySetCanceled();
                return;
            }
            Volatile.Write(ref _runningSinceTicks, DateTime.UtcNow.Ticks);
            try
            {
                tcs.TrySetResult(work(cancel));
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                Volatile.Write(ref _runningSinceTicks, 0);
            }
        }

        // Start of the work item that is running right now; null when idle.
        // A watchdog compares it with "now" - a TIA call cannot be aborted,
        // so this only tells the user that TIA has not answered for a while.
        public DateTime? RunningSinceUtc
        {
            get
            {
                long ticks = Volatile.Read(ref _runningSinceTicks);
                return ticks == 0 ? (DateTime?)null : new DateTime(ticks, DateTimeKind.Utc);
            }
        }

        private void Loop()
        {
            foreach (Action item in _queue.GetConsumingEnumerable())
            {
                item();   // Execute never throws
            }
        }

        // Stop: items not started yet end as Canceled, running work is NOT
        // interrupted (Openness calls cannot be aborted). Waits up to 'wait'
        // for the thread to end; false = still inside a TIA call (the
        // background thread then ends with the process).
        public bool Shutdown(TimeSpan wait)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return !_thread.IsAlive;
            }

            _shutdown.Cancel();
            _queue.CompleteAdding();
            if (CheckAccess()) return false;   // cannot wait for ourselves
            return _thread.Join(wait);
        }

        public void Dispose()
        {
            Shutdown(TimeSpan.FromSeconds(5));
        }
    }
}
