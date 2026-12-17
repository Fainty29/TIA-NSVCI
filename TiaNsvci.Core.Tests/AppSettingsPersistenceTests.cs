using System;
using System.IO;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // AppSettings.Load used to fall through to the migration path on any read
    // error and save defaults over the user's settings file (data loss, also
    // when the CLI read the file while the GUI was rewriting it). Save wrote
    // in place and swallowed every error. These tests pin the fixed behavior.
    public class AppSettingsPersistenceTests : IDisposable
    {
        static AppSettingsPersistenceTests()
        {
            TiaApiResolver.Register();
        }

        private const string JsonName = "TiaNsvci.settings.json";

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _dir;

        public AppSettingsPersistenceTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            _culture.Dispose();
            StagedFile.TryDeleteDir(_dir);
        }

        private string JsonPath { get { return Path.Combine(_dir, JsonName); } }

        [Theory]
        [InlineData("{ \"MasterRootPath\": \"C:\\\\Master\", ")]  // truncated
        [InlineData("")]                                          // empty
        [InlineData("not json at all")]
        public void unreadable_file_is_kept_and_defaults_are_used(string content)
        {
            File.WriteAllText(JsonPath, content);

            AppSettings s = AppSettings.Load(_dir);

            Assert.NotNull(s.LoadWarning);
            Assert.Contains(JsonPath, s.LoadWarning);
            Assert.Null(s.MasterRootPath);
            Assert.Equal("Dark", s.Theme);
            Assert.True(s.WriteVersionDbAfterCommit);
            // The original file is untouched ...
            Assert.Equal(content, File.ReadAllText(JsonPath));
            // ... and a copy sits next to it.
            Assert.Equal(content, File.ReadAllText(JsonPath + ".broken"));
        }

        // Schritt 11 removed the TiaOnWorkerThread pilot setting: a file
        // written before must still load without warning.
        [Fact]
        public void removed_pilot_setting_in_old_file_is_ignored()
        {
            File.WriteAllText(JsonPath,
                "{ \"MasterRootPath\": \"C:\\\\Master\", \"TiaOnWorkerThread\": true }");

            AppSettings s = AppSettings.Load(_dir);

            Assert.Null(s.LoadWarning);
            Assert.Equal(@"C:\Master", s.MasterRootPath);
        }

        [Fact]
        public void valid_file_round_trips_without_warning()
        {
            var original = new AppSettings
            {
                MasterRootPath = @"C:\Master",
                Theme = "Light",
                AutoCompareOnLoad = true
            };
            original.ProjectBranchMap["Anlage_C.ap20"] = "anlage-c";

            Assert.True(original.Save(_dir));
            AppSettings loaded = AppSettings.Load(_dir);

            Assert.Null(loaded.LoadWarning);
            Assert.Equal(@"C:\Master", loaded.MasterRootPath);
            Assert.Equal("Light", loaded.Theme);
            Assert.True(loaded.AutoCompareOnLoad);
            Assert.Equal("anlage-c", loaded.ProjectBranchMap["ANLAGE_C.AP20"]);
            Assert.False(File.Exists(JsonPath + ".broken"));
        }

        [Fact]
        public void save_replaces_the_file_and_leaves_no_temp_files()
        {
            var s = new AppSettings { Theme = "Light" };
            Assert.True(s.Save(_dir));
            s.Theme = "Dark";
            Assert.True(s.Save(_dir));

            Assert.Equal(new[] { JsonPath }, Directory.GetFiles(_dir));
            Assert.Equal("Dark", AppSettings.Load(_dir).Theme);
            Assert.Null(s.LastSaveError);
        }

        [Fact]
        public void loaded_instance_saves_back_to_its_own_folder()
        {
            new AppSettings { Theme = "Light" }.Save(_dir);
            AppSettings s = AppSettings.Load(_dir);

            s.Theme = "Dark";
            Assert.True(s.Save());

            Assert.Equal("Dark", AppSettings.Load(_dir).Theme);
        }

        [Fact]
        public void failed_save_is_reported_not_swallowed()
        {
            string missing = Path.Combine(_dir, "does_not_exist");
            string reported = null;
            Action<string> handler = m => reported = m;
            AppSettings.SaveFailed += handler;
            try
            {
                var s = new AppSettings();

                Assert.False(s.Save(missing));

                Assert.NotNull(s.LastSaveError);
                Assert.Contains(missing, s.LastSaveError);
                Assert.Equal(s.LastSaveError, reported);
            }
            finally
            {
                AppSettings.SaveFailed -= handler;
            }
        }

        [Fact]
        public void failed_save_keeps_the_previous_file()
        {
            new AppSettings { Theme = "Light" }.Save(_dir);
            string before = File.ReadAllText(JsonPath);

            // Target held open without delete sharing: the swap cannot happen.
            using (new FileStream(JsonPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(new AppSettings { Theme = "Dark" }.Save(_dir));
            }

            Assert.Equal(before, File.ReadAllText(JsonPath));
            Assert.Equal(new[] { JsonPath }, Directory.GetFiles(_dir));
        }

        [Fact]
        public void legacy_txt_is_migrated_to_json()
        {
            File.WriteAllLines(Path.Combine(_dir, "TiaNsvci.settings"),
                new[] { @"MasterRootPath=C:\Legacy", "Theme=Light" });

            AppSettings s = AppSettings.Load(_dir);

            Assert.Null(s.LoadWarning);
            Assert.Equal(@"C:\Legacy", s.MasterRootPath);
            Assert.True(File.Exists(JsonPath));
            Assert.Equal(@"C:\Legacy", AppSettings.Load(_dir).MasterRootPath);
        }
    }
}
