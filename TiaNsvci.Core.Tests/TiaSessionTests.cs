using Xunit;

namespace TiaNsvci.Core.Tests
{
    // SameProjectFile decides whether a stale GUI connection may be re-attached
    // to a TIA process. A false "same" here once meant an import could land in
    // another project, so the near-miss cases matter most.
    public class TiaSessionTests
    {
        [Fact]
        public void same_path_matches() =>
            Assert.True(TiaSession.SameProjectFile(
                @"C:\Projekte\Anlage1\Anlage1.ap20", @"C:\Projekte\Anlage1\Anlage1.ap20"));

        [Fact]
        public void case_differences_match() =>
            Assert.True(TiaSession.SameProjectFile(
                @"C:\Projekte\Anlage1\Anlage1.ap20", @"c:\PROJEKTE\anlage1\ANLAGE1.AP20"));

        [Fact]
        public void dot_segments_are_normalised() =>
            Assert.True(TiaSession.SameProjectFile(
                @"C:\Projekte\Anlage1\Anlage1.ap20", @"C:\Projekte\x\..\Anlage1\.\Anlage1.ap20"));

        [Fact]
        public void forward_slashes_match() =>
            Assert.True(TiaSession.SameProjectFile(
                @"C:\Projekte\Anlage1\Anlage1.ap20", "C:/Projekte/Anlage1/Anlage1.ap20"));

        [Theory]
        [InlineData(@"C:\Projekte\Anlage1\Anlage1.ap20_alt")]
        [InlineData(@"C:\Projekte\Anlage1\Anlage1.ap21")]
        [InlineData(@"C:\Projekte\Anlage1_Kopie\Anlage1.ap20")]
        [InlineData(@"D:\Projekte\Anlage1\Anlage1.ap20")]
        [InlineData(@"C:\Projekte\Anlage1\Anlage")]
        public void other_project_does_not_match(string other) =>
            Assert.False(TiaSession.SameProjectFile(@"C:\Projekte\Anlage1\Anlage1.ap20", other));

        [Theory]
        [InlineData(null, @"C:\a.ap20")]
        [InlineData(@"C:\a.ap20", null)]
        [InlineData(null, null)]
        [InlineData("", "")]
        [InlineData("  ", @"C:\a.ap20")]
        [InlineData("C:\\a\0b.ap20", "C:\\a\0b.ap20")]
        public void missing_or_invalid_path_never_matches(string a, string b) =>
            Assert.False(TiaSession.SameProjectFile(a, b));
    }
}
