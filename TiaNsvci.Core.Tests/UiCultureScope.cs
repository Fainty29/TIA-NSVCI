using System;
using System.Globalization;
using System.Threading;

namespace TiaNsvci
{
    // Pins CurrentUICulture for one test and restores it afterwards, so
    // assertions on localized text do not depend on the Windows language of
    // the machine that runs the tests.
    public sealed class UiCultureScope : IDisposable
    {
        private readonly CultureInfo _previous;

        public UiCultureScope(string cultureName)
        {
            _previous = Thread.CurrentThread.CurrentUICulture;
            Thread.CurrentThread.CurrentUICulture = new CultureInfo(cultureName);
        }

        public void Dispose()
        {
            Thread.CurrentThread.CurrentUICulture = _previous;
        }

        // The resource text for a key in an explicit culture, formatted.
        public static string Text(string cultureName, string key, params object[] args)
        {
            string format = Strings.ResourceManager.GetString(key, new CultureInfo(cultureName));
            return args.Length == 0 ? format : string.Format(format, args);
        }
    }
}
