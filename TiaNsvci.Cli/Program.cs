using System;
using System.Globalization;
using System.Text;

namespace TiaNsvci.Cli
{
    // nsvci - headless TiaNsvci. JSON on stdout, exit codes:
    //   0 ok · 1 errors (compile/import) · 2 refused (guard, lock)
    //   3 no TIA connection / project · 4 usage error
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            // Must run before any Siemens type is touched. Main itself must
            // not reference Siemens types (JIT resolves them per method).
            TiaApiResolver.Register();

            // Help text follows the user's display language; remember it
            // before the pin below overwrites it.
            CliText.Init(CultureInfo.CurrentUICulture);

            // JSON output stays English regardless of the Windows language.
            UiLanguage.Apply("en");

            return Commands.Run(args);
        }
    }
}
