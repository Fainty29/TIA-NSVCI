using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class StatusClassifierTests
    {
        [Theory]
        [InlineData("en")]
        [InlineData("de")]
        public void formatted_error_is_error(string culture)
        {
            using (new UiCultureScope(culture))
            {
                string text = UiCultureScope.Text(culture, "Main_Status_CompareError", "boom");
                Assert.Equal(StatusSeverity.Error, StatusClassifier.Classify(text));
            }
        }

        [Fact]
        public void error_with_leading_placeholder_is_error()
        {
            using (new UiCultureScope("en"))
            {
                string text = UiCultureScope.Text("en", "Main_Status_ConnectionLost", "Export");
                Assert.Equal(StatusSeverity.Error, StatusClassifier.Classify(text));
            }
        }

        [Theory]
        [InlineData("en")]
        [InlineData("de")]
        public void cancelled_is_warning(string culture)
        {
            using (new UiCultureScope(culture))
            {
                string text = UiCultureScope.Text(culture, "Main_Status_TakeoverCancelled");
                Assert.Equal(StatusSeverity.Warning, StatusClassifier.Classify(text));
            }
        }

        [Fact]
        public void ordinary_message_is_info()
        {
            using (new UiCultureScope("en"))
            {
                string text = UiCultureScope.Text("en", "Main_Status_ArchiveCreated", @"D:\a.zap");
                Assert.Equal(StatusSeverity.Info, StatusClassifier.Classify(text));
                Assert.Equal(StatusSeverity.Info, StatusClassifier.Classify(""));
            }
        }

        [Fact]
        public void short_literals_are_ignored()
        {
            Assert.Null(StatusClassifier.LongestLiteral("{0}: {1}"));
            Assert.Equal("Error during comparison:",
                StatusClassifier.LongestLiteral("Error during comparison: {0}"));
        }
    }
}
