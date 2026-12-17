using System;
using System.Threading;
using System.Threading.Tasks;

namespace TiaNsvci
{
    // What a running operation gets from the OperationRunner.
    public sealed class OperationContext
    {
        internal OperationContext(CancellationToken token, IProgress<OperationProgress> progress)
        {
            Token = token;
            Progress = progress;
        }

        public CancellationToken Token { get; private set; }
        public IProgress<OperationProgress> Progress { get; private set; }
    }

    // One TIA action at a time (audit F-18 Teil 2, Schritt 5): busy state,
    // progress for the status line, cancel, and at most one deferred request
    // (the save watcher) that runs once the current action has ended.
    //
    // UI-free so it can be tested; used from the UI thread only (not
    // thread-safe). Progress reports from any thread are passed to the
    // creating thread's SynchronizationContext; reports of an action that
    // has already ended are dropped. A busy runner refuses a new action
    // instead of queueing it - the caller tells the user.
    //
    // The UI thread is single-threaded, so "busy" is re-entry: a timer, a
    // second window or a click while a dialog of the running action is open.
    // Code that runs INSIDE an action must call the inner method directly,
    // not the guarded entry point.
    public sealed class OperationRunner
    {
        private readonly SynchronizationContext _context;
        private CancellationTokenSource _cts;
        private Action _pending;
        private int _id;

        public OperationRunner()
            : this(SynchronizationContext.Current)
        {
        }

        // context: where progress and deferred requests run (UI dispatcher);
        // null = directly on the reporting thread.
        public OperationRunner(SynchronizationContext context)
        {
            _context = context;
        }

        public bool IsBusy { get; private set; }
        public string CurrentName { get; private set; }
        public bool CanCancel { get { return _cts != null && !_cts.IsCancellationRequested; } }
        public bool IsCancelling { get { return _cts != null && _cts.IsCancellationRequested; } }
        public OperationProgress LastProgress { get; private set; }

        // Busy state, name, cancel availability or progress changed.
        public event EventHandler StateChanged;

        // Synchronous action on the calling thread (today's inline flows; no
        // cancel). False = another action is running, body not called.
        // Exceptions of the body pass through unchanged.
        public bool TryRun(string name, Action body)
        {
            if (body == null) throw new ArgumentNullException("body");
            if (IsBusy) return false;
            Begin(name, null);
            try
            {
                body();
            }
            finally
            {
                End();
            }
            return true;
        }

        // Asynchronous action (TiaWorker phases, from Schritt 6). False = busy.
        // cancellable: offers Cancel; the body checks context.Token at safe
        // points. Exceptions (also OperationCanceledException) pass through.
        public async Task<bool> TryRunAsync(string name, bool cancellable,
            Func<OperationContext, Task> body)
        {
            if (body == null) throw new ArgumentNullException("body");
            if (IsBusy) return false;
            var cts = cancellable ? new CancellationTokenSource() : null;
            OperationContext context = Begin(name, cts);
            try
            {
                await body(context);
            }
            finally
            {
                End();
                if (cts != null) cts.Dispose();
            }
            return true;
        }

        // Request a stop at the next safe point. No effect when nothing
        // cancellable runs.
        public void Cancel()
        {
            if (!CanCancel) return;
            _cts.Cancel();
            Raise();
        }

        // Run now when idle, otherwise once the current action has ended. Only
        // the latest deferred request is kept (a second save while a compare
        // runs needs one compare afterwards, not two).
        public void RunWhenIdle(Action action)
        {
            if (action == null) throw new ArgumentNullException("action");
            if (!IsBusy)
            {
                action();
                return;
            }
            _pending = action;
        }

        private OperationContext Begin(string name, CancellationTokenSource cts)
        {
            IsBusy = true;
            CurrentName = name;
            LastProgress = null;
            _cts = cts;
            int id = ++_id;
            var progress = new RunnerProgress(this, id);
            Raise();
            return new OperationContext(cts != null ? cts.Token : CancellationToken.None, progress);
        }

        private void End()
        {
            IsBusy = false;
            CurrentName = null;
            LastProgress = null;
            _cts = null;
            _id++;   // late progress of the ended action is dropped
            Raise();

            Action pending = _pending;
            _pending = null;
            if (pending == null) return;
            // After the current event has unwound, not inside its finally.
            if (_context != null) _context.Post(_ => pending(), null);
            else pending();
        }

        private void OnProgress(int id, OperationProgress value)
        {
            if (id != _id || !IsBusy) return;
            LastProgress = value;
            Raise();
        }

        private void Raise()
        {
            EventHandler h = StateChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        private sealed class RunnerProgress : IProgress<OperationProgress>
        {
            private readonly OperationRunner _owner;
            private readonly int _id;

            public RunnerProgress(OperationRunner owner, int id)
            {
                _owner = owner;
                _id = id;
            }

            public void Report(OperationProgress value)
            {
                SynchronizationContext ctx = _owner._context;
                if (ctx == null || SynchronizationContext.Current == ctx)
                {
                    _owner.OnProgress(_id, value);
                }
                else
                {
                    ctx.Post(_ => _owner.OnProgress(_id, value), null);
                }
            }
        }
    }
}
