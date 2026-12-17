using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The change-origin check read every file version with its own git
    // process (HEAD + log + up to 15 x show per modified file, audit F-18).
    // GitBlobReader reads them through one "git cat-file --batch"; it must
    // return exactly what GetFileContentAtCommit returns.
    // Needs git.exe on PATH (like the tool itself).
    public class GitBlobReaderTests : IDisposable
    {
        static GitBlobReaderTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _dir;

        public GitBlobReaderTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            _culture.Dispose();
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

        private GitService NewRepo()
        {
            Git("init");
            Git("config user.name Test");
            Git("config user.email test@example.invalid");
            Git("config commit.gpgsign false");
            Git("config core.autocrlf false");
            string hooks = Path.Combine(_dir, ".git", "no-hooks");
            Directory.CreateDirectory(hooks);
            Git("config core.hooksPath \"" + hooks.Replace('\\', '/') + "\"");
            return new GitService(_dir);
        }

        private void WriteBytes(string rel, byte[] content)
        {
            string path = Path.Combine(_dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, content);
        }

        private void Write(string rel, string text)
        {
            WriteBytes(rel, new UTF8Encoding(false).GetBytes(text));
        }

        [Fact]
        public void reads_the_same_as_git_show_for_every_version()
        {
            GitService git = NewRepo();
            string rel = @"Bausteine Süd\FB_Bühne.scl";
            Write(rel, "FUNCTION_BLOCK \"FB_Bühne\"\r\nv1\r\n");
            git.Commit("v1");
            string first = git.GetHeadHashOrEmpty();
            // BOM + umlauts, like an Openness XML export.
            WriteBytes(rel, Encoding.UTF8.GetPreamble()
                .Concat(new UTF8Encoding(false).GetBytes("<Ä>v2</Ä>\n")).ToArray());
            Write("other.scl", "x");
            git.Commit("v2");

            using (var blobs = new GitBlobReader(git))
            {
                foreach (string rev in new[] { "HEAD", first })
                {
                    Assert.Equal(git.GetFileContentAtCommit(rev, rel), blobs.Read(rev, rel));
                }
                Assert.Equal("x", blobs.Read("HEAD", "other.scl"));
                Assert.Null(blobs.FallbackReason);
            }
        }

        [Fact]
        public void missing_file_or_version_is_null()
        {
            GitService git = NewRepo();
            Write("a.scl", "x");
            git.Commit("first");

            using (var blobs = new GitBlobReader(git))
            {
                Assert.Null(blobs.Read("HEAD", "does not exist.scl"));
                Assert.Null(blobs.Read("0000000000000000000000000000000000000000", "a.scl"));
                Assert.Equal("x", blobs.Read("HEAD", "a.scl"));   // still in sync
                Assert.Null(blobs.FallbackReason);
            }
        }

        [Fact]
        public void repo_without_commit_reads_null()
        {
            GitService git = NewRepo();
            using (var blobs = new GitBlobReader(git))
            {
                Assert.Null(blobs.Read("HEAD", "a.scl"));
            }
        }

        [Fact]
        public void unusable_batch_process_falls_back_and_says_why()
        {
            // Not a repo: cat-file exits at once -> fallback to git show,
            // which also finds nothing. The reason is kept, not swallowed.
            var git = new GitService(_dir);
            using (var blobs = new GitBlobReader(git))
            {
                Assert.Null(blobs.Read("HEAD", "a.scl"));
                Assert.NotNull(blobs.FallbackReason);
            }
        }

        [Theory]
        [InlineData("master", "v1", ChangeOrigin.Master)]
        [InlineData("v1", "project", ChangeOrigin.Project)]
        [InlineData("master", "project", ChangeOrigin.Both)]
        public void change_origin_is_unchanged(string masterText, string projectText,
            ChangeOrigin expected)
        {
            GitService git = NewRepo();
            Write("FB.scl", "line\nv1\n");
            git.Commit("v1");
            Write("FB.scl", "line\n" + masterText + "\n");
            string project = Path.Combine(_dir, "..", Path.GetFileName(_dir) + "_project.scl");
            File.WriteAllText(project, "line\n" + projectText + "\n");
            try
            {
                var row = new CompareResult
                {
                    RelativePath = "FB.scl",
                    LeftFullPath = Path.Combine(_dir, "FB.scl"),
                    RightFullPath = project,
                    Status = CompareStatus.Modified
                };

                CompareService.ClassifyChangeOrigin(git, row);

                Assert.Equal(expected, row.Origin);
            }
            finally
            {
                File.Delete(project);
            }
        }
    }
}
