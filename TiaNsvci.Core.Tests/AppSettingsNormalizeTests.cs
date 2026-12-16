using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class AppSettingsNormalizeTests
    {
        [Theory]
        [InlineData("v21", "V21")]
        [InlineData("V20", "V20")]
        [InlineData("v20", "V20")]
        [InlineData("AUTO", "auto")]
        [InlineData("", "auto")]
        [InlineData(null, "auto")]
        [InlineData("V99", "auto")]
        public void TiaVersion_is_canonical(string input, string expected)
        {
            Assert.Equal(expected, AppSettings.NormalizeTiaVersion(input));
        }

        [Theory]
        [InlineData("DE", "de")]
        [InlineData("En", "en")]
        [InlineData("de", "de")]
        [InlineData("Auto", "auto")]
        [InlineData("fr", "auto")]
        [InlineData(null, "auto")]
        public void Language_is_canonical(string input, string expected)
        {
            Assert.Equal(expected, AppSettings.NormalizeLanguage(input));
        }
    }
}
