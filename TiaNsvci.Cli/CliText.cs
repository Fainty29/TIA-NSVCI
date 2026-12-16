using System.Globalization;

namespace TiaNsvci.Cli
{
    // Help and usage text follow the language from the settings (auto = Windows
    // display language). The JSON prose does not: Program pins the UI culture
    // to English so agents and scripts always get the same wording.
    internal static class CliText
    {
        private static CultureInfo _displayCulture = CultureInfo.CurrentUICulture;
        private static CultureInfo _resolved;

        // Program calls this with the user's display culture BEFORE it pins the
        // UI culture to English.
        public static void Init(CultureInfo displayUiCulture)
        {
            _displayCulture = displayUiCulture;
            _resolved = null;
        }

        public static string Get(string key)
        {
            if (_resolved == null)
            {
                _resolved = UiLanguage.Resolve(
                    AppSettings.Load().Language, _displayCulture);
            }
            return Strings.ResourceManager.GetString(key, _resolved);
        }
    }
}
