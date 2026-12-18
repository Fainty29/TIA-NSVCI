using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TiaNsvci
{
    // Viewer for the persistent import audit log (.nsvci\import-log.jsonl in
    // the master repo). Newest first, one row per import; the "Transkript"
    // button opens the chat transcript an AI import linked back to.
    public partial class ImportLogWindow : Window
    {
        public ImportLogWindow(string masterRoot)
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) => DarkTitleBar.Apply(this, ThemeManager.IsDark);

            var rows = ImportAuditLog.Read(masterRoot).Select(Row.From).ToList();
            LstEntries.ItemsSource = rows;
            if (rows.Count == 0)
            {
                LstEntries.Visibility = Visibility.Collapsed;
                TxtEmpty.Visibility = Visibility.Visible;
            }
        }

        private void BtnOpenTranscript_Click(object sender, RoutedEventArgs e)
        {
            var row = (sender as FrameworkElement)?.DataContext as Row;
            if (row == null || string.IsNullOrEmpty(row.Transcript)) return;
            try
            {
                if (!File.Exists(row.Transcript))
                {
                    ThemedMessageBox.Show(this, Strings.ImportLog_TranscriptMissing + "\n" + row.Transcript,
                        Strings.Common_Error, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                Process.Start(new ProcessStartInfo { FileName = row.Transcript, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(this, ex.Message, Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private sealed class Row
        {
            public string Time { get; set; }
            public string Actor { get; set; }
            public string Origin { get; set; }
            public string Scope { get; set; }
            public string FilesText { get; set; }
            public string CompileText { get; set; }
            public string Transcript { get; set; }
            public bool HasTranscript { get { return !string.IsNullOrEmpty(Transcript); } }

            public static Row From(ImportAuditEntry e)
            {
                return new Row
                {
                    Time = e.Ts.ToString("yyyy-MM-dd HH:mm"),
                    Actor = (e.Actor == "ai" ? Strings.ImportLog_ActorAi : Strings.ImportLog_ActorUser)
                        + (string.IsNullOrEmpty(e.ActorName) ? "" : " (" + e.ActorName + ")"),
                    Origin = e.Origin,
                    Scope = string.Join(" / ", new[] { e.Project, e.Plc }
                        .Where(s => !string.IsNullOrEmpty(s))),
                    FilesText = e.Files != null ? string.Join(", ", e.Files) : "",
                    CompileText = e.Compile + (e.CompileOk.HasValue
                        ? (e.CompileOk.Value ? " ✓" : " ✗") : ""),
                    Transcript = e.Transcript
                };
            }
        }
    }
}
