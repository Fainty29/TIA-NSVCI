using System.Linq;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class TiaApiLocatorTests
    {
        private const string Root = @"C:\Siemens\Automation";
        private const string V20 = Root + @"\Portal V20\PublicAPI\V20";
        private const string V21 = Root + @"\Portal V21\PublicAPI\V21";
        private const string V21Compat = Root + @"\Portal V21\PublicAPI\V20";
        private const string V20Exe = Root + @"\Portal V20\Bin\Siemens.Automation.Portal.exe";
        private const string V21Exe = Root + @"\Portal V21\Bin\Siemens.Automation.Portal.exe";

        private static bool BothInstalled(string d) =>
            d == Root + @"\Portal V20" || d == Root + @"\Portal V21";
        private static bool OnlyV20(string d) => d == Root + @"\Portal V20";

        [Fact]
        public void V20_pinned()
        {
            var r = TiaApiLocator.CandidateFolders("V20", Root, BothInstalled, V21Exe);
            Assert.Equal(new[] { V20 }, r.ToArray());
        }

        [Fact]
        public void V21_pinned_lists_v20_compat_first_for_a_v20_build()
        {
            var r = TiaApiLocator.CandidateFolders("V21", Root, OnlyV20, null);
            Assert.Equal(new[] { V21Compat, V21 }, r.ToArray());
        }

        [Fact]
        public void Auto_running_v20_with_both_installed_picks_v20()
        {
            var r = TiaApiLocator.CandidateFolders("auto", Root, BothInstalled, V20Exe);
            Assert.Equal(new[] { V20 }, r.ToArray());
        }

        [Fact]
        public void Auto_running_v21_picks_v21()
        {
            var r = TiaApiLocator.CandidateFolders("auto", Root, OnlyV20, V21Exe);
            Assert.Equal(new[] { V21Compat, V21 }, r.ToArray());
        }

        [Fact]
        public void Auto_nothing_running_prefers_v21_when_installed()
        {
            var r = TiaApiLocator.CandidateFolders("auto", Root, BothInstalled, null);
            Assert.Equal(new[] { V21Compat, V21, V20 }, r.ToArray());
        }

        [Fact]
        public void Auto_nothing_running_only_v20_installed()
        {
            var r = TiaApiLocator.CandidateFolders("auto", Root, OnlyV20, null);
            Assert.Equal(new[] { V20 }, r.ToArray());
        }

        [Fact]
        public void Unknown_setting_treated_as_auto()
        {
            var r = TiaApiLocator.CandidateFolders("bogus", Root, BothInstalled, null);
            Assert.Equal(new[] { V21Compat, V21, V20 }, r.ToArray());
        }

        // ---- launcher build selection: a pinned version must win -----------
        // Regression: once V21 is installed the launcher started the V21 build
        // even for a user who pinned V20, whose V21 assemblies then could not
        // load from the V20 API ("Could not load Siemens.Engineering.Base").

        [Fact]
        public void Build_pinned_v20_wins_over_a_running_v21_portal()
        {
            Assert.Equal("V20",
                TiaApiLocator.ChooseBuildVariant("V20", V21Exe, Root, BothInstalled, true));
        }

        [Fact]
        public void Build_pinned_v21_wins_over_a_running_v20_portal()
        {
            Assert.Equal("V21",
                TiaApiLocator.ChooseBuildVariant("V21", V20Exe, Root, BothInstalled, true));
        }

        [Fact]
        public void Build_auto_follows_the_running_portal()
        {
            Assert.Equal("V21",
                TiaApiLocator.ChooseBuildVariant("auto", V21Exe, Root, BothInstalled, true));
            Assert.Equal("V20",
                TiaApiLocator.ChooseBuildVariant("auto", V20Exe, Root, BothInstalled, true));
        }

        [Fact]
        public void Build_auto_nothing_running_uses_the_installed_portal()
        {
            Assert.Equal("V21",
                TiaApiLocator.ChooseBuildVariant("auto", null, Root, BothInstalled, true));
            Assert.Equal("V20",
                TiaApiLocator.ChooseBuildVariant("auto", null, Root, OnlyV20, true));
        }

        [Fact]
        public void Build_auto_nothing_detected_prefers_present_v21_build_else_v20()
        {
            System.Func<string, bool> none = d => false;
            Assert.Equal("V21",
                TiaApiLocator.ChooseBuildVariant("auto", null, Root, none, true));
            Assert.Equal("V20",
                TiaApiLocator.ChooseBuildVariant("auto", null, Root, none, false));
        }

        [Fact]
        public void Build_unknown_pin_is_treated_as_auto()
        {
            Assert.Equal("V21",
                TiaApiLocator.ChooseBuildVariant("bogus", V21Exe, Root, OnlyV20, true));
        }

        [Theory]
        [InlineData(@"D:\Siemens\Automation\Portal V21\Bin\Siemens.Automation.Portal.exe", @"D:\Siemens\Automation")]
        [InlineData(@"c:\program files\siemens\automation\PORTAL v20\Bin\x.exe", @"c:\program files\siemens\automation")]
        [InlineData(@"D:\Siemens\Automation\Portal V21", @"D:\Siemens\Automation")]
        public void Root_is_derived_from_portal_path(string path, string expected)
        {
            Assert.Equal(expected, TiaApiLocator.AutomationRootFromPath(path));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(@"C:\Tools\other.exe")]
        public void Root_is_null_without_portal_segment(string path)
        {
            Assert.Null(TiaApiLocator.AutomationRootFromPath(path));
        }

        [Fact]
        public void Running_portal_on_other_drive_overrides_given_root()
        {
            string exe = @"D:\Siemens\Automation\Portal V21\Bin\Siemens.Automation.Portal.exe";
            var r = TiaApiLocator.CandidateFolders("auto", Root, BothInstalled, exe);
            Assert.Equal(new[]
            {
                @"D:\Siemens\Automation\Portal V21\PublicAPI\V20",
                @"D:\Siemens\Automation\Portal V21\PublicAPI\V21"
            }, r.ToArray());
        }

        [Fact]
        public void FirstWithApi_skips_missing_v21_and_picks_v20_compat()
        {
            string hit = TiaApiLocator.FirstFolderWithApi(
                new[] { V21, V21Compat },
                f => f == System.IO.Path.Combine(V21Compat, "Siemens.Engineering.dll"));
            Assert.Equal(V21Compat, hit);
        }

        [Fact]
        public void FirstWithApi_returns_null_when_none_has_it()
        {
            Assert.Null(TiaApiLocator.FirstFolderWithApi(
                new[] { V21, V21Compat }, f => false));
        }

        [Fact]
        public void FirstWithApi_prefers_earlier_candidate()
        {
            Assert.Equal(V21, TiaApiLocator.FirstFolderWithApi(
                new[] { V21, V21Compat }, f => true));
        }

        // ---- V21 split layout: assemblies live in a "net48" child ----------

        [Fact]
        public void FirstWithApi_resolves_to_net48_child_on_a_split_install()
        {
            string baseDll = System.IO.Path.Combine(V21 + @"\net48", "Siemens.Engineering.Base.dll");
            string hit = TiaApiLocator.FirstFolderWithApi(
                new[] { V21 }, f => f == baseDll);
            Assert.Equal(V21 + @"\net48", hit);
        }

        [Fact]
        public void FirstWithApi_prefers_flat_monolithic_over_net48_split()
        {
            // A folder with both: the flat monolithic DLL wins (V20 build).
            string hit = TiaApiLocator.FirstFolderWithApi(new[] { V21Compat }, f => true);
            Assert.Equal(V21Compat, hit);
        }

        [Theory]
        [InlineData("Siemens.Engineering.dll", true)]       // monolithic (<= V20)
        [InlineData("Siemens.Engineering.Base.dll", true)]  // split (>= V21)
        [InlineData("Siemens.Engineering.Step7.dll", false)] // not a marker file
        public void HasApi_accepts_monolithic_or_split(string present, bool expected)
        {
            Assert.Equal(expected, TiaApiLocator.HasApi(
                V21, f => f == System.IO.Path.Combine(V21, present)));
        }

        [Fact]
        public void HasApi_is_false_for_null_folder()
        {
            Assert.False(TiaApiLocator.HasApi(null, f => true));
        }

        [Fact]
        public void IsSplitApiFolder_true_only_when_base_present_and_monolithic_absent()
        {
            string baseDll = System.IO.Path.Combine(V21, "Siemens.Engineering.Base.dll");
            string monoDll = System.IO.Path.Combine(V21, "Siemens.Engineering.dll");

            Assert.True(TiaApiLocator.IsSplitApiFolder(V21, f => f == baseDll));          // split
            Assert.False(TiaApiLocator.IsSplitApiFolder(V21, f => f == monoDll));         // monolithic
            Assert.False(TiaApiLocator.IsSplitApiFolder(V21, f => f == baseDll || f == monoDll)); // both -> treat as monolithic
            Assert.False(TiaApiLocator.IsSplitApiFolder(V21, f => false));                // neither
            Assert.False(TiaApiLocator.IsSplitApiFolder(null, f => true));
        }

        // ---- audit F-09: the build's own API version comes first ----------

        [Fact]
        public void V21_build_uses_v21_api_and_falls_back_to_v20_on_a_v20_portal()
        {
            Assert.Equal(new[] { V21 },
                TiaApiLocator.CandidateFolders("V21", Root, OnlyV20, null, "V21").ToArray());
            Assert.Equal(new[] { Root + @"\Portal V20\PublicAPI\V21", V20 },
                TiaApiLocator.CandidateFolders("V20", Root, OnlyV20, null, "V21").ToArray());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("20")]
        [InlineData(@"..\x")]
        public void Invalid_compiled_api_falls_back_to_v20(string compiledApi)
        {
            Assert.Equal(new[] { V21Compat, V21 },
                TiaApiLocator.CandidateFolders("V21", Root, OnlyV20, null, compiledApi).ToArray());
        }

        [Fact]
        public void Compiled_api_from_reference_version()
        {
            Assert.Equal("V20", TiaApiLocator.CompiledApiFromVersion(new System.Version(20, 0, 0, 0)));
            Assert.Equal("V21", TiaApiLocator.CompiledApiFromVersion(new System.Version(21, 0, 0, 0)));
            Assert.Equal("V20", TiaApiLocator.CompiledApiFromVersion(null));
        }

        [Fact]
        public void This_build_references_the_v20_api()
        {
            Assert.Equal("V20", TiaApiResolver.DetectCompiledApi());
        }

        [Theory]
        [InlineData(V20, true)]
        [InlineData(V20 + @"\net48", true)]          // split V20 folder still recognized
        [InlineData(V21Compat, true)]
        [InlineData(V21Compat + @"\", true)]
        [InlineData(V21Compat + @"\net48", true)]    // trailing net48 ignored for the match
        [InlineData(V21, false)]
        [InlineData(V21 + @"\net48", false)]
        [InlineData(null, false)]
        public void Fallback_folder_is_recognized(string folder, bool isCompiledApi)
        {
            Assert.Equal(isCompiledApi, TiaApiLocator.IsCompiledApiFolder(folder, "V20"));
        }
    }
}
