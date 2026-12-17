using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace TiaNsvci
{
    // One entry in the commit history.
    public class GitCommit
    {
        public string Hash { get; set; }      // short hash, e.g. "a1b2c3d"
        public string Date { get; set; }
        public string Author { get; set; }
        public string Message { get; set; }

        // Convenience for the GUI.
        public string Display
        {
            get { return Hash + "  " + Date + "  " + Message; }
        }
    }

    // One file changed within a commit.
    public class GitChangedFile
    {
        public string Status { get; set; }   // A / M / D (added/modified/deleted)
        public string Path { get; set; }     // repo-relative path

        // Human-readable status for the GUI.
        public string StatusText
        {
            get
            {
                switch ((Status ?? "").Substring(0,
                    Math.Min(1, (Status ?? "").Length)))
                {
                    case "A": return Strings.Git_StatusNew;
                    case "M": return Strings.Git_StatusModified;
                    case "D": return Strings.Git_StatusDeleted;
                    case "R": return Strings.Git_StatusRenamed;
                    default: return Status;
                }
            }
        }
    }

    // Outcome of one git process: exit code, both streams kept apart, and
    // whether it had to be stopped after the timeout.
    public class GitResult
    {
        public string Command { get; set; }   // first argument, e.g. "commit"
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
        public bool TimedOut { get; set; }
        public int TimeoutSeconds { get; set; }
        public bool NotFound { get; set; }   // git.exe could not be started

        public bool Success
        {
            get { return !TimedOut && ExitCode == 0; }
        }

        // One line saying what went wrong (empty on success).
        public string FailureLine
        {
            get
            {
                if (NotFound)
                    return Strings.Git_NotFound;
                if (TimedOut)
                    return string.Format(Strings.Git_TimedOut, Command, TimeoutSeconds);
                if (ExitCode != 0)
                    return string.Format(Strings.Git_Failed, Command, ExitCode);
                return "";
            }
        }

        // Text for the user: failure line on top (if any), then git's own
        // output. git writes normal progress info to stderr too, so both
        // streams are shown, as before.
        public string ToDisplayText()
        {
            string output = (StdOut ?? "") + (StdErr ?? "");
            return Success ? output : FailureLine + Environment.NewLine + output;
        }
    }

    // A git query failed (exit code, timeout). Thrown instead of handing the
    // error text on as if it were data (branch name, file list, ...).
    public class GitException : Exception
    {
        public GitResult Result { get; private set; }

        public GitException(GitResult result)
            : base(BuildMessage(result))
        {
            Result = result;
        }

        private static string BuildMessage(GitResult r)
        {
            string err = (r.StdErr ?? "").Trim();
            return err.Length == 0 ? r.FailureLine : r.FailureLine + " " + err;
        }
    }

    // Thin wrapper around the installed git.exe command line.
    // The master folder IS the repository root.
    //
    // Failure handling (audit F-07):
    //   - Queries whose result drives decisions (branch, pending files,
    //     history, ...) throw GitException instead of returning error text.
    //   - Actions (commit, checkout, merge, reset, push, ...) return git's
    //     text for display, with a failure line on top, and set
    //     LastSucceeded so callers do not report success on a refusal.
    public class GitService
    {
        // Local operations; generous, a hang must not freeze forever.
        internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

        // Network: push to / create the backup on a server share.
        internal static readonly TimeSpan NetworkTimeout = TimeSpan.FromMinutes(5);

        private readonly string _repoRoot;

        internal string RepoRoot { get { return _repoRoot; } }

        public GitService(string repoRoot)
        {
            _repoRoot = repoRoot;
        }

        // Outcome of the last action method (Commit, CheckoutBranch, ...).
        public bool LastSucceeded { get; private set; }

        // Is this folder already a git repo? (has a .git directory)
        public bool IsRepository()
        {
            return Directory.Exists(Path.Combine(_repoRoot, ".git"));
        }

        // git init  - turn the master folder into a repo.
        public string InitRepository()
        {
            return Action("init");
        }

        // git status (short form) - what changed since last commit?
        public string GetStatus()
        {
            return Action("status --short");
        }

        // git add -A  +  git commit -m "message"
        public string Commit(string message)
        {
            // Stage everything first. If that fails, do not commit a partial
            // index.
            GitResult add = Run("add -A");
            if (!add.Success)
            {
                LastSucceeded = false;
                return add.ToDisplayText();
            }
            string addText = add.ToDisplayText();

            // Anything staged at all? Exit code 0 = no differences. Decided
            // by exit code, not by git's (possibly localized) message text.
            GitResult staged = Run("diff --cached --quiet");
            if (staged.TimedOut || staged.ExitCode > 1)
            {
                LastSucceeded = false;
                return addText + Environment.NewLine + staged.ToDisplayText();
            }
            if (staged.ExitCode == 0)
            {
                LastSucceeded = true;
                return addText + Environment.NewLine + Strings.Git_NothingToCommit;
            }

            // Commit with the given message. Quotes around the message.
            string commitOut = Action("commit -m \"" + EscapeQuotes(message) + "\"");
            return addText + Environment.NewLine + commitOut;
        }

        // git log - parse into a list of commits.
        public List<GitCommit> GetHistory(int maxCount = 100)
        {
            var commits = new List<GitCommit>();

            // Custom format: hash | date | author | subject
            // %h short hash, %ad date, %an author, %s subject.
            string format = "%h|%ad|%an|%s";
            GitResult r = Run(
                "log --max-count=" + maxCount
                + " --date=format:\"%Y-%m-%d %H:%M\" --pretty=format:\"" + format + "\"");
            if (!r.Success)
            {
                // A fresh repo without any commit has no history - not an error.
                if (!r.TimedOut && !HasHead()) return commits;
                throw new GitException(r);
            }
            string output = r.StdOut;

            if (string.IsNullOrWhiteSpace(output))
            {
                return commits;
            }

            foreach (string line in output.Split('\n'))
            {
                string trimmed = line.Trim('\r', ' ');
                if (string.IsNullOrEmpty(trimmed)) continue;

                string[] parts = trimmed.Split(new[] { '|' }, 4);
                if (parts.Length < 4) continue;

                commits.Add(new GitCommit
                {
                    Hash = parts[0],
                    Date = parts[1],
                    Author = parts[2],
                    Message = parts[3]
                });
            }

            return commits;
        }

        // List the files changed in a specific commit, with their status
        // letter (A=added, M=modified, D=deleted, R=renamed). Compares the
        // commit against its first parent.
        public List<GitChangedFile> GetCommitFiles(string commitHash)
        {
            // --name-status gives "M\tpath" lines; --no-renames keeps it simple.
            string output = Query(
                "show --no-renames --name-status --pretty=format:%x00 "
                + commitHash);

            return ParseNameStatus(output);
        }

        // Get the textual diff of one file in one commit (vs its parent).
        public string GetFileDiffInCommit(string commitHash, string relativePath)
        {
            // git show <hash> -- <path> shows that file's patch for the commit.
            return Action("show --no-renames " + commitHash
                + " -- \"" + relativePath + "\"");
        }

        // All pending changes vs HEAD: tracked (staged + unstaged) AND
        // untracked (new, never seen by git). Since Commit() does "git add -A"
        // first, everything returned here WILL land in the next commit - so
        // this is the honest "what am I about to commit?" list.
        //
        // Throws GitException if git fails: an empty list would tell the
        // export guard "nothing uncommitted" and let it overwrite master edits.
        public List<GitChangedFile> GetPendingFiles()
        {
            // Tracked changes vs HEAD (staged AND unstaged combined). A repo
            // without a commit has no HEAD: then only the index counts.
            string tracked = Query(HasHead()
                ? "diff HEAD --no-renames --name-status"
                : "diff --cached --no-renames --name-status");
            var files = ParseNameStatus(tracked);

            // Untracked files: git sees them but they are not in the index.
            // Marked as "A" (new/added) to match the tracked convention.
            string untracked = Query("ls-files --others --exclude-standard");
            foreach (string raw in untracked.Split('\n'))
            {
                string path = raw.Trim('\r', ' ');
                if (string.IsNullOrEmpty(path)) continue;

                files.Add(new GitChangedFile
                {
                    Status = "A",
                    Path = path
                });
            }

            return files;
        }

        // Unified-diff of one pending file vs HEAD.
        // For untracked files (no HEAD version) git diff HEAD produces
        // nothing, so we synthesize a "new file" diff by comparing against
        // /dev/null via git diff --no-index (works on Windows too).
        public string GetPendingFileDiff(string relativePath)
        {
            GitResult tracked = Run(
                "diff HEAD --no-renames -- \"" + relativePath + "\"");
            if (tracked.Success && !string.IsNullOrWhiteSpace(tracked.StdOut))
            {
                return tracked.StdOut;
            }

            // Fallback: file is untracked, show it as a full-add diff.
            // --no-index accepts absolute paths, exit code 1 is normal for
            // "differences found" and does not indicate an error.
            string full = Path.Combine(_repoRoot, relativePath);
            GitResult r = Run(
                "diff --no-index --no-renames -- /dev/null \""
                + full + "\"");
            if (!r.TimedOut && (r.ExitCode == 0 || r.ExitCode == 1))
            {
                return r.StdOut;
            }
            return r.ToDisplayText();
        }

        // Commit hashes (newest first, up to maxCount) that changed the given
        // file. Used to find the master commit a project export corresponds to,
        // so the change-origin classification can use the true common ancestor
        // as baseline instead of blindly using HEAD (which the auto-header hook
        // advances past the project on every commit).
        public List<string> GetFileCommitHashes(string relativePath, int maxCount)
        {
            var list = new List<string>();
            string spec = relativePath.Replace('\\', '/');
            GitResult r = Run("log -n " + maxCount
                + " --format=%H -- \"" + spec + "\"");
            if (!r.Success)
            {
                if (!r.TimedOut && !HasHead()) return list;  // no commit yet
                throw new GitException(r);
            }

            foreach (string raw in r.StdOut.Split('\n'))
            {
                string h = raw.Trim();
                if (h.Length < 7) continue;

                bool allHex = true;
                foreach (char c in h)
                {
                    if (!Uri.IsHexDigit(c)) { allHex = false; break; }
                }
                if (allHex) list.Add(h);
            }
            return list;
        }

        // Get the full content of a file AS IT WAS at a given commit.
        // Returns null if the file did not exist there. A timeout throws:
        // null would wrongly mean "file did not exist".
        public string GetFileContentAtCommit(string commitHash,
            string relativePath)
        {
            // git show <hash>:<path> prints the blob at that revision.
            // Forward slashes are required in the pathspec for git.
            string spec = commitHash + ":" + relativePath.Replace('\\', '/');
            GitResult r = Run("show \"" + spec + "\"");
            if (r.TimedOut) throw new GitException(r);
            return r.Success ? r.StdOut : null;
        }

        // Restore a SINGLE file in the working tree to its state at a commit.
        // This overwrites the current file on disk but does not touch others.
        public string RestoreFileFromCommit(string commitHash,
            string relativePath)
        {
            // "git checkout <hash> -- <path>" restores just that path.
            return Action("checkout " + commitHash
                + " -- \"" + relativePath + "\"");
        }

        // Reset the ENTIRE working tree to a commit (hard). Destructive:
        // discards uncommitted changes and moves the branch pointer. Use only
        // with an explicit user confirmation.
        public string HardResetToCommit(string commitHash)
        {
            return Action("reset --hard " + commitHash);
        }

        // -------------------------------------------------------------------
        // Branch operations (for per-machine variants: main + anlage-a/b/c...)
        // -------------------------------------------------------------------

        // The name of the currently checked-out branch (e.g. "main").
        // symbolic-ref also works in a fresh repo without commits; a
        // detached HEAD gives "HEAD" (as rev-parse --abbrev-ref did).
        public string GetCurrentBranch()
        {
            GitResult r = Run("symbolic-ref --short -q HEAD");
            if (r.Success) return r.StdOut.Trim();
            if (!r.TimedOut && r.ExitCode == 1) return "HEAD";
            throw new GitException(r);
        }

        // Full hash of HEAD, or "" when it cannot be resolved (empty repo,
        // git failure). Used to detect whether a commit really created a new
        // commit: the human-readable commit output is not reliable for that
        // (e.g. "nothing to commit" is also non-empty text).
        public string GetHeadHashOrEmpty()
        {
            GitResult r = Run("rev-parse HEAD");
            return r.Success ? r.StdOut.Trim() : "";
        }

        // Short (8-char) hash of the current HEAD commit - the version
        // identifier written into the PLC's DB_VersionInfo. "" when the repo
        // has no commit yet; any other failure throws.
        public string GetCurrentCommitShortHash()
        {
            GitResult r = Run("rev-parse --short=8 --verify -q HEAD");
            if (r.Success) return r.StdOut.Trim();
            if (!r.TimedOut && r.ExitCode == 1) return "";
            throw new GitException(r);
        }

        // All local branch names. The current one has no marker here; use
        // GetCurrentBranch to know which is active.
        public List<string> GetBranches()
        {
            var branches = new List<string>();
            string output = Query("branch --format=%(refname:short)");
            foreach (string raw in output.Split('\n'))
            {
                string name = raw.Trim();
                if (name.Length > 0)
                {
                    branches.Add(name);
                }
            }
            return branches;
        }

        // True if there are uncommitted changes in the working tree. Switching
        // branches with a dirty tree is risky, so callers check this first.
        public bool HasUncommittedChanges()
        {
            string output = Query("status --porcelain");
            return !string.IsNullOrWhiteSpace(output);
        }

        // Switch to an existing branch. Returns git's output (with a failure
        // line if the switch was refused, e.g. dirty tree); see LastSucceeded.
        public string CheckoutBranch(string branchName)
        {
            return Action("checkout \"" + branchName + "\"");
        }

        // Create a new branch from the current HEAD and switch to it.
        public string CreateBranch(string branchName)
        {
            return Action("checkout -b \"" + branchName + "\"");
        }

        // Merge another branch INTO the current one (e.g. merge "main" into
        // "anlage-c" to bring shared fixes into that machine). A merge with
        // conflicts ends with exit code 1 -> LastSucceeded false.
        public string MergeBranch(string sourceBranch)
        {
            return Action("merge \"" + sourceBranch + "\"");
        }

        // Preview which files WOULD conflict if 'sourceBranch' were merged
        // into the current branch - WITHOUT touching the working tree or
        // performing any merge. This is the safety check the user runs
        // before committing to a real merge.
        //
        // Approach: find the common ancestor of both branches, then find
        // which files changed on EACH side since that point. A file changed
        // on BOTH sides is a real conflict candidate (Git may sometimes
        // resolve such a case automatically if the changes don't overlap
        // line-for-line, so this list is intentionally conservative - it
        // flags "could conflict", not "will definitely conflict").
        public List<string> PreviewMergeConflicts(string sourceBranch)
        {
            string currentBranch = GetCurrentBranch();

            // Common ancestor commit of both branches. Exit code 1 = none.
            GitResult r = Run(
                "merge-base \"" + currentBranch + "\" \"" + sourceBranch + "\"");
            if (!r.Success && (r.TimedOut || r.ExitCode != 1))
            {
                throw new GitException(r);
            }
            string mergeBase = r.Success ? r.StdOut.Trim() : "";

            if (string.IsNullOrEmpty(mergeBase))
            {
                // No common history (e.g. unrelated branches) - cannot
                // determine a sensible diff; report nothing rather than
                // guessing.
                return new List<string>();
            }

            var changedOnCurrent = GetChangedFilesSince(mergeBase, "HEAD");
            var changedOnSource = GetChangedFilesSince(mergeBase, sourceBranch);

            changedOnCurrent.IntersectWith(changedOnSource);

            var result = new List<string>(changedOnCurrent);
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        // Files changed between 'fromCommit' and 'toRef' (name-only).
        private HashSet<string> GetChangedFilesSince(string fromCommit,
            string toRef)
        {
            string output = Query("diff --name-only \"" + fromCommit
                + "\" \"" + toRef + "\"");

            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in output.Split('\n'))
            {
                string path = raw.Trim('\r', ' ');
                if (path.Length > 0)
                {
                    set.Add(path);
                }
            }
            return set;
        }

        // -------------------------------------------------------------------
        // Backup to a server drive (a "bare" repo acts as the backup target).
        // -------------------------------------------------------------------

        // Create the bare repo on the server (once) and register it as a
        // remote called "backup". backupPath e.g. \\server\share\TiaMaster.git
        public string SetupBackup(string backupPath)
        {
            var sb = new StringBuilder();

            // 1) Create the bare repository on the server if it doesn't exist.
            if (!Directory.Exists(backupPath))
            {
                Directory.CreateDirectory(backupPath);
            }

            // git init --bare "<backupPath>"  - run in the backup folder.
            GitResult init = RunProcess("git", "init --bare", backupPath, NetworkTimeout);
            sb.AppendLine(init.ToDisplayText());
            if (!init.Success)
            {
                LastSucceeded = false;
                return sb.ToString();
            }

            // 2) Register (or update) the remote "backup" in our local repo.
            // Remove first in case it already exists (fails harmlessly when
            // it does not), then add fresh.
            Run("remote remove backup");
            sb.AppendLine(Action("remote add backup \"" + backupPath + "\""));

            return sb.ToString();
        }

        // Push everything (all branches) to the backup remote.
        public string PushBackup()
        {
            // --all pushes all local branches; this also sends new commits.
            return Action("push backup --all", NetworkTimeout);
        }

        // -------------------------------------------------------------------
        // Core: run git in the repo folder.
        // -------------------------------------------------------------------

        // True if HEAD resolves (the repo has at least one commit).
        private bool HasHead()
        {
            GitResult r = Run("rev-parse --verify -q HEAD");
            if (r.TimedOut) throw new GitException(r);
            return r.Success;
        }

        private GitResult Run(string arguments)
        {
            return RunProcess("git", arguments, _repoRoot, DefaultTimeout);
        }

        // Query: stdout only, any failure throws.
        private string Query(string arguments)
        {
            GitResult r = Run(arguments);
            if (!r.Success) throw new GitException(r);
            return r.StdOut;
        }

        // Action: text for display, outcome in LastSucceeded.
        private string Action(string arguments)
        {
            return Action(arguments, DefaultTimeout);
        }

        // Sets user.name / user.email. configFile == null writes the global
        // config; otherwise that file (tests).
        public static GitResult SetIdentity(string name, string email, string configFile)
        {
            string scope = IdentityScope(configFile);
            GitResult r = RunProcess("git", "config " + scope + " user.name " + QuoteArg(name),
                IdentityWorkingDir(), DefaultTimeout);
            if (!r.Success)
                return r;
            return RunProcess("git", "config " + scope + " user.email " + QuoteArg(email),
                IdentityWorkingDir(), DefaultTimeout);
        }

        // Value of a config key as git itself would use it for a commit:
        // configFile == null reads without scope (system, global and the
        // GIT_* environment, from a folder outside any repository);
        // otherwise only that file (tests). Null when unset (git exits 1)
        // or git is missing. Writing (SetIdentity) still goes to --global.
        public static string GetIdentityValue(string key, string configFile)
        {
            string scope = configFile == null ? "" : IdentityScope(configFile) + " ";
            GitResult r = RunProcess("git", "config " + scope + "--get " + QuoteArg(key),
                IdentityWorkingDir(), DefaultTimeout);
            if (!r.Success)
                return null;
            string value = (r.StdOut ?? "").TrimEnd('\r', '\n');
            return value.Length == 0 ? null : value;
        }

        private static string IdentityScope(string configFile)
        {
            return configFile == null ? "--global" : "--file " + QuoteArg(configFile);
        }

        private static string IdentityWorkingDir()
        {
            return Path.GetTempPath();
        }

        // Quotes one argument for a Windows command line (CommandLineToArgvW
        // rules): backslashes only matter in front of a quote.
        internal static string QuoteArg(string value)
        {
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in value ?? "")
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                    sb.Append('\\', backslashes * 2 + 1).Append('"');
                else
                    sb.Append('\\', backslashes).Append(c);
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2).Append('"');
            return sb.ToString();
        }

        private string Action(string arguments, TimeSpan timeout)
        {
            GitResult r = RunProcess("git", arguments, _repoRoot, timeout);
            LastSucceeded = r.Success;
            return r.ToDisplayText();
        }

        // Runs a process with both streams read concurrently (reading stdout
        // to the end first deadlocks once stderr fills its pipe buffer), a
        // timeout that kills the whole process tree, and no interactive
        // credential prompts (they would wait forever on an invisible
        // console). Internal for tests (fileName other than git).
        // git gets core.quotePath=false: with git's default (true) paths with
        // umlauts come back as "B\303\274hne.scl" and never match a master
        // path - the export guard missed uncommitted edits (audit F-16).
        // Output is read as UTF-8 (below), which is what git then writes.
        internal static GitResult RunProcess(string fileName, string arguments,
            string workingDir, TimeSpan timeout)
        {
            bool isGit = string.Equals(fileName, "git", StringComparison.OrdinalIgnoreCase);
            var psi = new ProcessStartInfo
            {
                FileName = isGit ? (GitLocator.Current ?? "git") : fileName,
                Arguments = isGit ? "-c core.quotePath=false " + arguments : arguments,
                WorkingDirectory = workingDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            psi.EnvironmentVariables["GCM_INTERACTIVE"] = "never";

            var result = new GitResult
            {
                Command = FirstToken(arguments),
                TimeoutSeconds = (int)timeout.TotalSeconds
            };

            Process started;
            try
            {
                started = Process.Start(psi);
            }
            catch (Win32Exception ex) when (IsFileNotFound(ex))
            {
                // FailureLine carries the text; StdErr stays empty so
                // ToDisplayText does not show it twice.
                result.NotFound = true;
                result.ExitCode = -1;
                return result;
            }

            using (var process = started)
            {
                // Nothing is ever typed in: a prompt reading stdin gets EOF.
                process.StandardInput.Close();

                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                {
                    result.TimedOut = true;
                    KillTree(process);
                }

                // A killed grandchild may still hold a pipe open; do not wait
                // for its streams forever.
                result.StdOut = Collect(stdout);
                result.StdErr = Collect(stderr);
                result.ExitCode = process.HasExited ? process.ExitCode : -1;
            }
            return result;
        }

        // 2 = file not found, 3 = path not found; other start errors
        // (access denied, bad working directory) are not "git missing".
        internal static bool IsFileNotFound(Win32Exception ex)
        {
            return ex.NativeErrorCode == 2 || ex.NativeErrorCode == 3;
        }

        private static string Collect(Task<string> read)
        {
            try
            {
                return read.Wait(TimeSpan.FromSeconds(5)) ? read.Result : "";
            }
            catch (AggregateException)
            {
                return "";
            }
        }

        // git may have started helpers (ssh, remote-https, credential
        // manager); Process.Kill would only end git.exe itself.
        internal static void KillTree(Process process)
        {
            try
            {
                var psi = new ProcessStartInfo("taskkill",
                    "/T /F /PID " + process.Id)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var kill = Process.Start(psi))
                {
                    kill.WaitForExit(5000);
                }
            }
            catch
            {
                // Fall through to Kill below.
            }
            try
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit(5000);
            }
            catch
            {
                // Already gone.
            }
        }

        private static string FirstToken(string arguments)
        {
            string a = (arguments ?? "").Trim();
            int space = a.IndexOf(' ');
            return space < 0 ? a : a.Substring(0, space);
        }

        // "<status>\t<path>" lines (diff/show --name-status).
        private static List<GitChangedFile> ParseNameStatus(string output)
        {
            var files = new List<GitChangedFile>();
            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim('\r', ' ', '\0');
                if (string.IsNullOrEmpty(line)) continue;

                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;

                string status = line.Substring(0, tab).Trim();
                string path = line.Substring(tab + 1).Trim();
                if (path.Length == 0) continue;

                files.Add(new GitChangedFile
                {
                    Status = status,
                    Path = path
                });
            }
            return files;
        }

        private string EscapeQuotes(string s)
        {
            return s.Replace("\"", "'");
        }
    }
}
