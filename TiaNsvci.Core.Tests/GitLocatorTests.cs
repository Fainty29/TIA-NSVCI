using System;
using System.IO;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class GitLocatorTests
    {
        [Fact]
        public void Finds_git_on_path()
        {
            string r = GitLocator.Resolve(@"C:\a;C:\b", @"C:\PF", @"C:\LA",
                p => p == @"C:\b\git.exe");
            Assert.Equal(@"C:\b\git.exe", r);
        }

        [Fact]
        public void Falls_back_to_program_files()
        {
            string r = GitLocator.Resolve("", @"C:\PF", @"C:\LA",
                p => p == @"C:\PF\Git\cmd\git.exe");
            Assert.Equal(@"C:\PF\Git\cmd\git.exe", r);
        }

        [Fact]
        public void Falls_back_to_local_app_data()
        {
            string r = GitLocator.Resolve(null, @"C:\PF", @"C:\LA",
                p => p == @"C:\LA\Programs\Git\cmd\git.exe");
            Assert.Equal(@"C:\LA\Programs\Git\cmd\git.exe", r);
        }

        [Fact]
        public void Returns_null_when_nowhere()
        {
            Assert.Null(GitLocator.Resolve(@"C:\a", @"C:\PF", @"C:\LA", p => false));
        }

        [Fact]
        public void Missing_executable_gives_NotFound()
        {
            GitResult r = GitService.RunProcess(
                "nsvci-no-such-exe-" + Guid.NewGuid().ToString("N"), "",
                Path.GetTempPath(), TimeSpan.FromSeconds(5));
            Assert.True(r.NotFound);
            Assert.False(r.Success);
            Assert.Equal("", r.StdErr ?? "");
            string text = r.ToDisplayText();
            int first = text.IndexOf(Strings.Git_NotFound, StringComparison.Ordinal);
            Assert.True(first >= 0);
            Assert.Equal(-1, text.IndexOf(Strings.Git_NotFound, first + 1, StringComparison.Ordinal));
        }

        [Fact]
        public void QuoteArg_handles_trailing_backslash_and_empty()
        {
            Assert.Equal("\"C:\\dir\\\\\"", GitService.QuoteArg(@"C:\dir\"));
            Assert.Equal("\"\"", GitService.QuoteArg(""));
        }
    }
}
