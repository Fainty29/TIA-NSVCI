using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TiaNsvci
{
    // Shows the files changed in one commit, their diff, and lets the user
    // restore a single file or the whole tree to that commit's state.
    public partial class CommitWindow : Window
    {
        private readonly string _repoRoot;
        private readonly GitCommit _commit;
        private readonly MainWindow _main;

        public CommitWindow(string repoRoot, GitCommit commit,
            MainWindow main = null)
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) =>
                DarkTitleBar.Apply(this, ThemeManager.IsDark);

            _repoRoot = repoRoot;
            _commit = commit;
            _main = main;

            TxtCommitHeader.Text = "Commit " + commit.Hash
                + "   |   " + commit.Date
                + "   |   " + commit.Author
                + "\n" + commit.Message;

            LoadFiles();
        }

        private void LoadFiles()
        {
            try
            {
                var git = new GitService(_repoRoot);
                var files = git.GetCommitFiles(_commit.Hash);
                LstFiles.ItemsSource = files;

                TxtRestoreInfo.Text = string.Format(Strings.Commit_FileCount,
                    files.Count);

                if (files.Count > 0)
                {
                    LstFiles.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                ShowPlain(string.Format(Strings.Commit_LoadFilesFailed, ex.Message));
            }
        }

        private void LstFiles_SelectionChanged(object sender,
            SelectionChangedEventArgs e)
        {
            var file = LstFiles.SelectedItem as GitChangedFile;
            if (file == null)
            {
                BtnRestoreFile.IsEnabled = false;
                return;
            }

            BtnRestoreFile.IsEnabled = true;
            ShowFileDiff(file);
        }

        private void ShowFileDiff(GitChangedFile file)
        {
            try
            {
                var git = new GitService(_repoRoot);
                string patch = git.GetFileDiffInCommit(_commit.Hash, file.Path);
                RenderPatch(patch);
            }
            catch (Exception ex)
            {
                ShowPlain(string.Format(Strings.Diff_LoadFailed, ex.Message));
            }
        }

        // Colorize a unified-diff patch: +lines green, -lines red, @@ hunk
        // headers blue, everything else default.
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
                    Strings.Commit_NoTextDiff))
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

        // Restore ONLY the selected file to this commit's state.
        private void BtnRestoreFile_Click(object sender, RoutedEventArgs e)
        {
            var file = LstFiles.SelectedItem as GitChangedFile;
            if (file == null) return;

            var answer = ThemedMessageBox.Show(
                string.Format(Strings.Commit_RestoreFileConfirm,
                    file.Path, _commit.Hash),
                Strings.Commit_RestoreFileTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            try
            {
                var git = new GitService(_repoRoot);
                string output = git.RestoreFileFromCommit(
                    _commit.Hash, file.Path);
                if (!git.LastSucceeded)
                {
                    ThemedMessageBox.Show(
                        string.Format(Strings.Commit_RestoreFileError, output),
                        Strings.Common_Error,
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ActionLog.AddSection(
                    string.Format(Strings.Commit_LogFileRestored, _commit.Hash),
                    new[] { file.Path, output });

                TxtRestoreInfo.Text = string.Format(Strings.Commit_InfoFileRestored,
                    file.Path);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Commit_RestoreFileError, ex.Message),
                    Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // Hard-reset the WHOLE master tree to this commit. Destructive.
        private void BtnRestoreAll_Click(object sender, RoutedEventArgs e)
        {
            var answer = ThemedMessageBox.Show(
                string.Format(Strings.Commit_RestoreAllConfirm, _commit.Hash),
                Strings.Commit_RestoreAllTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            // Second confirmation for a destructive, repo-wide action.
            var confirm = ThemedMessageBox.Show(
                string.Format(Strings.Commit_ResetFinalConfirm, _commit.Hash),
                Strings.Commit_ResetFinalTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                var git = new GitService(_repoRoot);
                string output = git.HardResetToCommit(_commit.Hash);
                if (!git.LastSucceeded)
                {
                    ThemedMessageBox.Show(
                        string.Format(Strings.Commit_ResetError, output),
                        Strings.Common_Error,
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ActionLog.AddSection(
                    string.Format(Strings.Commit_LogHardReset, _commit.Hash),
                    new[] { output });

                TxtRestoreInfo.Text = string.Format(Strings.Commit_InfoReset,
                    _commit.Hash);

                ThemedMessageBox.Show(
                    string.Format(Strings.Commit_ResetDone, _commit.Hash),
                    Strings.Commit_ResetDoneTitle,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Commit_ResetError, ex.Message),
                    Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}