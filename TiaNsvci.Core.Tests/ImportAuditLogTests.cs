using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // Behaviour of the persistent import audit log (spec: import-audit-log).
    // Needs git.exe on PATH for the FillGitState dirty tests, like GitServiceTests.
    public class ImportAuditLogTests : IDisposable
    {
        static ImportAuditLogTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _dir;

        public ImportAuditLogTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tmt_audit_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            _culture.Dispose();
            if (Directory.Exists(_dir))
            {
                foreach (string f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                }
                StagedFile.TryDeleteDir(_dir);
            }
        }

        private string LogPath => Path.Combine(_dir, ".nsvci", "import-log.jsonl");

        private static ImportAuditEntry SampleEntry()
        {
            return new ImportAuditEntry
            {
                Ts = DateTimeOffset.Now,
                Actor = "ai",
                ActorName = "claude-code",
                Origin = "Projekt X – Chat: Servo",
                Project = "ProjX",
                Plc = "PLC_1",
                MasterDirty = false,
                Files = new List<string> { "ProgramBlocks/FC_Servo.scl" },
                Compile = "blocks",
                CompileOk = true,
                ToolVersion = "1.2.3"
            };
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
            string hooks = Path.Combine(_dir, ".git", "no-hooks");
            Directory.CreateDirectory(hooks);
            Git("config core.hooksPath \"" + hooks.Replace('\\', '/') + "\"");
            return new GitService(_dir);
        }

        [Fact]
        public void Append_writes_one_valid_json_line_and_omits_empty_optionals()
        {
            ImportAuditLog.Append(_dir, SampleEntry());

            string[] lines = File.ReadAllLines(LogPath);
            Assert.Single(lines);

            var o = (Dictionary<string, object>)JsonRead.Parse(lines[0]);
            Assert.Equal("ai", o["actor"]);
            Assert.Equal("claude-code", o["actorName"]);
            Assert.Equal("Projekt X – Chat: Servo", o["origin"]);
            Assert.Equal("blocks", o["compile"]);
            Assert.Equal(true, o["compileOk"]);
            Assert.False(o.ContainsKey("sessionId"));
            Assert.False(o.ContainsKey("transcript"));
            Assert.False(o.ContainsKey("masterCommit"));
        }

        [Fact]
        public void Append_records_failed_count_only_when_nonzero()
        {
            ImportAuditLog.Append(_dir, SampleEntry());          // Failed defaults to 0
            ImportAuditEntry partial = SampleEntry();
            partial.Failed = 2;
            ImportAuditLog.Append(_dir, partial);

            string[] lines = File.ReadAllLines(LogPath);
            Assert.False(((Dictionary<string, object>)JsonRead.Parse(lines[0])).ContainsKey("failed"));
            Assert.Equal(2, ((Dictionary<string, object>)JsonRead.Parse(lines[1]))["failed"]);
        }

        [Fact]
        public void Append_compile_none_omits_compileOk()
        {
            ImportAuditEntry e = SampleEntry();
            e.Compile = "none";
            e.CompileOk = null;
            ImportAuditLog.Append(_dir, e);

            var o = (Dictionary<string, object>)JsonRead.Parse(File.ReadAllLines(LogPath)[0]);
            Assert.Equal("none", o["compile"]);
            Assert.False(o.ContainsKey("compileOk"));
        }

        [Fact]
        public void Read_returns_newest_first()
        {
            ImportAuditEntry first = SampleEntry();
            first.Origin = "first";
            ImportAuditEntry second = SampleEntry();
            second.Origin = "second";
            ImportAuditLog.Append(_dir, first);
            ImportAuditLog.Append(_dir, second);

            IReadOnlyList<ImportAuditEntry> read = ImportAuditLog.Read(_dir);

            Assert.Equal(2, read.Count);
            Assert.Equal("second", read[0].Origin);
            Assert.Equal("first", read[1].Origin);
        }

        [Fact]
        public void Read_missing_file_is_empty()
        {
            Assert.Empty(ImportAuditLog.Read(_dir));
        }

        [Fact]
        public void Read_skips_a_corrupt_line()
        {
            ImportAuditLog.Append(_dir, SampleEntry());
            File.AppendAllText(LogPath, "this is not json\n");
            ImportAuditLog.Append(_dir, SampleEntry());

            Assert.Equal(2, ImportAuditLog.Read(_dir).Count);
        }

        [Fact]
        public void Append_two_concurrent_calls_produce_two_parseable_lines()
        {
            ImportAuditEntry a = SampleEntry();
            a.Origin = "A";
            ImportAuditEntry b = SampleEntry();
            b.Origin = "B";

            Parallel.Invoke(
                () => ImportAuditLog.Append(_dir, a),
                () => ImportAuditLog.Append(_dir, b));

            string[] lines = File.ReadAllLines(LogPath);
            Assert.Equal(2, lines.Length);
            var origins = lines
                .Select(l => (string)((Dictionary<string, object>)JsonRead.Parse(l))["origin"])
                .OrderBy(s => s).ToArray();
            Assert.Equal(new[] { "A", "B" }, origins);
        }

        [Fact]
        public void FillGitState_no_repo_sets_empty_commit_and_not_dirty()
        {
            var e = new ImportAuditEntry();
            ImportAuditLog.FillGitState(_dir, e);   // _dir is not a git repo
            Assert.Equal("", e.MasterCommit);
            Assert.False(e.MasterDirty);
        }

        [Fact]
        public void FillGitState_only_nsvci_change_is_not_dirty_other_file_is_dirty()
        {
            GitService git = NewRepo();
            File.WriteAllText(Path.Combine(_dir, "block.scl"), "v1");
            Git("add -A");
            Git("commit -m init");

            // Only an untracked .nsvci/ log file -> not dirty.
            ImportAuditLog.Append(_dir, SampleEntry());
            var clean = new ImportAuditEntry();
            ImportAuditLog.FillGitState(_dir, clean);
            Assert.False(clean.MasterDirty);
            Assert.Equal(git.GetCurrentCommitShortHash(), clean.MasterCommit);

            // A changed tracked file outside .nsvci/ -> dirty.
            File.WriteAllText(Path.Combine(_dir, "block.scl"), "v2");
            var dirty = new ImportAuditEntry();
            ImportAuditLog.FillGitState(_dir, dirty);
            Assert.True(dirty.MasterDirty);
        }

        [Fact]
        public void ResolveActor_ai_maps_to_claude_code()
        {
            string name;
            string actor = ImportAuditLog.ResolveActor("ai", out name);
            Assert.Equal("ai", actor);
            Assert.Equal("claude-code", name);
        }

        [Fact]
        public void ResolveActor_default_is_operator_with_windows_user()
        {
            string name;
            string actor = ImportAuditLog.ResolveActor(null, out name);
            Assert.Equal("operator", actor);
            Assert.Equal(Environment.UserName, name);
        }

        [Fact]
        public void Append_to_unwritable_location_does_not_throw()
        {
            // A FILE where the .nsvci directory must go makes CreateDirectory fail.
            File.WriteAllText(Path.Combine(_dir, ".nsvci"), "blocker");
            ImportAuditLog.Append(_dir, SampleEntry());   // must swallow the IOException
        }
    }
}
