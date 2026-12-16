using System.Collections.Generic;
using System.Threading.Tasks;

namespace TiaNsvci
{
    /// <summary>Starts child nsvci.exe runs. An interface so the job manager can be tested without real processes.</summary>
    public interface IChildRunner
    {
        IChildProcess Start(IList<string> args, string workingDirectory);
    }

    /// <summary>A started child. Completion ends once the process has exited and both pipes are drained.</summary>
    public interface IChildProcess
    {
        Task<ChildResult> Completion { get; }

        /// <summary>Kills the child and everything it started. Never called for write jobs.</summary>
        void KillTree();
    }
}
