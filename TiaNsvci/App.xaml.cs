using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace TiaNsvci
{
    public partial class App : Application
    {
        // No user data yet (fresh install, not an in-place update). Measured
        // once, before anything loads settings or runs the data migration.
        public static bool IsFirstStart { get; private set; }

        public App()
        {
            // FIRST: Register() loads the settings, which creates the data
            // folder and migrates old files - after that every start looks
            // like a returning user.
            IsFirstStart = AppPaths.DetectFirstStart();

            // Register the resolver BEFORE any Siemens type is touched.
            // Shared with the nsvci CLI (TiaNsvci.Core).
            TiaApiResolver.Register();

            UiLanguage.Apply(AppSettings.Load().Language);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
        }

        // Safety net: a missing Siemens.Engineering assembly (no API folder, or
        // a broken install) becomes a message with the tried folders, not a
        // crash. Any other exception keeps the default behavior.
        private static void OnDispatcherUnhandledException(
            object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (!IsSiemensLoadFailure(e.Exception)) return;

            string text = string.Format(Strings.Tia_ApiLoadFailed, e.Exception.Message)
                + "\n\n" + TiaApiResolver.DescribeSelection();
            ThemedMessageBox.Show(text, Strings.Tia_NoApiTitle,
                MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }

        private static bool IsSiemensLoadFailure(Exception ex)
        {
            for (; ex != null; ex = ex.InnerException)
            {
                string name = null;
                if (ex is FileNotFoundException) name = ((FileNotFoundException)ex).FileName;
                else if (ex is FileLoadException) name = ((FileLoadException)ex).FileName;
                if (name != null && name.StartsWith("Siemens.Engineering", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
