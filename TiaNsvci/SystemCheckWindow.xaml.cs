using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace TiaNsvci
{
    // First-start / on-demand system check: lists SystemCheck results with a
    // fix button per row. Gathering is slow (domain lookups, git calls) and
    // always runs off the UI thread.
    public partial class SystemCheckWindow : Window
    {
        private const string GitDownloadUrl = "https://git-scm.com/download/win";

        private readonly AppSettings _settings;
        private readonly bool _isFirstStart;
        private readonly Func<Window, bool> _chooseMasterFolder;
        private SystemFacts _facts;
        private bool _busy;

        // chooseMasterFolder: the main window's master chooser (+ git init
        // after asking); gets this window as owner for its message boxes and
        // returns true when a folder was chosen. initialFacts: already
        // gathered (auto-open decision), saves a second slow gather.
        public SystemCheckWindow(AppSettings settings, bool isFirstStart,
            Func<Window, bool> chooseMasterFolder = null, SystemFacts initialFacts = null)
        {
            InitializeComponent();
            SourceInitialized += (s, e) => DarkTitleBar.Apply(this, ThemeManager.IsDark);

            _settings = settings;
            _isFirstStart = isFirstStart;
            _chooseMasterFolder = chooseMasterFolder;
            TxtIntro.Text = isFirstStart ? Strings.SysCheck_IntroFirst : Strings.SysCheck_Intro;

            if (initialFacts != null)
                ShowFacts(initialFacts);
            else
                Loaded += (s, e) => Recheck();
        }

        // Fresh facts, off the UI thread. Reset first so a Git installed
        // while the tool runs is found.
        public static Task<SystemFacts> GatherAsync(AppSettings settings, bool isFirstStart)
        {
            return Task.Run(() =>
            {
                GitLocator.Reset();
                return WindowsSystemProbe.Gather(settings, isFirstStart);
            });
        }

        private async void Recheck()
        {
            if (_busy) return;
            SetBusy(true);
            try
            {
                SystemFacts facts = await GatherAsync(_settings, _isFirstStart);
                ShowFacts(facts);
            }
            catch (Exception ex)
            {
                // Gather never throws by contract; keep the window usable anyway.
                ActionLog.AddLine(ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BtnRecheck.IsEnabled = !busy;
            BtnSaveIdentity.IsEnabled = !busy;
            if (busy) RowsPanel.Children.Clear();
            TxtChecking.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowFacts(SystemFacts facts)
        {
            _facts = facts;
            IReadOnlyList<CheckResult> results = SystemCheck.Evaluate(facts);

            RowsPanel.Children.Clear();
            bool identityOpen = false;
            for (int i = 0; i < results.Count; i++)
            {
                RowsPanel.Children.Add(BuildRow(results[i], i == 0));
                if (results[i].Fix == FixKind.SetGitIdentity) identityOpen = true;
            }
            // Fixed (or Git gone): the form has nothing left to do.
            if (!identityOpen) IdentityCard.Visibility = Visibility.Collapsed;
        }

        private UIElement BuildRow(CheckResult result, bool first)
        {
            var grid = new Grid { Margin = new Thickness(0, 10, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new TextBlock
            {
                Text = Glyph(result.Status),
                FontSize = 16,
                Margin = new Thickness(0, 1, 12, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, BrushKey(result.Status));
            grid.Children.Add(glyph);

            var message = new TextBlock { Text = result.Message, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(message, 1);
            grid.Children.Add(message);

            string fixText = FixText(result.Fix);
            if (fixText != null)
            {
                var button = new Button
                {
                    Content = fixText,
                    Tag = result.Fix,
                    Margin = new Thickness(12, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                button.Click += FixButton_Click;
                Grid.SetColumn(button, 2);
                grid.Children.Add(button);
            }

            // Thin line between rows, theme brush.
            var border = new Border
            {
                BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0),
                Child = grid
            };
            border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            return border;
        }

        private static string Glyph(CheckStatus s)
        {
            switch (s)
            {
                case CheckStatus.Ok: return "";      // check mark
                case CheckStatus.Warning: return ""; // warning
                default: return "";                  // error badge
            }
        }

        private static string BrushKey(CheckStatus s)
        {
            switch (s)
            {
                case CheckStatus.Ok: return "SuccessBrush";
                case CheckStatus.Warning: return "WarningBrush";
                default: return "DangerBrush";
            }
        }

        private static string FixText(FixKind fix)
        {
            switch (fix)
            {
                case FixKind.AddToOpennessGroup: return Strings.SysCheck_Fix_AddToOpennessGroup;
                case FixKind.OpenGitDownload: return Strings.SysCheck_Fix_OpenGitDownload;
                case FixKind.SetGitIdentity: return Strings.SysCheck_Fix_SetGitIdentity;
                case FixKind.ChooseMasterFolder: return Strings.SysCheck_Fix_ChooseMasterFolder;
                case FixKind.ImportOldSettings: return Strings.SysCheck_Fix_ImportOldSettings;
                default: return null;
            }
        }

        private void FixButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            switch ((FixKind)((Button)sender).Tag)
            {
                case FixKind.AddToOpennessGroup: AddToOpennessGroup((Button)sender); break;
                case FixKind.OpenGitDownload: OpenGitDownload(); break;
                case FixKind.SetGitIdentity: ShowIdentityForm(); break;
                case FixKind.ChooseMasterFolder: ChooseMasterFolder(); break;
                case FixKind.ImportOldSettings: ImportOldSettings(); break;
            }
        }

        // UAC prompt; the process wait runs off the UI thread. Busy meanwhile
        // so no other fix or re-check starts during the prompt.
        private async void AddToOpennessGroup(Button button)
        {
            _busy = true;
            button.IsEnabled = false;
            BtnRecheck.IsEnabled = false;
            GroupAddResult result;
            try
            {
                result = await Task.Run(() => WindowsSystemProbe.AddCurrentUserToOpennessGroup());
            }
            finally
            {
                _busy = false;
                button.IsEnabled = true;
                BtnRecheck.IsEnabled = true;
            }

            if (result == GroupAddResult.Failed)
            {
                ThemedMessageBox.Show(this, Strings.SysCheck_GroupAddFailed, Strings.SysCheck_Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (result == GroupAddResult.Added)
            {
                // The row turns into "sign out and in again".
                Recheck();
            }
            // Cancelled: the user said no to UAC, nothing to say.
        }

        private static void OpenGitDownload()
        {
            try { Process.Start(GitDownloadUrl); }
            catch (Exception ex) { ActionLog.AddLine(ex.Message); }
        }

        private void ShowIdentityForm()
        {
            TxtGitName.Text = _facts == null ? "" : _facts.GitUserName ?? "";
            TxtGitEmail.Text = _facts == null ? "" : _facts.GitUserEmail ?? "";
            TxtIdentityError.Visibility = Visibility.Collapsed;
            IdentityCard.Visibility = Visibility.Visible;
            TxtGitName.Focus();
        }

        private async void BtnSaveIdentity_Click(object sender, RoutedEventArgs e)
        {
            string name = TxtGitName.Text.Trim();
            string email = TxtGitEmail.Text.Trim();
            if (name.Length == 0 || email.Length == 0)
            {
                ShowIdentityError(Strings.SysCheck_Identity_Missing);
                return;
            }
            if (!email.Contains("@"))
            {
                ShowIdentityError(Strings.SysCheck_Identity_BadEmail);
                return;
            }

            if (_busy) return;
            // Busy while git runs: no fix or re-check may start meanwhile.
            _busy = true;
            BtnSaveIdentity.IsEnabled = false;
            BtnRecheck.IsEnabled = false;
            GitResult result;
            try
            {
                result = await Task.Run(() => GitService.SetIdentity(name, email, null));
            }
            finally
            {
                _busy = false;
                BtnSaveIdentity.IsEnabled = true;
                BtnRecheck.IsEnabled = true;
            }

            if (!result.Success)
            {
                // ToDisplayText: StdErr is empty when git is missing or timed out.
                ShowIdentityError(string.Format(Strings.SysCheck_Identity_Failed,
                    result.ToDisplayText().Trim()));
                return;
            }
            IdentityCard.Visibility = Visibility.Collapsed;
            Recheck();
        }

        private void ShowIdentityError(string text)
        {
            TxtIdentityError.Text = text;
            TxtIdentityError.Visibility = Visibility.Visible;
        }

        private void ChooseMasterFolder()
        {
            if (_chooseMasterFolder != null && _chooseMasterFolder(this))
                Recheck();
        }

        // Import and restart are one step: the running instance keeps the
        // old settings and usage stats in memory and saves them on the next
        // setting change or click, which would undo the import. So confirm
        // first, copy only on Yes, then end this instance at once.
        private void ImportOldSettings()
        {
            string folder = PickFolder(Strings.SysCheck_Pick_OldSettings);
            if (folder == null) return;

            string dataDir;
            try
            {
                dataDir = AppPaths.DataDir;
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(this, string.Format(Strings.SysCheck_DataDirFailed, ex.Message),
                    Strings.SysCheck_Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int count = LegacyFileMigration.CountImportable(folder, dataDir);
            if (count == 0)
            {
                ThemedMessageBox.Show(this, Strings.SysCheck_Import_None, Strings.SysCheck_Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = ThemedMessageBox.Show(this,
                string.Format(Strings.SysCheck_Import_Confirm, folder, count),
                Strings.SysCheck_Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            LegacyFileMigration.ImportUserData(folder, dataDir);
            RestartTool();
        }

        // Always ends this instance, even when the new one cannot be started:
        // staying alive would save over the imported files.
        private void RestartTool()
        {
            try
            {
                Process.Start(Process.GetCurrentProcess().MainModule.FileName);
            }
            catch (Exception ex)
            {
                ActionLog.AddLine(ex.Message);
                ThemedMessageBox.Show(this, Strings.SysCheck_Import_RestartManually, Strings.SysCheck_Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Application.Current.Shutdown();
        }

        // Same folder-pick trick as the main window (save dialog, only the
        // folder counts).
        private string PickFolder(string title)
        {
            var dlg = new SaveFileDialog
            {
                Title = title + Strings.Main_Pick_TitleSuffix,
                FileName = Strings.Main_Pick_DefaultFileName,
                Filter = Strings.Main_Pick_Filter
            };
            return dlg.ShowDialog(this) == true ? Path.GetDirectoryName(dlg.FileName) : null;
        }

        private void BtnRecheck_Click(object sender, RoutedEventArgs e)
        {
            Recheck();
        }
    }
}
