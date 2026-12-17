using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace TiaNsvci
{
    // Reads many file versions through ONE "git cat-file --batch" process
    // (audit F-18). The change-origin check used to start a git process for
    // HEAD and for each of up to 15 older versions of every modified file.
    //
    // Same result as GitService.GetFileContentAtCommit (raw blob, decoded
    // like the process output there). If the batch process cannot be used
    // (start error, protocol error, timeout), the reader switches to
    // GetFileContentAtCommit for the rest of its life and records why in
    // FallbackReason - slower, never a different answer.
    //
    // Not thread-safe: one reader per compare run, disposed afterwards.
    public sealed class GitBlobReader : IDisposable
    {
        private readonly GitService _git;
        private readonly string _repoRoot;
        private readonly TimeSpan _timeout;
        private Process _process;
        private Stream _stdout;
        private Stream _stdin;

        public GitBlobReader(GitService git)
            : this(git, GitService.DefaultTimeout)
        {
        }

        internal GitBlobReader(GitService git, TimeSpan timeout)
        {
            _git = git;
            _repoRoot = git.RepoRoot;
            _timeout = timeout;
        }

        // Why the batch process is not used (null = it is, or not started yet).
        public string FallbackReason { get; private set; }

        // Content of <rev>:<relativePath>, or null if the file did not exist
        // there. Throws like GetFileContentAtCommit on a git timeout.
        public string Read(string rev, string relativePath)
        {
            string spec = rev + ":" + relativePath.Replace('\\', '/');
            if (FallbackReason == null)
            {
                try
                {
                    return ReadBatch(spec);
                }
                catch (Exception ex)
                {
                    FallbackReason = ex.Message;
                    StopProcess();
                }
            }
            return _git.GetFileContentAtCommit(rev, relativePath);
        }

        private string ReadBatch(string spec)
        {
            if (_process == null) StartProcess();

            byte[] request = new UTF8Encoding(false).GetBytes(spec + "\n");
            _stdin.Write(request, 0, request.Length);
            _stdin.Flush();

            // "<oid> <type> <size>" + LF + content + LF, or "<spec> missing".
            string header = Encoding.UTF8.GetString(ReadLine());
            string[] parts = header.Split(' ');
            long size;
            bool found = parts.Length == 3
                && IsHex(parts[0])
                && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out size);
            if (!found)
            {
                if (header.EndsWith(" missing", StringComparison.Ordinal)
                    || header.EndsWith(" ambiguous", StringComparison.Ordinal))
                {
                    return null;
                }
                throw new InvalidOperationException("git cat-file: " + header);
            }
            size = long.Parse(parts[2], CultureInfo.InvariantCulture);

            byte[] content = ReadExactly(size + 1);   // + trailing LF
            if (parts[1] != "blob") return null;     // e.g. a folder

            // Decode like the redirected output of "git show" (UTF-8 reader
            // that honors a byte order mark).
            using (var reader = new StreamReader(
                new MemoryStream(content, 0, (int)size), Encoding.UTF8, true))
            {
                return reader.ReadToEnd();
            }
        }

        private void StartProcess()
        {
            var psi = new ProcessStartInfo
            {
                FileName = GitLocator.Current ?? "git",
                Arguments = "cat-file --batch",
                WorkingDirectory = _repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            psi.EnvironmentVariables["GCM_INTERACTIVE"] = "never";

            try
            {
                _process = Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // Same clear text as GitService; Read() turns it into
                // FallbackReason and the fallback reports it as well.
                if (GitService.IsFileNotFound(ex))
                    throw new InvalidOperationException(Strings.Git_NotFound, ex);
                throw;
            }
            // Drain stderr so git can never block on a full pipe.
            _process.ErrorDataReceived += (s, e) => { };
            _process.BeginErrorReadLine();
            _stdout = _process.StandardOutput.BaseStream;
            _stdin = _process.StandardInput.BaseStream;
        }

        private byte[] ReadLine()
        {
            var line = new MemoryStream();
            var one = new byte[1];
            while (true)
            {
                if (ReadWithTimeout(one, 0, 1) == 0)
                {
                    throw new InvalidOperationException("git cat-file: unexpected end of output");
                }
                if (one[0] == (byte)'\n') return line.ToArray();
                line.WriteByte(one[0]);
            }
        }

        private byte[] ReadExactly(long count)
        {
            var buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = ReadWithTimeout(buffer, read, (int)Math.Min(count - read, 81920));
                if (n == 0)
                {
                    throw new InvalidOperationException("git cat-file: unexpected end of output");
                }
                read += n;
            }
            return buffer;
        }

        private int ReadWithTimeout(byte[] buffer, int offset, int count)
        {
            Task<int> read = _stdout.ReadAsync(buffer, offset, count);
            if (!read.Wait(_timeout))
            {
                throw new TimeoutException(string.Format(
                    "git cat-file: no answer within {0} s", (int)_timeout.TotalSeconds));
            }
            return read.Result;
        }

        private static bool IsHex(string s)
        {
            if (s.Length < 40) return false;
            foreach (char c in s)
            {
                if (!Uri.IsHexDigit(c)) return false;
            }
            return true;
        }

        private void StopProcess()
        {
            if (_process == null) return;
            try { _stdin.Close(); } catch { /* pipe already gone */ }
            if (!_process.WaitForExit(2000)) GitService.KillTree(_process);
            _process.Dispose();
            _process = null;
            _stdin = null;
            _stdout = null;
        }

        public void Dispose()
        {
            StopProcess();
        }
    }
}
