using System;
using System.Threading;

namespace TiaNsvci
{
    // Machine-wide lock around project writes (import, export into the
    // project, version DB), so the GUI and the nsvci CLI never write into the
    // same TIA project at the same time. Release on the acquiring thread.
    public sealed class OpennessWriteLock : IDisposable
    {
        private const string MutexName = @"Local\TiaNsvci.OpennessWrite";
        private Mutex _mutex;

        private OpennessWriteLock(Mutex mutex)
        {
            _mutex = mutex;
        }

        // Null if another process holds the lock past the timeout.
        public static OpennessWriteLock TryAcquire(TimeSpan timeout)
        {
            var m = new Mutex(false, MutexName);
            bool owned;
            try
            {
                owned = m.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                // Previous holder crashed; the lock is ours now.
                owned = true;
            }
            if (!owned)
            {
                m.Dispose();
                return null;
            }
            return new OpennessWriteLock(m);
        }

        public void Dispose()
        {
            if (_mutex == null) return;
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            _mutex.Dispose();
            _mutex = null;
        }
    }
}
