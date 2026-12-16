using System;
using System.IO;
using Xunit;

namespace TiaNsvci
{
    public class LegacyFileMigrationTests : IDisposable
    {
        private readonly string _dir;

        public LegacyFileMigrationTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "nsvci-mig-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            Directory.Delete(_dir, true);
        }

        private string P(string name)
        {
            return Path.Combine(_dir, name);
        }

        [Fact]
        public void Copies_old_json_when_new_missing()
        {
            const string content = "{\"MasterRootPath\":\"C:\\m\"}";
            File.WriteAllText(P("TiaMasterTool.settings.json"), content);

            LegacyFileMigration.MigrateIfNeeded(_dir);

            Assert.Equal(content, File.ReadAllText(P("TiaNsvci.settings.json")));
            Assert.True(File.Exists(P("TiaMasterTool.settings.json")));
        }

        [Fact]
        public void Does_not_overwrite_existing_new_file()
        {
            File.WriteAllText(P("TiaMasterTool.settings.json"), "old");
            File.WriteAllText(P("TiaNsvci.settings.json"), "new");

            LegacyFileMigration.MigrateIfNeeded(_dir);

            Assert.Equal("new", File.ReadAllText(P("TiaNsvci.settings.json")));
        }

        [Fact]
        public void Copies_legacy_txt_and_machines_json()
        {
            File.WriteAllText(P("TiaMasterTool.settings"), "a=b");
            File.WriteAllText(P("TiaMasterTool.machines.json"), "{}");

            LegacyFileMigration.MigrateIfNeeded(_dir);

            Assert.Equal("a=b", File.ReadAllText(P("TiaNsvci.settings")));
            Assert.Equal("{}", File.ReadAllText(P("TiaNsvci.machines.json")));
        }

        [Fact]
        public void No_files_is_noop()
        {
            LegacyFileMigration.MigrateIfNeeded(_dir);

            Assert.Empty(Directory.GetFiles(_dir));
        }

        private string MakeDir(string name)
        {
            string d = P(name);
            Directory.CreateDirectory(d);
            return d;
        }

        [Fact]
        public void CopyUserData_copies_all_known_files()
        {
            string src = MakeDir("src"), dst = MakeDir("dst");
            File.WriteAllText(Path.Combine(src, "TiaNsvci.settings.json"), "s");
            File.WriteAllText(Path.Combine(src, "TiaNsvci.machines.json"), "m");
            File.WriteAllText(Path.Combine(src, "UsageStats.json"), "u");

            Assert.Equal(3, LegacyFileMigration.CopyUserData(src, dst));

            Assert.Equal("s", File.ReadAllText(Path.Combine(dst, "TiaNsvci.settings.json")));
            Assert.Equal("m", File.ReadAllText(Path.Combine(dst, "TiaNsvci.machines.json")));
            Assert.Equal("u", File.ReadAllText(Path.Combine(dst, "UsageStats.json")));
        }

        [Fact]
        public void CopyUserData_renames_old_tool_files()
        {
            string src = MakeDir("src"), dst = MakeDir("dst");
            File.WriteAllText(Path.Combine(src, "TiaMasterTool.machines.json"), "old");

            Assert.Equal(1, LegacyFileMigration.CopyUserData(src, dst));

            Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "TiaNsvci.machines.json")));
        }

        [Fact]
        public void CopyUserData_never_overwrites_target()
        {
            string src = MakeDir("src"), dst = MakeDir("dst");
            File.WriteAllText(Path.Combine(src, "TiaNsvci.settings.json"), "A");
            File.WriteAllText(Path.Combine(dst, "TiaNsvci.settings.json"), "B");

            Assert.Equal(0, LegacyFileMigration.CopyUserData(src, dst));

            Assert.Equal("B", File.ReadAllText(Path.Combine(dst, "TiaNsvci.settings.json")));
        }

        [Fact]
        public void CopyUserData_missing_source_dir_returns_zero()
        {
            Assert.Equal(0, LegacyFileMigration.CopyUserData(P("nope"), MakeDir("dst")));
        }

        [Fact]
        public void ImportUserData_replaces_defaults_and_keeps_backup()
        {
            string src = MakeDir("src"), dst = MakeDir("dst");
            File.WriteAllText(Path.Combine(src, "TiaMasterTool.settings.json"), "old");
            File.WriteAllText(Path.Combine(dst, "TiaNsvci.settings.json"), "defaults");
            File.WriteAllText(Path.Combine(dst, "TiaNsvci.machines.json"), "keep");

            Assert.Equal(1, LegacyFileMigration.ImportUserData(src, dst));

            Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "TiaNsvci.settings.json")));
            Assert.Equal("defaults", File.ReadAllText(
                Path.Combine(dst, "TiaNsvci.settings.json.before-import")));
            // Nothing in the source for machines: target untouched, no backup.
            Assert.Equal("keep", File.ReadAllText(Path.Combine(dst, "TiaNsvci.machines.json")));
            Assert.False(File.Exists(Path.Combine(dst, "TiaNsvci.machines.json.before-import")));
        }

        [Fact]
        public void ImportUserData_prefers_new_name_when_source_has_both()
        {
            string src = MakeDir("src"), dst = MakeDir("dst");
            File.WriteAllText(Path.Combine(src, "TiaNsvci.settings.json"), "new");
            File.WriteAllText(Path.Combine(src, "TiaMasterTool.settings.json"), "old");
            File.WriteAllText(Path.Combine(dst, "TiaNsvci.settings.json"), "defaults");

            Assert.Equal(1, LegacyFileMigration.ImportUserData(src, dst));

            Assert.Equal("new", File.ReadAllText(Path.Combine(dst, "TiaNsvci.settings.json")));
        }

        [Fact]
        public void CountImportable_matches_what_ImportUserData_copies()
        {
            string src = MakeDir("src"), dst = MakeDir("dst");
            File.WriteAllText(Path.Combine(src, "TiaNsvci.settings.json"), "new");
            File.WriteAllText(Path.Combine(src, "TiaMasterTool.settings.json"), "old");
            File.WriteAllText(Path.Combine(src, "TiaMasterTool.machines.json"), "m");
            File.WriteAllText(Path.Combine(dst, "TiaNsvci.settings.json"), "defaults");

            int counted = LegacyFileMigration.CountImportable(src, dst);

            // Dry run: nothing changed yet.
            Assert.Equal("defaults", File.ReadAllText(Path.Combine(dst, "TiaNsvci.settings.json")));
            Assert.False(File.Exists(Path.Combine(dst, "TiaNsvci.machines.json")));
            Assert.Equal(2, counted);
            Assert.Equal(counted, LegacyFileMigration.ImportUserData(src, dst));
        }

        [Fact]
        public void CountImportable_empty_or_same_folder_is_zero()
        {
            string src = MakeDir("src"), dst = MakeDir("dst");
            Assert.Equal(0, LegacyFileMigration.CountImportable(src, dst));

            File.WriteAllText(Path.Combine(dst, "TiaMasterTool.settings.json"), "old");
            Assert.Equal(0, LegacyFileMigration.CountImportable(dst, dst));
        }

        [Fact]
        public void ImportUserData_same_folder_changes_nothing()
        {
            string dir = MakeDir("same");
            File.WriteAllText(Path.Combine(dir, "TiaNsvci.settings.json"), "s");

            Assert.Equal(0, LegacyFileMigration.ImportUserData(dir, dir));

            Assert.Equal("s", File.ReadAllText(Path.Combine(dir, "TiaNsvci.settings.json")));
            Assert.False(File.Exists(Path.Combine(dir, "TiaNsvci.settings.json.before-import")));
        }
    }
}
