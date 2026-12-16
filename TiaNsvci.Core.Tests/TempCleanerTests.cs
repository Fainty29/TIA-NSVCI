using System;
using System.IO;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The GUI start used to delete ALL TiaNsvci_Compare_*/_Merge_* folders,
    // also those of a running nsvci compare/export or a second window. Now
    // only folders older than the max age go. Runs in a private temp root,
    // never in the real %TEMP%.
    public class TempCleanerTests : IDisposable
    {
        static TempCleanerTests()
        {
            TiaApiResolver.Register();
        }

        private static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _root;
        private readonly DateTime _now = DateTime.UtcNow;

        public TempCleanerTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            _culture.Dispose();
            StagedFile.TryDeleteDir(_root);
        }

        private string Folder(string name, TimeSpan age)
        {
            string dir = Path.Combine(_root, name);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "FB_Motor.scl"), "x");
            DateTime t = _now - age;
            Directory.SetCreationTimeUtc(dir, t);
            Directory.SetLastWriteTimeUtc(dir, t);
            return dir;
        }

        private string Clean()
        {
            return TempCleaner.CleanupOldTemp(_root, _now, MaxAge);
        }

        [Fact]
        public void old_compare_and_merge_folders_are_removed()
        {
            string compare = Folder("TiaNsvci_Compare_old", TimeSpan.FromHours(25));
            string merge = Folder("TiaNsvci_Merge_old", TimeSpan.FromDays(3));
            string legacy = Folder("TiaMasterTool_Compare_old", TimeSpan.FromDays(30));

            Clean();

            Assert.False(Directory.Exists(compare));
            Assert.False(Directory.Exists(merge));
            Assert.False(Directory.Exists(legacy));
        }

        [Fact]
        public void young_folders_of_a_running_cli_or_window_are_kept()
        {
            string compare = Folder("TiaNsvci_Compare_running", TimeSpan.FromMinutes(5));
            string merge = Folder("TiaNsvci_Merge_running", TimeSpan.FromHours(23));

            string summary = Clean();

            Assert.True(File.Exists(Path.Combine(compare, "FB_Motor.scl")));
            Assert.True(File.Exists(Path.Combine(merge, "FB_Motor.scl")));
            Assert.Contains("2 folders younger than 24 h kept", summary);
        }

        [Fact]
        public void old_folder_with_a_recent_change_is_kept()
        {
            string dir = Folder("TiaNsvci_Compare_reused", TimeSpan.FromDays(2));
            Directory.SetLastWriteTimeUtc(dir, _now - TimeSpan.FromMinutes(1));

            Clean();

            Assert.True(Directory.Exists(dir));
        }

        [Fact]
        public void root_backup_and_staging_folders_are_never_touched()
        {
            string backup = Folder("TiaNsvci_RootBackup_x", TimeSpan.FromDays(30));
            string stage = Folder("TiaNsvci_Stage_x", TimeSpan.FromDays(30));

            Clean();

            Assert.True(Directory.Exists(backup));
            Assert.True(Directory.Exists(stage));
        }

        [Fact]
        public void log_and_view_files_are_still_removed_right_away()
        {
            string log = Path.Combine(_root, "TiaNsvci_Log_1.txt");
            string view = Path.Combine(_root, "TiaNsvci_View_left_1.xlsx");
            File.WriteAllText(log, "x");
            File.WriteAllText(view, "x");

            string summary = Clean();

            Assert.False(File.Exists(log));
            Assert.False(File.Exists(view));
            Assert.DoesNotContain("kept", summary);
        }
    }
}
