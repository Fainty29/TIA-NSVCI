using System;

namespace TiaNsvci
{
    // Progress of a long TIA operation (audit F-18 Teil 2, Schritt 3):
    // "<Phase>: Done of Total". Total is 0 when the count is not known in
    // advance (HMI objects are found while walking the devices). Reported by
    // the Core services only when the caller passes an IProgress; without
    // one (CLI, today's GUI) nothing changes.
    public sealed class OperationProgress
    {
        public OperationProgress(string phase, int done, int total)
        {
            Phase = phase;
            Done = done;
            Total = total;
        }

        public string Phase { get; private set; }
        public int Done { get; private set; }
        public int Total { get; private set; }

        internal static void Report(IProgress<OperationProgress> progress,
            string phase, int done, int total)
        {
            if (progress != null) progress.Report(new OperationProgress(phase, done, total));
        }
    }
}
