using Xunit;

namespace TiaNsvci
{
    public class AppPathsTests
    {
        [Fact]
        public void Portable_marker_keeps_data_next_to_exe()
        {
            Assert.Equal(@"C:\app", AppPaths.ResolveDataDir(@"C:\app",
                @"C:\U\AppData\Roaming", p => p == @"C:\app\portable.txt"));
        }

        [Fact]
        public void Portable_marker_one_level_up_keeps_data_at_that_root()
        {
            // Launcher layout: the app runs from {app}\V20, a single
            // portable.txt sits at {app} and covers both sub-builds.
            Assert.Equal(@"C:\app", AppPaths.ResolveDataDir(@"C:\app\V20",
                @"C:\U\AppData\Roaming", p => p == @"C:\app\portable.txt"));
        }

        [Fact]
        public void Portable_marker_in_exe_dir_wins_over_parent()
        {
            Assert.Equal(@"C:\app\V20", AppPaths.ResolveDataDir(@"C:\app\V20",
                @"C:\U\AppData\Roaming",
                p => p == @"C:\app\V20\portable.txt" || p == @"C:\app\portable.txt"));
        }

        [Fact]
        public void Without_marker_uses_appdata_subfolder()
        {
            Assert.Equal(@"C:\U\AppData\Roaming\TIA NSVCI", AppPaths.ResolveDataDir(
                @"C:\app", @"C:\U\AppData\Roaming", p => false));
        }

        private const string Exe = @"C:\app";
        private const string Data = @"C:\U\AppData\Roaming\TIA NSVCI";

        [Fact]
        public void IsFirstStart_true_when_no_data_anywhere()
        {
            Assert.True(AppPaths.IsFirstStart(Exe, Data, false, p => false));
        }

        [Fact]
        public void IsFirstStart_false_when_data_dir_has_settings()
        {
            Assert.False(AppPaths.IsFirstStart(Exe, Data, false,
                p => p == Data + @"\TiaNsvci.settings.json"));
        }

        [Fact]
        public void IsFirstStart_false_for_in_place_updater_with_data_next_to_exe()
        {
            Assert.False(AppPaths.IsFirstStart(Exe, Data, false,
                p => p == Exe + @"\TiaNsvci.machines.json"));
        }

        [Fact]
        public void IsFirstStart_false_for_in_place_updater_with_old_tool_name()
        {
            Assert.False(AppPaths.IsFirstStart(Exe, Data, false,
                p => p == Exe + @"\TiaMasterTool.settings.json"));
        }

        [Fact]
        public void IsFirstStart_portable_only_looks_at_exe_dir_as_data_dir()
        {
            Assert.True(AppPaths.IsFirstStart(Exe, Exe, true, p => false));
            Assert.False(AppPaths.IsFirstStart(Exe, Exe, true,
                p => p == Exe + @"\TiaMasterTool.machines.json"));
        }

        private static string Temp()
        {
            string d = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "nsvci-ap-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(d);
            return d;
        }

        [Fact]
        public void EnsureMigrated_copies_usage_stats_into_empty_data_dir()
        {
            string exe = Temp(), data = Temp();
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(exe, "UsageStats.json"), "u");
                AppPaths.EnsureMigrated(exe, data, false);
                Assert.Equal("u", System.IO.File.ReadAllText(
                    System.IO.Path.Combine(data, "UsageStats.json")));
            }
            finally { System.IO.Directory.Delete(exe, true); System.IO.Directory.Delete(data, true); }
        }

        [Fact]
        public void EnsureMigrated_copies_missing_files_when_settings_already_exist()
        {
            string exe = Temp(), data = Temp();
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(exe, "TiaNsvci.settings.json"), "old");
                System.IO.File.WriteAllText(System.IO.Path.Combine(exe, "TiaNsvci.machines.json"), "m");
                System.IO.File.WriteAllText(System.IO.Path.Combine(exe, "UsageStats.json"), "u");
                System.IO.File.WriteAllText(System.IO.Path.Combine(data, "TiaNsvci.settings.json"), "new");
                AppPaths.EnsureMigrated(exe, data, false);
                Assert.Equal("new", System.IO.File.ReadAllText(
                    System.IO.Path.Combine(data, "TiaNsvci.settings.json")));
                Assert.Equal("m", System.IO.File.ReadAllText(
                    System.IO.Path.Combine(data, "TiaNsvci.machines.json")));
                Assert.Equal("u", System.IO.File.ReadAllText(
                    System.IO.Path.Combine(data, "UsageStats.json")));
            }
            finally { System.IO.Directory.Delete(exe, true); System.IO.Directory.Delete(data, true); }
        }

        [Fact]
        public void EnsureMigrated_portable_still_renames_old_files()
        {
            string exe = Temp();
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(exe, "TiaMasterTool.machines.json"), "m");
                AppPaths.EnsureMigrated(exe, exe, true);
                Assert.Equal("m", System.IO.File.ReadAllText(
                    System.IO.Path.Combine(exe, "TiaNsvci.machines.json")));
            }
            finally { System.IO.Directory.Delete(exe, true); }
        }
    }
}
