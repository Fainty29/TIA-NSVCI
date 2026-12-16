using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TiaNsvci
{
    // Shows every change the NEXT commit will capture (commit runs git add -A,
    // so tracked, untracked and unstaged files all land in it). Pure view:
    // file list + diff, no actions.
    public partial class PendingChangesWindow : Window
    {
        private readonly string _repoRoot;

        public PendingChangesWindow(string repoRoot)
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) =>
                DarkTitleBar.Apply(this, ThemeManager.IsDark);

            _repoRoot = repoRoot;
            TxtHeader.Text = string.Format(Strings.Pending_Repo, _repoRoot);

            LoadFiles();
        }

        private void LoadFiles()
        {
            try
            {
                var git = new GitService(_repoRoot);
                var files = git.GetPendingFiles();
                LstFiles.ItemsSource = files;

                TxtInfo.Text = files.Count == 0
                    ? Strings.Pending_None
                    : string.Format(Strings.Pending_Count, files.Count);

                if (files.Count > 0)
                {
                    LstFiles.SelectedIndex = 0;
                }
                else
                {
                    ShowPlain(Strings.Pending_Clean);
                }
            }
            catch (Exception ex)
            {
                ShowPlain(string.Format(Strings.Pending_LoadFailed, ex.Message));
            }
        }

        private void LstFiles_SelectionChanged(object sender,
            SelectionChangedEventArgs e)
        {
            var file = LstFiles.SelectedItem as GitChangedFile;
            if (file == null) return;

            try
            {
                var git = new GitService(_repoRoot);
                string patch = git.GetPendingFileDiff(file.Path);
                RenderPatch(patch);
            }
            catch (Exception ex)
            {
                ShowPlain(string.Format(Strings.Diff_LoadFailed, ex.Message));
            }
        }

        // Colorize a unified-diff patch: +lines green, -lines red, @@ hunk
        // headers blue, everything else default. Copied from CommitWindow -
        // both should look identical.
        private void RenderPatch(string patch)
        {
            bool dark = ThemeManager.IsDark;

            Brush addColor = dark
                ? new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55))
                : new SolidColorBrush(Color.FromRgb(0x10, 0x60, 0x10));
            Brush remColor = dark
                ? new SolidColorBrush(Color.FromRgb(0xD1, 0x69, 0x69))
                : new SolidColorBrush(Color.FromRgb(0xA0, 0x10, 0x10));
            Brush hunkColor = new SolidColorBrush(Color.FromRgb(0x56, 0x9C, 0xD6));
            Brush defColor = dark
                ? new SolidColorBrush(Color.FromRgb(0xDC, 0xDC, 0xDC))
                : new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));

            var doc = new FlowDocument
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                PagePadding = new Thickness(4)
            };

            if (string.IsNullOrEmpty(patch))
            {
                doc.Blocks.Add(new Paragraph(new Run(
                    Strings.Pending_NoTextDiff))
                {
                    Foreground = defColor
                });
                RtbDiff.Document = doc;
                return;
            }

            foreach (string raw in patch.Split('\n'))
            {
                string line = raw.TrimEnd('\r');

                Brush color = defColor;
                if (line.StartsWith("+") && !line.StartsWith("+++"))
                    color = addColor;
                else if (line.StartsWith("-") && !line.StartsWith("---"))
                    color = remColor;
                else if (line.StartsWith("@@"))
                    color = hunkColor;

                var para = new Paragraph(new Run(line))
                {
                    Margin = new Thickness(0),
                    Foreground = color
                };
                doc.Blocks.Add(para);
            }

            RtbDiff.Document = doc;
        }

        private void ShowPlain(string text)
        {
            var doc = new FlowDocument();
            doc.Blocks.Add(new Paragraph(new Run(text)));
            RtbDiff.Document = doc;
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadFiles();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
