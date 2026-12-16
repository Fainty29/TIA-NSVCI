using System.Collections.Generic;
using System.Windows;

namespace TiaNsvci
{
    // Confirmation before "Master → Project": names the files, says what
    // happens, and lets the user tick "archive first". The archive choice is
    // per import; the settings value only decides whether it starts ticked.
    public partial class ImportConfirmWindow : Window
    {
        private readonly string _archiveDir;

        // Read after ShowDialog() == true.
        public bool CreateArchive => ChkArchive.IsChecked == true;

        // File-wise "Master → Project": headline counts the files.
        public ImportConfirmWindow(IList<string> files, bool archiveByDefault,
            string archiveDir)
            : this(files.Count == 1
                    ? Strings.ImportConfirm_HeadlineOne
                    : string.Format(Strings.ImportConfirm_HeadlineMany, files.Count),
                Strings.ImportConfirm_Body, files, archiveByDefault, archiveDir)
        {
        }

        // archiveDir: where the archive would go without asking, or null when
        // the user will be asked for a folder.
        public ImportConfirmWindow(string headline, string body, IList<string> files,
            bool archiveByDefault, string archiveDir)
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) => DarkTitleBar.Apply(this, ThemeManager.IsDark);

            _archiveDir = archiveDir;
            TxtHeadline.Text = headline;
            TxtBody.Text = body;
            LstFiles.ItemsSource = files;
            ChkArchive.IsChecked = archiveByDefault;
            UpdateArchiveState();
        }

        private void ChkArchive_Changed(object sender, RoutedEventArgs e)
        {
            // Fires during InitializeComponent before the fields are set.
            if (BtnImport == null || TxtArchiveTarget == null) return;
            UpdateArchiveState();
        }

        private void UpdateArchiveState()
        {
            bool archive = ChkArchive.IsChecked == true;
            BtnImport.Content = archive
                ? Strings.ImportConfirm_ArchiveAndImport
                : Strings.ImportConfirm_Import;
            TxtArchiveTarget.Visibility = archive ? Visibility.Visible : Visibility.Collapsed;
            TxtArchiveTarget.Text = _archiveDir != null
                ? string.Format(Strings.ImportConfirm_ArchiveTarget, _archiveDir)
                : Strings.ImportConfirm_ArchiveAsk;
            TxtArchiveTarget.ToolTip = _archiveDir;
        }

        private void BtnImport_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }
    }
}
