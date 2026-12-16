using System.Globalization;
using System.Threading;

namespace TiaNsvci
{
    // Picks the UI language ("auto" | "de" | "en") and applies it. Only the UI
    // culture changes; CurrentCulture (number and date formats) stays as is.
    public static class UiLanguage
    {
        public static CultureInfo Resolve(string setting, CultureInfo windowsUiCulture)
        {
            if (setting == "de") return new CultureInfo("de");
            if (setting == "en") return new CultureInfo("en");

            bool german = windowsUiCulture != null
                && windowsUiCulture.TwoLetterISOLanguageName == "de";
            return new CultureInfo(german ? "de" : "en");
        }

        public static void Apply(string setting)
        {
            CultureInfo culture = Resolve(setting, CultureInfo.CurrentUICulture);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
        }
    }
}
