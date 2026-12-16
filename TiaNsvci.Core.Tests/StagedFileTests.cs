using System;
using System.IO;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // StagedFile replaced "delete the master file, then export". These tests
    // reproduce the data loss of the old order: a failing export must leave
    // the existing master file exactly as it was.
    public class StagedFileTests : IDisposable
    {
        private readonly string _dir;

        public StagedFileTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "TiaNsvci_StagedFileTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { }
        }

        private string Target(string content)
        {
            string path = Path.Combine(_dir, "FB_Motor.scl");
            if (content != null) File.WriteAllText(path, content);
            return path;
        }

        [Fact]
        public void failing_export_keeps_existing_file()
        {
            string target = Target("old");

            Assert.Throws<InvalidOperationException>(() =>
                StagedFile.Write(target, staged => throw new InvalidOperationException("Openness failed")));

            Assert.Equal("old", File.ReadAllText(target));
        }

        [Fact]
        public void failing_post_processing_keeps_existing_file()
        {
            string target = Target("old");

            Assert.Throws<InvalidOperationException>(() =>
                StagedFile.Write(target, staged =>
                {
                    File.WriteAllText(staged, "half");
                    throw new InvalidOperationException("strip failed");
                }));

            Assert.Equal("old", File.ReadAllText(target));
        }

        [Fact]
        public void export_without_file_keeps_existing_file_and_throws()
        {
            string target = Target("old");

            Assert.Throws<IOException>(() => StagedFile.Write(target, staged => { }));

            Assert.Equal("old", File.ReadAllText(target));
        }

        [Fact]
        public void successful_export_replaces_existing_file()
        {
            string target = Target("old");

            StagedFile.Write(target, staged => File.WriteAllText(staged, "new"));

            Assert.Equal("new", File.ReadAllText(target));
        }

        [Fact]
        public void successful_export_creates_missing_file()
        {
            string target = Target(null);

            StagedFile.Write(target, staged => File.WriteAllText(staged, "new"));

            Assert.Equal("new", File.ReadAllText(target));
        }

        [Fact]
        public void staged_path_has_target_file_name()
        {
            // GenerateSource checks the extension, so the staged file must
            // carry the real name - and must not be the master file itself.
            string target = Target("old");
            string seen = null;

            StagedFile.Write(target, staged => { seen = staged; File.WriteAllText(staged, "new"); });

            Assert.Equal(Path.GetFileName(target), Path.GetFileName(seen));
            Assert.NotEqual(Path.GetFullPath(target), Path.GetFullPath(seen));
        }

        [Fact]
        public void no_leftovers_next_to_target_or_in_staging()
        {
            string target = Target("old");
            string seen = null;

            StagedFile.Write(target, staged => { seen = staged; File.WriteAllText(staged, "new"); });
            try { StagedFile.Write(target, staged => throw new InvalidOperationException()); }
            catch (InvalidOperationException) { }

            Assert.Equal(new[] { target }, Directory.GetFiles(_dir));
            Assert.False(Directory.Exists(Path.GetDirectoryName(seen)));
        }

        [Fact]
        public void commit_replaces_and_leaves_source()
        {
            string target = Target("old");
            string source = Path.Combine(_dir, "source.tmp");
            File.WriteAllText(source, "new");

            StagedFile.Commit(source, target);

            Assert.Equal("new", File.ReadAllText(target));
            Assert.True(File.Exists(source));
            Assert.False(File.Exists(target + ".nsvci-new"));
        }
    }
}
