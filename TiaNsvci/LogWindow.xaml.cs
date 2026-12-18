using System;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace TiaNsvci
{
    public partial class LogWindow : Window
    {
        public LogWindow()
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) => DarkTitleBar.Apply(this, ThemeManager.IsDark);
            TxtLog.Text = ActionLog.GetTextNewestFirst();
            // Newest entries are at the top now - make sure the view starts
            // there rather than keeping any previous scroll position.
            TxtLog.CaretIndex = 0;
            TxtLog.ScrollToHome();
        }

        // Write the log to a temp file and open it with the default editor
        // (Notepad++ if the user set it as default for .txt, otherwise
        // whatever is registered). Nothing is permanently saved by the tool.
        private void BtnOpenInEditor_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string tempFile = Path.Combine(
                    Path.GetTempPath(),
                    "TiaNsvci_Log_"
                    + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");

                File.WriteAllText(tempFile, ActionLog.GetText());

                // Open with the OS-default application for .txt files.
                Process.Start(new ProcessStartInfo
                {
                    FileName = tempFile,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Log_EditorError, ex.Message),
                    Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(ActionLog.GetText());
            }
            catch
            {
                // Clipboard can occasionally be locked - ignore.
            }
        }
    }
}