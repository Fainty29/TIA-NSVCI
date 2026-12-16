using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace TiaNsvci
{
    /// <summary>
    /// Runs a child process with stdout/stderr captured as UTF-8. Both pipes are
    /// drained concurrently: reading one to the end before the other deadlocks
    /// as soon as the child fills the other pipe's buffer (a 2 MB compare result).
    /// </summary>
    public sealed class ProcessChildRunner : IChildRunner
    {
        private readonly string _exePath;

        public ProcessChildRunner(string exePath)
        {
            _exePath = exePath;
        }

        public IChildProcess Start(IList<string> args, string workingDirectory)
        {
            var utf8 = new UTF8Encoding(false);
            var psi = new ProcessStartInfo(_exePath, WindowsArgQuoter.Join(args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = utf8,
                StandardErrorEncoding = utf8,
            };
            if (!string.IsNullOrEmpty(workingDirectory)) psi.WorkingDirectory = workingDirectory;
            var process = Process.Start(psi);
            // The child must never read the MCP server's stdin (JSON-RPC).
            process.StandardInput.Close();
            return new ChildProcess(process);
        }

        private sealed class ChildProcess : IChildProcess
        {
            private readonly Process _process;
            private volatile bool _killed;

            public ChildProcess(Process process)
            {
                _process = process;
                Completion = CollectAsync();
            }

            public Task<ChildResult> Completion { get; }

            private async Task<ChildResult> CollectAsync()
            {
                Task<string> stdout = _process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = _process.StandardError.ReadToEndAsync();
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                _process.WaitForExit();
                var result = new ChildResult
                {
                    ExitCode = _process.ExitCode,
                    Stdout = stdout.Result,
                    Stderr = stderr.Result,
                    Killed = _killed,
                };
                _process.Dispose();
                return result;
            }

            // net48 has no Process.Kill(entireProcessTree). taskkill /T also ends
            // grandchildren that would otherwise keep the pipes open.
            public void KillTree()
            {
                _killed = true;
                int pid;
                try
                {
                    if (_process.HasExited) return;
                    pid = _process.Id;
                }
                catch (InvalidOperationException) { return; } // already exited / disposed
                bool killed = false;
                try
                {
                    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/T /F /PID " + pid)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        // taskkill prints "SUCCESS: ..." - it must not reach the server's stdout.
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    using (var taskkill = Process.Start(psi))
                    {
                        taskkill.StandardOutput.ReadToEndAsync();
                        taskkill.StandardError.ReadToEndAsync();
                        killed = taskkill.WaitForExit(10000) && taskkill.ExitCode == 0;
                    }
                }
                // KillTree runs on timer and cancel paths that have nowhere to
                // report to; a child that already exited needs no kill anyway.
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                if (killed) return;
                // taskkill missing, hung or failed: at least end the child itself.
                try { _process.Kill(); }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { } // already exited / disposed
            }
        }
    }
}
