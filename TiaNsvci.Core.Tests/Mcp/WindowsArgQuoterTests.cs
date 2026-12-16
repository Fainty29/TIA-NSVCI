using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class WindowsArgQuoterTests
    {
        [Fact]
        public void Plain_args_stay_unquoted_and_spaces_are_quoted()
        {
            Assert.Equal("a \"b c\"", WindowsArgQuoter.Join(new[] { "a", "b c" }));
        }

        [Fact]
        public void Embedded_quote_is_escaped()
        {
            Assert.Equal("\"x\\\"y\"", WindowsArgQuoter.Join(new[] { "x\"y" }));
        }

        [Fact]
        public void Trailing_backslash_is_doubled_only_when_quoted()
        {
            Assert.Equal("\"C:\\my dir\\\\\"", WindowsArgQuoter.Join(new[] { @"C:\my dir\" }));
            Assert.Equal(@"C:\dir\", WindowsArgQuoter.Join(new[] { @"C:\dir\" }));
        }

        [Fact]
        public void Backslashes_before_quote_are_doubled_plus_one()
        {
            Assert.Equal("\"a\\\\\\\"b\"", WindowsArgQuoter.Join(new[] { "a\\\"b" }));
        }

        [Fact]
        public void Empty_arg_becomes_empty_quotes()
        {
            Assert.Equal("\"\"", WindowsArgQuoter.Join(new[] { "" }));
        }
    }
}
