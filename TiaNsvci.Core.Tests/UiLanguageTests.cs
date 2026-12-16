using System.Globalization;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class UiLanguageTests
    {
        private static readonly CultureInfo DeAt = new CultureInfo("de-AT");
        private static readonly CultureInfo DeDe = new CultureInfo("de-DE");
        private static readonly CultureInfo FrFr = new CultureInfo("fr-FR");

        [Fact]
        public void Resolve_auto_german_windows_gives_de()
        {
            Assert.Equal("de", UiLanguage.Resolve("auto", DeAt).Name);
        }

        [Fact]
        public void Resolve_auto_other_gives_en()
        {
            Assert.Equal("en", UiLanguage.Resolve("auto", FrFr).Name);
        }

        [Fact]
        public void Resolve_explicit_overrides_windows()
        {
            Assert.Equal("en", UiLanguage.Resolve("en", DeDe).Name);
            Assert.Equal("de", UiLanguage.Resolve("de", FrFr).Name);
        }

        [Fact]
        public void Resolve_unknown_value_falls_back_to_auto()
        {
            Assert.Equal("de", UiLanguage.Resolve("klingon", DeDe).Name);
            Assert.Equal("en", UiLanguage.Resolve(null, FrFr).Name);
        }
    }
}
