using System;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The after-commit version stamp decision lived untestable in MainWindow
    // (audit F-08). Behavior is unchanged, now pinned by tests.
    public class VersionStampServiceTests
    {
        static VersionStampServiceTests()
        {
            TiaApiResolver.Register();
        }

        private const string Repo = @"C:\Master\Anlage";

        [Theory]
        [InlineData("abc", "")]      // no commit at all (fresh repo)
        [InlineData("abc", null)]
        [InlineData("abc", "abc")]   // nothing to commit: HEAD unchanged
        public void no_new_commit_means_nothing_to_stamp(string before, string after)
        {
            Assert.Equal(VersionStampDecision.NoNewCommit,
                VersionStampService.Decide(before, after, true, null, Repo));
        }

        [Fact]
        public void first_commit_in_an_empty_repo_is_a_new_commit()
        {
            Assert.Equal(VersionStampDecision.Stamp,
                VersionStampService.Decide("", "def", true, null, Repo));
        }

        [Fact]
        public void new_commit_without_project_is_reported()
        {
            Assert.Equal(VersionStampDecision.NoProject,
                VersionStampService.Decide("abc", "def", false, Repo, Repo));
        }

        [Fact]
        public void other_registered_master_is_skipped()
        {
            Assert.Equal(VersionStampDecision.OtherMaster,
                VersionStampService.Decide("abc", "def", true, @"C:\Master\Anlage_B", Repo));
        }

        [Theory]
        [InlineData(@"C:\Master\Anlage")]
        [InlineData(@"c:\master\anlage\")]   // case and trailing backslash
        [InlineData(null)]                    // project not registered
        [InlineData("  ")]
        public void same_or_unknown_master_is_stamped(string registered)
        {
            Assert.Equal(VersionStampDecision.Stamp,
                VersionStampService.Decide("abc", "def", true, registered, Repo));
        }

        [Fact]
        public void unknown_repo_root_never_counts_as_other_master()
        {
            Assert.False(VersionStampService.IsOtherMaster(@"C:\Master\Anlage", null));
        }
    }
}
