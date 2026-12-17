using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // GitService used to read stdout to the end before stderr (deadlock once
    // stderr fills its pipe), had no timeout, and ignored git's exit code:
    // error text came back as data (e.g. "fatal: ..." as branch name, an empty
    // pending list for the export guard). These tests pin the fixed behavior.
    // They need git.exe on PATH (like the tool itself).
    public class GitServiceTests : IDisposable
    {
        static GitServiceTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _dir;

        public GitServiceTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [Fact]
        public void Identity_with_special_characters_round_trips()
        {
            // Temp config file only: the real global config is never touched.
            string cfg = Path.Combine(_dir, "gitconfig");
            Assert.True(GitService.SetIdentity("Jürgen \"JJ\" O'Neil", "j.oneil+tia@example.com", cfg).Success);
            Assert.Equal("Jürgen \"JJ\" O'Neil", GitService.GetIdentityValue("user.name", cfg));
            Assert.Equal("j.oneil+tia@example.com", GitService.GetIdentityValue("user.email", cfg));
        }

        [Fact]
        public void Identity_value_of_unset_key_is_null()
        {
            string cfg = Path.Combine(_dir, "empty-gitconfig");
            File.WriteAllText(cfg, "");
            Assert.Null(GitService.GetIdentityValue("user.name", cfg));
        }

        public void Dispose()
        {
            _culture.Dispose();
            // git marks object files read-only.
            foreach (string f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }
            StagedFile.TryDeleteDir(_dir);
        }

        private void Git(string args)
        {
            GitResult r = GitService.RunProcess("git", args, _dir, TimeSpan.FromMinutes(1));
            Assert.True(r.Success, "git " + args + ": " + r.StdErr);
        }

        // Repo isolated from the user's global hooks/signing settings.
        private GitService NewRepo()
        {
            Git("init");
            Git("config user.name Test");
            Git("config user.email test@example.invalid");
            Git("config commit.gpgsign false");
            string hooks = Path.Combine(_dir, ".git", "no-hooks");
            Directory.CreateDirectory(hooks);
            Git("config core.hooksPath \"" + hooks.Replace('\\', '/') + "\"");
            return new GitService(_dir);
        }

        private void Write(string name, string text)
        {
            File.WriteAllText(Path.Combine(_dir, name), text);
        }

        [Fact]
        public void large_stderr_output_does_not_deadlock()
        {
            // ~300 KB on stderr: far beyond any pipe buffer.
            GitResult r = GitService.RunProcess("cmd.exe",
                "/c \"for /L %i in (1,1,5000) do @echo xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx 1>&2\"",
                _dir, TimeSpan.FromMinutes(1));

            Assert.False(r.TimedOut);
            Assert.Equal(0, r.ExitCode);
            Assert.True(r.StdErr.Length > 250000, "stderr length " + r.StdErr.Length);
        }

        [Fact]
        public void hanging_process_is_stopped_after_the_timeout()
        {
            var sw = Stopwatch.StartNew();
            GitResult r = GitService.RunProcess("cmd.exe", "/c ping -n 60 127.0.0.1",
                _dir, TimeSpan.FromSeconds(1));
            sw.Stop();

            Assert.True(r.TimedOut);
            Assert.False(r.Success);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), "took " + sw.Elapsed);
            Assert.Contains("1 s", r.FailureLine);
        }

        [Fact]
        public void queries_outside_a_repo_throw_instead_of_returning_error_text()
        {
            var git = new GitService(_dir);   // no git init

            Assert.Throws<GitException>(() => git.GetCurrentBranch());
            Assert.Throws<GitException>(() => git.GetPendingFiles());
            Assert.Throws<GitException>(() => git.GetBranches());
        }

        [Fact]
        public void fresh_repo_without_commit_is_not_an_error()
        {
            GitService git = NewRepo();
            Write("a.scl", "x");

            Assert.Empty(git.GetHistory());
            Assert.Equal("", git.GetCurrentCommitShortHash());
            string branch = git.GetCurrentBranch();
            Assert.NotEqual("", branch);
            Assert.NotEqual("HEAD", branch);
            Assert.Equal(new[] { "A a.scl" },
                git.GetPendingFiles().Select(f => f.Status + " " + f.Path));
        }

        [Fact]
        public void commit_then_nothing_to_commit_are_both_successful()
        {
            GitService git = NewRepo();
            Write("a.scl", "x");

            git.Commit("first");
            Assert.True(git.LastSucceeded);
            string head = git.GetHeadHashOrEmpty();
            Assert.NotEqual("", head);
            Assert.Single(git.GetHistory());

            string text = git.Commit("second");
            Assert.True(git.LastSucceeded);
            Assert.Contains(Strings.Git_NothingToCommit, text);
            Assert.Equal(head, git.GetHeadHashOrEmpty());
        }

        [Fact]
        public void crlf_warnings_are_not_parsed_as_pending_files()
        {
            GitService git = NewRepo();
            Git("config core.autocrlf true");
            Write("a.scl", "line1\nline2\n");
            git.Commit("first");
            Write("a.scl", "line1\nchanged\n");

            var pending = git.GetPendingFiles();

            Assert.Equal(new[] { "M a.scl" }, pending.Select(f => f.Status + " " + f.Path));
        }

        [Fact]
        public void refused_checkout_is_reported_as_failure()
        {
            GitService git = NewRepo();
            Write("a.scl", "x");
            git.Commit("first");

            string text = git.CheckoutBranch("does-not-exist");

            Assert.False(git.LastSucceeded);
            Assert.StartsWith("git checkout failed", text);
        }

        [Fact]
        public void branch_and_short_hash_after_a_commit()
        {
            GitService git = NewRepo();
            Write("a.scl", "x");
            git.Commit("first");
            git.CreateBranch("anlage-c");
            Assert.True(git.LastSucceeded);

            Assert.Equal("anlage-c", git.GetCurrentBranch());
            Assert.Equal(8, git.GetCurrentCommitShortHash().Length);
            Assert.Contains("anlage-c", git.GetBranches());
        }

        // Audit F-16: git's default core.quotePath=true writes umlaut paths
        // octal-escaped in quotes; they never matched a master path, so the
        // export guard missed uncommitted edits of such blocks.
        private GitService RepoWithUmlautFiles()
        {
            GitService git = NewRepo();
            Git("config core.quotePath true");   // git default, set explicitly
            Directory.CreateDirectory(Path.Combine(_dir, "Bausteine Süd"));
            Write(@"Bausteine Süd\FB_Bühne.scl", "x");
            git.Commit("first");
            return git;
        }

        [Fact]
        public void pending_paths_with_umlauts_are_plain_text()
        {
            GitService git = RepoWithUmlautFiles();
            Write(@"Bausteine Süd\FB_Bühne.scl", "changed");
            Write("Ölpumpe.scl", "new");

            var pending = git.GetPendingFiles().Select(f => f.Status + " " + f.Path).OrderBy(s => s);

            Assert.Equal(new[] { "A Ölpumpe.scl", "M Bausteine Süd/FB_Bühne.scl" }, pending);
        }

        [Fact]
        public void export_guard_sees_uncommitted_edit_of_an_umlaut_block()
        {
            GitService git = RepoWithUmlautFiles();
            Write(@"Bausteine Süd\FB_Bühne.scl", "changed");
            var pending = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in git.GetPendingFiles()) pending.Add(ExportGuard.NormPath(f.Path));

            var row = new CompareResult
            {
                RelativePath = @"Bausteine Süd\FB_Bühne.scl",
                Status = CompareStatus.Modified,
                Origin = ChangeOrigin.None
            };

            Assert.True(ExportGuard.IsAtRisk(row, pending));
        }

        [Fact]
        public void commit_files_and_file_history_with_umlauts()
        {
            GitService git = RepoWithUmlautFiles();
            string head = git.GetHeadHashOrEmpty();

            Assert.Equal(new[] { "Bausteine Süd/FB_Bühne.scl" },
                git.GetCommitFiles(head).Select(f => f.Path));
            Assert.Equal(new[] { head },
                git.GetFileCommitHashes("Bausteine Süd/FB_Bühne.scl", 5));
        }

        [Fact]
        public void merge_preview_lists_umlaut_paths_plainly()
        {
            GitService git = RepoWithUmlautFiles();
            string main = git.GetCurrentBranch();
            git.CreateBranch("anlage-süd");
            Write(@"Bausteine Süd\FB_Bühne.scl", "branch");
            git.Commit("on branch");
            git.CheckoutBranch(main);
            Write(@"Bausteine Süd\FB_Bühne.scl", "main");
            git.Commit("on main");

            Assert.Equal(new[] { "Bausteine Süd/FB_Bühne.scl" },
                git.PreviewMergeConflicts("anlage-süd"));
        }
    }
}
