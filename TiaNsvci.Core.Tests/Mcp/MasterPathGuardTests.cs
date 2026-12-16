using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class MasterPathGuardTests
    {
        [Fact]
        public void Accepts_relative_path_with_forward_slashes()
        {
            Assert.True(MasterPathGuard.TryResolve("C:\\m", "PLC/Blocks/A.scl", out string full, out string error));
            Assert.Equal("C:\\m\\PLC\\Blocks\\A.scl", full);
            Assert.Null(error);
        }

        [Theory]
        [InlineData("..\\x")]
        [InlineData("a\\..\\..\\x")]
        [InlineData("C:\\other\\x")]
        [InlineData("\\\\server\\s\\x")]
        [InlineData(".git\\config")]
        [InlineData("sub\\.GIT\\x")]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        [InlineData("..\\m2\\x")]
        public void Refuses_escapes_and_git(string relative)
        {
            Assert.False(MasterPathGuard.TryResolve("C:\\m", relative, out string full, out string error));
            Assert.Null(full);
            Assert.False(string.IsNullOrEmpty(error));
        }
    }
}
