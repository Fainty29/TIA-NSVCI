using Microsoft.Win32;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TiaNsvci
{
    public partial class MainWindow : Window
    {
        // All TIA (Openness) work runs on one dedicated STA thread (audit
        // F-18 Teil 2; pilot from Schritt 6, the only mode since Schritt 11).
        private readonly TiaWorker _tiaWorker;

        // Portal, PLC, project file and PLC name of the TIA connection, in
        // one owner (audit F-08, Stufe 2). Portal/Plc only on the worker's
        // thread; elsewhere read _tia.Snapshot.
        private readonly TiaConnection _tia;

        // One TIA action at a time: busy state, progress and cancel in the
        // status banner (audit F-18 Teil 2, Schritt 5). See RunTiaAction.
        private readonly OperationRunner _ops;

        private readonly ObservableCollection<BlockInfo> _blocks
            = new ObservableCollection<BlockInfo>();

        // Visible (filtered) compare rows - bound to the ListView.
        private readonly ObservableCollection<CompareResult> _compareResults
            = new ObservableCollection<CompareResult>();

        // Full, unfiltered compare result set. Counts, deploy scope and the
        // display filter all work off this so a view filter never changes what
        // actually gets compared/deployed.
        private readonly List<CompareResult> _allCompareResults
            = new List<CompareResult>();

        // Symbol index + dependency graph of the master side. Built lazily the
        // first time the "explain change" view is opened after a compare, and
        // cached until the next compare invalidates them - so a compare the user
        // never drills into costs nothing.
        private SymbolIndex _masterSymbolIndex;
        private DependencyGraph _masterDepGraph;

        private bool _suppressHideIdenticalEvent;

        // Remember the last master folder the user exported to / picked,
        // so "Projekt vs Master" knows what to compare against.
        private string _lastMasterRoot;

        // The roots used in the last comparison - needed for take-over.
        // _compareLeftRoot is typically the master, _compareRightRoot the
        // freshly exported project (temp folder).
        private string _compareLeftRoot;
        private string _compareRightRoot;

        // True only when the current comparison's RIGHT side is the live TIA
        // project export (Project↔Master). False for two-folder compares.
        // Gates whether "→ Projekt" take-over is allowed.
        private bool _compareRightIsLiveProject;

        // Git repo root used as the baseline for classifying WHERE a "Modified"
        // change came from (Master vs Project). Set to the master root for a
        // Project↔Master compare, null for a two-folder compare (no baseline).
        private string _compareGitBaselineRoot;

        // Watches the open TIA project folder on disk; fires a debounced
        // auto-refresh after the project is saved (when enabled in settings).
        private FileSystemWatcher _projectWatcher;
        private DispatcherTimer _saveDebounce;

        // Guards against the auto-refresh feedback loop. While the tool runs
        // its own export/compare, TIA writes many files into the project
        // folder; those writes must NOT be mistaken for a user save. We mute
        // the watcher during our own work and enforce a minimum gap between
        // two automatic refreshes.
        private bool _suppressWatcher;
        private DateTime _lastAutoRefresh = DateTime.MinValue;
        private static readonly TimeSpan MinAutoRefreshGap =
            TimeSpan.FromSeconds(20);

        // Temp folder of the last project export - kept alive until the next
        // comparison so take-over can still read the project files.
        private string _lastTempExport;

        // Incremental-export cache for the Project↔Master compare: block key
        // (relative folder + name) -> TIA ModifiedDate ticks from the last
        // export. Lets the next compare copy unchanged blocks instead of
        // re-exporting them through the slow Openness API. _exportCacheContext
        // identifies the project it belongs to (invalidated on reconnect), and
        // _forceFullCompare makes the next compare ignore the cache once.
        private Dictionary<string, long> _exportModifiedCache;
        private string _exportCacheContext;
        private bool _forceFullCompare;

        public MainWindow()
        {
            _tiaWorker = new TiaWorker();
            _tia = new TiaConnection(_tiaWorker);
            // Release the portal and end the TIA thread (Schritt 10).
            this.Closed += (s, e) => ReleaseTia();

            InitializeComponent();
            Title = TxtWindowTitle.Text = WithVersion(Strings.App_Name);
            TxtAppVersion.Text = string.Format(Strings.Main_Settings_Version, AppVersion.Current);
            LstCompare.ItemsSource = _compareResults;
            UpdateCompareEmptyState();
            UpdateHistoryEmptyState();

            _ops = new OperationRunner(new DispatcherSynchronizationContext(Dispatcher));
            _ops.StateChanged += (s, e) =>
            {
                _opLastSignUtc = DateTime.UtcNow;
                UpdateOpPanel();
            };
            _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _watchdog.Tick += (s, e) => { if (_ops.IsBusy) UpdateOpPanel(); };
            _watchdog.Start();
            this.Closed += (s, e) => _watchdog.Stop();

            // Settings that could not be read or saved are reported, not
            // swallowed (audit F-06). Subscribed before the first Save below.
            AppSettings.SaveFailed += OnSettingsSaveFailed;
            this.Closed += (s, e) => AppSettings.SaveFailed -= OnSettingsSaveFailed;
            this.Loaded += (s, e) => ReportSettingsProblemsAtStartup();

            // Load the machine registry (migrates once from the legacy
            // filename-keyed settings maps if no registry file exists yet).
            _machines = MachineRegistry.LoadOrMigrate(_settings);

            // Local-only usage statistics: one-time registration counts every
            // button click, tab switch and window open, app-wide.
            UsageTracker.RegisterGlobalHooks();

            // Click-to-sort for ALL list views - now and any added later.
            // Runs once the visual tree is built, and again whenever a tab
            // becomes visible (so lists in not-yet-shown tabs are covered too).
            this.Loaded += (s, e) => ListViewSorter.AttachToAll(this);

            // Clean up leftover temp from earlier sessions (e.g. after a crash).
            string cleanupInfo = TempCleaner.CleanupOldTemp();
            ActionLog.AddLine(cleanupInfo);

            // Clean up the kept temp export when the window closes.
            this.Closed += (s, e) => CleanupTempExport();

            // Once the handle exists: tint the (now hidden) native title bar and
            // constrain maximize to the monitor work area (custom WindowChrome).
            this.SourceInitialized += (s, e) =>
            {
                DarkTitleBar.Apply(this);
                WindowChromeHelper.HookMaximizeToWorkArea(this);
            };

            // Keep the maximize/restore caption glyph in sync with the state.
            this.StateChanged += (s, e) => UpdateMaxRestoreGlyph();

            // Apply the saved theme and reflect it in the settings UI.
            ApplySavedTheme();

            // Optionally attach to a running TIA Portal right away. Deferred to
            // Loaded so the window is up first and the status line is visible;
            // silent (no dialog) if no TIA is running.
            this.Loaded += (s, e) =>
            {
                if (_settings.AutoConnectOnStartup)
                {
                    RunTiaActionAsync(Strings.Op_Connect, op => ConnectToTia(op, interactive: false));
                }
            };

            // First start or a blocking problem: open the system check once
            // the window is visible.
            this.ContentRendered += AutoOpenSystemCheck;
        }

        // ===================================================================
        // System check (first start / Settings button)
        // ===================================================================
        private bool _systemCheckOpen;

        private static string WithVersion(string title)
        {
            return title + " " + AppVersion.Current;
        }

        // Once per start. Gathering is slow, so it runs off the UI thread;
        // the gathered facts go into the window (no second gather).
        private async void AutoOpenSystemCheck(object sender, EventArgs e)
        {
            this.ContentRendered -= AutoOpenSystemCheck;
            try
            {
                SystemFacts facts = await SystemCheckWindow.GatherAsync(_settings, App.IsFirstStart);
                if (!IsVisible) return;
                if (!SystemCheck.ShouldAutoOpen(SystemCheck.Evaluate(facts), App.IsFirstStart)) return;
                ShowSystemCheck(facts);
            }
            catch (Exception ex)
            {
                // Never let the check break the start.
                ActionLog.AddLine(ex.Message);
            }
        }

        private void BtnSystemCheck_Click(object sender, RoutedEventArgs e)
        {
            ShowSystemCheck(null);
        }

        private void ShowSystemCheck(SystemFacts facts)
        {
            if (_systemCheckOpen) return;
            _systemCheckOpen = true;
            try
            {
                new SystemCheckWindow(_settings, App.IsFirstStart,
                    ChooseMasterFolderFromCheck, facts) { Owner = this }.ShowDialog();
            }
            finally
            {
                _systemCheckOpen = false;
            }
        }

        // Fix "choose master folder": the Settings browse button (pick +
        // save), then point the Git tab there. A folder without a repository
        // gets the Git tab's init only after the user agreed; messages go to
        // the check dialog (owner), TxtGitOutput is hidden behind it.
        // True when a folder was chosen.
        private bool ChooseMasterFolderFromCheck(Window owner)
        {
            if (!BrowseMasterPath()) return false;
            string master = _settings.MasterRootPath;
            if (string.IsNullOrEmpty(master) || !Directory.Exists(master)) return true;

            FollowGitRepoToMaster(master);
            if (_gitIsRepo) return true;

            var answer = ThemedMessageBox.Show(owner,
                string.Format(Strings.SysCheck_Master_CreateRepo, master),
                Strings.SysCheck_Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return true;

            BtnGitInit_Click(this, null);
            if (!_gitIsRepo)
            {
                ThemedMessageBox.Show(owner,
                    string.Format(Strings.SysCheck_Master_InitFailed, TxtGitOutput.Text),
                    Strings.SysCheck_Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return true;
        }

        // ===================================================================
        // One TIA action at a time (audit F-18 Teil 2, Schritte 5-9)
        // ===================================================================
        // Every entry point of a TIA action (button, timer, diff window) runs
        // through here; while one runs, another is refused with a note in the
        // status line. Code inside an action calls the ...Core methods
        // directly. TIA work runs on _tiaWorker. Entry point of an
        // event, hence async void: an exception that the action did not
        // handle itself is reported, never lost.
        // cancellable: offers "Cancel"; the body checks op.Token at safe
        // points (between two exported objects).
        private async void RunTiaActionAsync(string name, Func<OperationContext, Task> body,
            bool cancellable = false)
        {
            bool accepted;
            try
            {
                accepted = await _ops.TryRunAsync(name, cancellable, body);
            }
            catch (Exception ex)
            {
                if (TiaConnection.IsConnectionLoss(ex) || _tia.ConnectionLost)
                {
                    ReportConnectionLost(name, ex);
                    return;
                }
                string text = string.Format(Strings.Op_Failed, name, ex.Message);
                TxtStatus.Text = text;
                ActionLog.AddSection(text, new[] { ex.ToString() });
                return;
            }
            if (!accepted)
            {
                TxtStatus.Text = string.Format(Strings.Op_Busy, _ops.CurrentName);
                return;
            }
            // Many flows report their own errors; a lost connection still
            // gets one clear message (TIA closed or crashed meanwhile).
            if (_tia.ConnectionLost)
            {
                ReportConnectionLost(name, null);
            }
        }

        // Connection lost during an action (audit F-18 Teil 2, Schritt 10):
        // the action ended; what it finished before is in the log. No
        // automatic restart - the next action re-attaches to the same
        // project (EnsureConnectionAsync).
        private void ReportConnectionLost(string name, Exception ex)
        {
            // Once per connection: until the next attach every action would
            // see the flag again and hide its own message ("no TIA" etc.).
            int generation = _tia.Snapshot.Generation;
            if (ex == null && generation == _lostReportedGeneration) return;
            _lostReportedGeneration = generation;

            string text = string.Format(Strings.Main_Status_ConnectionLost, name);
            TxtStatus.Text = text;
            ActionLog.AddSection(text, ex != null ? new[] { ex.ToString() } : new string[0]);
            SetConnected(false);
        }

        private int _lostReportedGeneration = -1;

        // Watchdog: last sign of life of the running action (start, progress)
        private DateTime _opLastSignUtc;
        private DispatcherTimer _watchdog;

        // Seconds without an answer from TIA, 0 when TIA is not being waited
        // for (no work on the TIA thread, e.g. a question is open) or the
        // watchdog is off.
        private int TiaSilentSeconds()
        {
            int limit = _settings.TiaWatchdogSeconds;
            DateTime? running = _tiaWorker.RunningSinceUtc;
            if (limit <= 0 || running == null) return 0;
            DateTime since = running.Value > _opLastSignUtc ? running.Value : _opLastSignUtc;
            int silent = (int)(DateTime.UtcNow - since).TotalSeconds;
            return silent >= limit ? silent : 0;
        }

        // App closes: detach from TIA (never closes TIA or the project), then
        // stop the TIA thread. Waits at most a few seconds for a TIA call that
        // is still running; the background thread then ends with the process.
        private void ReleaseTia()
        {
            try
            {
                if (_tia.Snapshot.IsConnected)
                {
                    _tiaWorker.Run(t => _tia.Disconnect()).Wait(TimeSpan.FromSeconds(5));
                }
            }
            catch (Exception ex)
            {
                // The window is gone, the in-memory log with it: the debug
                // output is the only place left to say it.
                System.Diagnostics.Debug.WriteLine("TIA NSVCI: release on close failed: " + ex);
            }
            finally
            {
                _tiaWorker.Dispose();
            }
        }

        // Status banner: name, progress ("n of m" when the total is known)
        // and Cancel (only for actions that can stop at a safe point).
        private void UpdateOpPanel()
        {
            if (!_ops.IsBusy)
            {
                OpPanel.Visibility = Visibility.Collapsed;
                return;
            }

            OperationProgress p = _ops.LastProgress;
            bool known = p != null && p.Total > 0;
            OpProgress.IsIndeterminate = !known;
            if (known)
            {
                OpProgress.Maximum = p.Total;
                OpProgress.Value = p.Done;
            }

            string name = _ops.CurrentName;
            if (_ops.IsCancelling)
                OpText.Text = string.Format(Strings.Op_Cancelling, name);
            else if (p == null)
                OpText.Text = string.Format(Strings.Op_Running, name);
            else if (known)
                OpText.Text = string.Format(Strings.Op_RunningProgressOf, name, p.Phase, p.Done, p.Total);
            else
                OpText.Text = string.Format(Strings.Op_RunningProgress, name, p.Phase, p.Done);

            int silent = TiaSilentSeconds();
            if (silent > 0)
            {
                OpText.Text += string.Format(Strings.Op_NoResponse, silent);
            }

            BtnOpCancel.Visibility = _ops.CanCancel ? Visibility.Visible : Visibility.Collapsed;
            OpPanel.Visibility = Visibility.Visible;
        }

        private void BtnOpCancel_Click(object sender, RoutedEventArgs e)
        {
            _ops.Cancel();
        }

        // ===================================================================
        // Settings load/save problems (audit F-06)
        // ===================================================================
        private bool _settingsSaveErrorShown;

        // Load ran in the field initializer, before the window existed: show
        // its warning (defaults active, file kept) once the window is up.
        // A Save that failed even earlier (first-run migration) is shown too.
        private void ReportSettingsProblemsAtStartup()
        {
            if (_settings.LoadWarning != null)
            {
                ActionLog.AddLine(_settings.LoadWarning);
                TxtStatus.Text = _settings.LoadWarning;
                ThemedMessageBox.Show(this, _settings.LoadWarning, Strings.Settings_Title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if (_settings.LastSaveError != null)
            {
                ShowSettingsSaveError(_settings.LastSaveError);
            }
        }

        // AppSettings already wrote the ActionLog line. Status line every
        // time, dialog at most once per session - the settings are saved on
        // many clicks and a broken target folder would otherwise spam dialogs.
        private void OnSettingsSaveFailed(string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsLoaded) ShowSettingsSaveError(message);
            }));
        }

        private void ShowSettingsSaveError(string message)
        {
            TxtStatus.Text = message;
            if (_settingsSaveErrorShown) return;
            _settingsSaveErrorShown = true;
            ThemedMessageBox.Show(this, message, Strings.Settings_Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // ===================================================================
        // Connection
        // ===================================================================
        private void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Connect, op => ConnectToTia(op, interactive: true));
        }

        // Attach to a running TIA Portal. Shared by the manual button and the
        // optional auto-connect at startup.
        //
        // interactive=true  -> button: pop diagnostic/error dialogs on failure.
        // interactive=false -> startup: stay silent (only a status line), so a
        //                      launch without TIA open does not throw a dialog
        //                      in the user's face on every start.
        // Returns true if a connection was established.
        //
        // Must NOT reference Siemens types: the JIT loads types per method, so
        // this check has to run before ConnectToTiaCore is compiled.
        // op: the running connect action - its progress also covers the
        // automatic compare after loading (otherwise the banner showed no
        // progress for minutes and the watchdog reported "no answer").
        private Task<bool> ConnectToTia(OperationContext op, bool interactive)
        {
            if (!ApiAvailable(interactive)) return Task.FromResult(false);
            return ConnectToTiaCore(op, interactive);
        }

        // False (with a clear message) if no Openness API folder was found.
        // No Siemens types in here, see ConnectToTia.
        private bool ApiAvailable(bool interactive)
        {
            if (TiaApiResolver.ApiFolder != null) return true;

            string diag = TiaApiResolver.DescribeSelection();
            TxtStatus.Text = Strings.Tia_NoApiStatus;
            ActionLog.AddSection(Strings.Main_Log_ConnectFailedDiag, diag.Split('\n'));
            if (interactive)
            {
                ThemedMessageBox.Show(diag, Strings.Tia_NoApiTitle,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return false;
        }

        // Openness calls run on _tiaWorker (TIA thread or inline); dialogs and
        // status in between on the UI thread. TiaPortalProcess objects never
        // leave the TIA thread - the choice goes back as PID.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private async Task<bool> ConnectToTiaCore(OperationContext op, bool interactive)
        {
            try
            {
                List<TiaProcessInfo> processes =
                    await _tiaWorker.Run(t => TiaSession.ListProcesses());
                if (processes.Count == 0)
                {
                    if (interactive)
                    {
                        // "0 processes" after a TIA update is almost always a
                        // version mismatch between the loaded
                        // Siemens.Engineering assembly and the running TIA
                        // process. Surface the loaded DLL version so the cause
                        // is visible instead of guessed.
                        string diag = TiaSession.BuildConnectionDiagnostics();
                        TxtStatus.Text = Strings.Tia_NoRunningTia;
                        ActionLog.AddSection(
                            Strings.Main_Log_ConnectFailedDiag,
                            diag.Split('\n'));
                        ThemedMessageBox.Show(diag,
                            Strings.Main_Msg_NoTiaTitle,
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    else
                    {
                        TxtStatus.Text = Strings.Main_Status_NoTiaPressConnect;
                    }
                    return false;
                }

                // Pick the instance: on a single one, attach directly. On
                // several, ask (when enabled) instead of silently guessing -
                // this applies to auto-connect too, since choosing among
                // instances genuinely needs a decision.
                TiaProcessInfo chosen;
                if (processes.Count == 1 || !_settings.ShowTiaSelectionDialog)
                {
                    chosen = processes[0];
                }
                else
                {
                    chosen = PickTiaProcess(processes);
                    if (chosen == null)
                    {
                        TxtStatus.Text = Strings.Main_Status_ConnectCancelled;
                        return false;
                    }
                }

                // Attach blocks while TIA shows its "Openness access" prompt;
                // on the TIA thread the window stays usable meanwhile.
                bool attached = await _tiaWorker.Run(t => _tia.AttachById(chosen.Id));
                if (!attached)
                {
                    TxtStatus.Text = string.Format(Strings.Main_Status_TiaProcessGone, chosen.Id);
                    return false;
                }
                TxtStatus.Text = string.Format(Strings.Main_Status_Connected,
                    chosen.Id);

                // Load the blocks right away - there is no separate button.
                await LoadBlocks(op);
                return true;
            }
            catch (Exception ex)
            {
                // Show the FULL exception chain - the inner exception usually
                // names the real problem (missing dependent assembly, version
                // load failure, Openness group, etc.).
                string detail = ex.Message;
                Exception inner = ex.InnerException;
                while (inner != null)
                {
                    detail += "\n  -> " + inner.Message;
                    inner = inner.InnerException;
                }

                TxtStatus.Text = string.Format(Strings.Main_Status_ConnectError,
                    ex.Message);
                ActionLog.AddSection(Strings.Main_Log_ConnectErrorDetails,
                    new[] { detail, "", TiaSession.BuildConnectionDiagnostics() });
                if (interactive)
                {
                    ThemedMessageBox.Show(detail + "\n\n" + TiaSession.BuildConnectionDiagnostics(),
                        Strings.Main_Msg_ConnectErrorTitle,
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return false;
            }
        }

        // Modal picker for which running TIA instance to attach to. Returns the
        // chosen process, or null if the user cancels. Shows PID plus the open
        // project name where available (ProjectPath is readable before attach;
        // guarded because it can be null or absent on some versions).
        private TiaProcessInfo PickTiaProcess(List<TiaProcessInfo> processes)
        {
            var dlg = new Window
            {
                Title = Strings.Main_Dlg_PickTiaTitle,
                Width = 540,
                Height = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };
            dlg.SetResourceReference(BackgroundProperty, "BgBrush");
            dlg.SourceInitialized += (s, e) =>
                DarkTitleBar.Apply(dlg, ThemeManager.IsDark);

            var grid = new Grid { Margin = new Thickness(12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var label = new TextBlock
            {
                Text = Strings.Main_Dlg_PickTiaLabel,
                Margin = new Thickness(0, 0, 0, 8)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Grid.SetRow(label, 0);

            var list = new ListBox();
            list.SetResourceReference(BackgroundProperty, "BgPanelBrush");
            Grid.SetRow(list, 1);
            foreach (TiaProcessInfo p in processes)
            {
                // ProjectPath was read (guarded) on the TIA thread.
                string proj = p.ProjectPath != null
                    ? Path.GetFileName(p.ProjectPath) : Strings.Main_Dlg_NoProjectOpen;
                list.Items.Add("PID " + p.Id + "   -   " + proj);
            }
            list.SelectedIndex = 0;

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(panel, 2);

            var ok = new Button
            {
                Name = "BtnPickTiaConnect",
                Content = Strings.Main_Connect,
                Width = 110,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            ok.Click += (s, e) => { dlg.DialogResult = true; };

            var cancel = new Button
            {
                Name = "BtnPickTiaCancel",
                Content = Strings.Main_Cancel,
                Width = 100,
                Height = 28,
                IsCancel = true
            };

            // Double-click a row = pick it immediately.
            list.MouseDoubleClick += (s, e) =>
            {
                if (list.SelectedIndex >= 0) dlg.DialogResult = true;
            };

            panel.Children.Add(ok);
            panel.Children.Add(cancel);
            grid.Children.Add(label);
            grid.Children.Add(list);
            grid.Children.Add(panel);
            dlg.Content = grid;

            bool? result = dlg.ShowDialog();
            if (result == true && list.SelectedIndex >= 0)
            {
                return processes[list.SelectedIndex];
            }
            return null;
        }

        // ===================================================================
        // Load blocks
        // ===================================================================
        // Load the PLC and its blocks. Runs automatically right after a
        // successful connect (the separate "Bausteine laden" button is gone).
        //
        // TIA work in two parts on _tiaWorker; the PLC choice (registry,
        // prompt) on the UI thread in between. Only names and BlockInfo
        // leave the TIA thread; 'plcs' is touched inside worker calls only.
        private async Task LoadBlocks(OperationContext op)
        {
            if (!_tia.Snapshot.IsConnected) return;

            // A (re)connect may point at a different project: drop the
            // incremental-export cache so the next compare starts fresh.
            _exportModifiedCache = null;
            _exportCacheContext = null;

            _blocks.Clear();
            try
            {
                List<PlcSoftware> plcs = null;
                string projectFile = null;
                List<string> plcNames = await _tiaWorker.Run(t =>
                {
                    _tia.ClearProjectFile();
                    Project project = _tia.CurrentProject();
                    if (project == null) return null;
                    projectFile = _tia.UseProject(project);
                    plcs = TiaSession.FindAllPlcSoftware(project);
                    return plcs.Select(x => x.Name).ToList();
                });
                if (plcNames == null)
                {
                    TxtStatus.Text = Strings.Main_Status_NoProjectOpen;
                    return;
                }

                int index = ChoosePlc(plcNames, projectFile);
                List<BlockInfo> blocks = await _tiaWorker.Run(t =>
                {
                    if (index < 0)
                    {
                        _tia.UsePlc(null);
                        return null;
                    }
                    _tia.UsePlc(plcs[index]);
                    List<BlockInfo> read = ReadBlocks(_tia.Plc.BlockGroup);
                    _tia.ConfirmLoaded(projectFile);
                    return read;
                });
                if (blocks == null)
                {
                    return;  // ChoosePlc has set the status text
                }

                foreach (BlockInfo b in blocks) _blocks.Add(b);
                ConnectionSnapshot loaded = _tia.Snapshot;
                TxtStatus.Text = string.Format(Strings.Main_Status_ProjectLine,
                    loaded.ProjectName, loaded.PlcName, _blocks.Count);

                BtnExport.IsEnabled = true;
                BtnArchive.IsEnabled = true;
                BtnWriteVersionDb.IsEnabled = true;
                BtnCompareProjectVsMaster.IsEnabled = true;
                SetConnected(true);

                // If auto-refresh-on-save is enabled, start watching now that
                // a project is connected.
                StartProjectWatcher();

                // Optionally run a Project↔Master comparison right away. The
                // master is resolved exactly like for the manual compare:
                // per-project master, then the fixed path, and if neither is
                // known the user is asked once (and may remember the choice).
                // Cancelling the dialog skips the auto-compare.
                if (_settings.AutoCompareOnLoad)
                {
                    string masterRoot = ResolveMasterRoot(
                        Strings.Main_Pick_MasterFolderCompare);
                    if (masterRoot != null)
                    {
                        // Part of the connect action: uses its progress (not cancellable).
                        await DoProjectVsMasterCompare(masterRoot,
                            Strings.Main_Reason_AfterLoad, op);
                    }
                    else
                    {
                        TxtStatus.Text += Strings.Main_Status_AutoCompareSkipped;
                    }
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_LoadError,
                    ex.Message);
            }
        }

        // ===================================================================
        // Connection safety net
        // ===================================================================
        // Checks whether the cached TIA references are still alive, and if
        // not, tries to reconnect and reload automatically. True if _tia.Plc
        // is usable afterwards. Call at the start of every action that
        // touches the project.
        //
        // Liveness check, re-attach and block list on the TIA thread (audit
        // F-18 Teil 2, Schritt 7); the result is shown here. No Siemens types
        // in this method (see ConnectToTia).
        private Task<bool> EnsureConnectionAsync()
        {
            if (!ApiAvailable(interactive: false)) return Task.FromResult(false);
            return EnsureConnectionCoreAsync();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private async Task<bool> EnsureConnectionCoreAsync()
        {
            try
            {
                List<BlockInfo> blocks = null;
                ReattachResult r = await _tiaWorker.Run(t =>
                {
                    if (_tia.IsAlive()) return null;
                    ReattachResult res = _tia.Reattach();
                    if (res.Status == ReattachStatus.Reattached)
                    {
                        blocks = ReadBlocks(_tia.Plc.BlockGroup);
                    }
                    return res;
                });
                return r == null || ApplyReattach(r, blocks);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_ReconnectFailed,
                    ex.Message);
                return false;
            }
        }

        // UI side of a re-attach: status/dialog, new block list, log.
        private bool ApplyReattach(ReattachResult r, List<BlockInfo> blocks)
        {
            switch (r.Status)
            {
                case ReattachStatus.NoProcesses:
                    TxtStatus.Text = Strings.Main_Status_NoTiaConnection;
                    return false;
                case ReattachStatus.NoProject:
                    TxtStatus.Text = Strings.Main_Status_NoProjectInTia;
                    return false;
                case ReattachStatus.Refused:
                    ReportReconnectRefused(r.Message);
                    return false;
            }

            // Refresh the block list too, since we reconnected.
            _blocks.Clear();
            foreach (BlockInfo b in blocks) _blocks.Add(b);

            ActionLog.AddLine(string.Format(Strings.Main_Log_ReconnectedStale,
                r.ProjectName));
            SetConnected(true);

            return true;
        }

        // Stale connection could not be re-attached to the same project: the
        // calling action is aborted. Shown as a dialog because the user just
        // clicked an action that now silently does nothing otherwise.
        private void ReportReconnectRefused(string detail)
        {
            string text = string.Format(Strings.Main_Msg_ReconnectRefused, detail);
            TxtStatus.Text = text;
            ActionLog.AddLine(text);
            ThemedMessageBox.Show(text, Strings.Main_Msg_ConnectErrorTitle,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Create a full .zap archive of the live project on demand. Uses a
        // fixed archive folder from settings if set, otherwise asks. This is
        // the same archiver used as a safety backup before imports, just
        // triggered manually whenever the user wants a snapshot.
        private void BtnArchive_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Archive, op => BtnArchiveCore());
        }

        // Archive target without asking, in order of specificity:
        // per-branch path > global fixed path. Null = the user must pick one.
        private string ConfiguredArchiveDir()
        {
            string branch = TryGetCurrentBranch();
            string branchPath;
            if (branch != null
                && _settings.BranchArchivePathMap.TryGetValue(branch, out branchPath)
                && !string.IsNullOrWhiteSpace(branchPath)
                && Directory.Exists(branchPath))
            {
                return branchPath;
            }

            string root = _settings.ArchiveRootPath;
            return !string.IsNullOrWhiteSpace(root) && Directory.Exists(root)
                ? root
                : null;
        }

        private async Task BtnArchiveCore()
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }
            if (_tia.Snapshot.PlcName == null)
            {
                TxtStatus.Text = Strings.Main_Status_LoadFirstConnect;
                return;
            }

            string targetDir = ConfiguredArchiveDir()
                ?? PickFolder(Strings.Main_Pick_ArchiveFolder);
            if (targetDir == null) return;

            try
            {
                TxtStatus.Text = Strings.Main_Status_Archiving;
                // Let the status text render before the archive call (it
                // blocks the window when TIA work runs inline).
                Dispatcher.Invoke(() => { },
                    System.Windows.Threading.DispatcherPriority.Render);

                // TIA thread; null = no project open.
                string archiveDir = targetDir;
                string archivePath = await _tiaWorker.Run(t =>
                {
                    Project project = _tia.CurrentProject();
                    return project != null ? ProjectArchiver.Archive(project, archiveDir) : null;
                });
                if (archivePath == null)
                {
                    TxtStatus.Text = Strings.Main_Status_NoProjectInTia;
                    return;
                }

                ActionLog.AddSection(Strings.Main_Log_ArchivedManual,
                    new[] { string.Format(Strings.Main_Log_ArchivePath, archivePath) });

                TxtStatus.Text = string.Format(Strings.Main_Status_ArchiveCreated,
                    archivePath);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_ArchiveError,
                    ex.Message);
                ActionLog.AddSection(Strings.Main_Log_ArchiveFailed,
                    new[] { ex.Message });
            }
        }

        // ===================================================================
        // Export to master
        // ===================================================================
        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Export, BtnExportCore, cancellable: true);
        }

        // Phases (audit F-18 Teil 2, Schritt 8): check on the TIA thread
        // (temp export + origin) -> question on the UI thread -> export on the
        // TIA thread. Cancel during the check: master unchanged; during the
        // export: between two files, master partly updated.
        private async Task BtnExportCore(OperationContext op)
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }
            if (_tia.Snapshot.PlcName == null)
            {
                TxtStatus.Text = Strings.Main_Status_LoadFirst;
                return;
            }

            string masterRoot = ResolveMasterRoot(Strings.Main_Pick_MasterFolder);
            if (masterRoot == null) return;

            _suppressWatcher = true;
            try
            {
                // Reset any leftover skip-warning styling from a previous run.
                TxtStatus.ClearValue(TextBox.ForegroundProperty);
                TxtStatus.ToolTip = null;
                TxtStatus.Text = Strings.Main_Status_Exporting;
                _lastMasterRoot = masterRoot;

                // Round-trip guard: the export must not overwrite master edits
                // that TIA does not have (never imported). Temp export first,
                // the real export below reuses it for unchanged blocks.
                CompareScope scope = CurrentScope();
                AppSettings settings = _settings;
                string projectFile = _tia.Snapshot.ProjectFile;
                var last = new LastProgress(op.Progress);
                TxtStatus.Text = Strings.Main_Status_CheckingMaster;
                ExportGuardResult guard;
                try
                {
                    guard = await _tiaWorker.Run(t => ExportGuard.Check(_tia.Plc,
                        _tia.CurrentProject(), masterRoot, settings, scope, t, last), op.Token);
                }
                catch (OperationCanceledException)
                {
                    TxtStatus.Text = Strings.Main_Status_ExportCancelledUnchanged;
                    ActionLog.AddLine(Strings.Main_Status_ExportCancelledUnchanged);
                    return;
                }
                if (guard.AtRisk.Count > 0 && !ConfirmExportOverAtRisk(guard.AtRisk))
                {
                    guard.Discard();
                    TxtStatus.Text = string.Format(Strings.Main_Status_ExportCancelled,
                        guard.AtRisk.Count);
                    ActionLog.AddSection(Strings.Main_Log_ExportCancelled,
                        guard.AtRisk.Select(r => r.RelativePath + "  [" + r.Origin + "]"));
                    return;
                }

                // Each kind only if its "Umfang" checkbox is on: ExportService.
                // Before writing: still the project the check (and the
                // question) was about.
                TxtStatus.Text = Strings.Main_Status_Exporting;
                last.Reset();
                BlockExporter exporter;
                try
                {
                    exporter = await _tiaWorker.Run(t =>
                    {
                        if (!TiaSession.SameProjectFile(
                                TiaConnection.PathOf(_tia.CurrentProject()), projectFile))
                        {
                            guard.Discard();
                            return null;
                        }
                        return ExportGuard.Export(_tia.Plc, _tia.CurrentProject(), masterRoot,
                            settings, scope, guard, "Export → Master: " + masterRoot, t, last);
                    }, op.Token);
                }
                catch (OperationCanceledException)
                {
                    // Cancelled before the job started (nothing written) or
                    // between two files (master partly updated).
                    guard.Discard();
                    string text = last.Value == null
                        ? Strings.Main_Status_ExportCancelledUnchanged
                        : string.Format(Strings.Main_Status_ExportCancelledPartial,
                            FormatProgressPoint(last.Value));
                    TxtStatus.Text = text;
                    ActionLog.AddLine(text);
                    return;
                }
                if (exporter == null)
                {
                    TxtStatus.Text = Strings.Main_Status_ProjectChangedBeforeExport;
                    ActionLog.AddLine(Strings.Main_Status_ProjectChangedBeforeExport);
                    return;
                }

                SetStatusWithSkipWarning(
                    string.Format(Strings.Main_Status_ExportDone,
                        exporter.ExportedCount, exporter.SkippedCount, masterRoot),
                    exporter.SkipReasons);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_ExportError,
                    ex.Message);
            }
            finally
            {
                ReleaseWatcherDelayed();
            }
        }

        // Asks before an export that would overwrite master edits TIA lacks.
        // Default answer is No: losing unimported work must be a deliberate act.
        private bool ConfirmExportOverAtRisk(IList<CompareResult> atRisk)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Format(Strings.Main_Msg_ExportAtRisk, atRisk.Count));
            sb.AppendLine();
            foreach (CompareResult r in atRisk.Take(15))
            {
                string who = r.Origin == ChangeOrigin.Both ? Strings.Main_Origin_Both
                    : r.Origin == ChangeOrigin.Master ? Strings.Main_Origin_Master
                    : Strings.Main_Origin_Uncommitted;
                sb.AppendLine("  " + r.RelativePath + "   (" + who + ")");
            }
            if (atRisk.Count > 15) sb.AppendLine(string.Format(Strings.Main_Msg_MoreSeeLog, atRisk.Count - 15));
            sb.AppendLine();
            sb.AppendLine(Strings.Main_Msg_ExportRecommendation);
            sb.AppendLine();
            sb.AppendLine(Strings.Main_Msg_ExportAnyway);

            return ThemedMessageBox.Show(this, sb.ToString(), Strings.Main_Msg_ExportOverwriteTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                == MessageBoxResult.Yes;
        }

        // Sets the status line and, if the export skipped any blocks, appends a
        // prominent colored warning plus a tooltip listing the reasons. Skipped
        // blocks (typically inconsistent UDTs that TIA refuses to export) are
        // the usual cause of phantom "nur im Master" entries in the compare, so
        // this must be impossible to miss - but NOT modal, because auto-refresh
        // on save would otherwise spam a dialog on every save.
        private void SetStatusWithSkipWarning(string baseText,
            IReadOnlyList<string> skipReasons)
        {
            int count = skipReasons != null ? skipReasons.Count : 0;
            if (count == 0)
            {
                TxtStatus.Text = baseText;
                TxtStatus.ClearValue(TextBox.ForegroundProperty);
                TxtStatus.ToolTip = null;
                return;
            }

            // A missing-licence skip (e.g. STEP 7 Professional) is the real,
            // actionable cause - name it instead of the vague "(inconsistent?)".
            string license = ExportSkipReason.MissingLicense(skipReasons);
            TxtStatus.Text = baseText + (license != null
                ? string.Format(Strings.Main_Status_SkipLicense, count, license)
                : string.Format(Strings.Main_Status_SkipWarning, count));
            TxtStatus.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0xE0, 0xA0, 0x30));
            TxtStatus.ToolTip = string.Format(Strings.Main_Tip_SkippedOnExport,
                string.Join("\n", skipReasons));
        }

        // ===================================================================
        // Compare: current project vs master  (Fall A)
        // ===================================================================
        private void BtnCompareProjectVsMaster_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Compare, BtnCompareProjectVsMasterCore, cancellable: true);
        }

        private async Task BtnCompareProjectVsMasterCore(OperationContext op)
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }
            if (_tia.Snapshot.PlcName == null)
            {
                TxtStatus.Text = Strings.Main_Status_LoadFirst;
                return;
            }

            string masterRoot = ResolveMasterRoot(Strings.Main_Pick_MasterFolderCompare);
            if (masterRoot == null) return;

            await DoProjectVsMasterCompare(masterRoot, null, op);
        }

        // Re-export the live project and compare it against the given master
        // folder. Shared by the compare button and the refresh (F5) action.
        // Re-export the live project and compare it against the given master
        // folder. Shared by the compare button, the refresh (F5) action and
        // the automatic save-watcher. 'trigger' labels how the compare was
        // started, so the log shows whether it ran manually or automatically.
        //
        // The temp export runs on the TIA thread (cancel between two objects,
        // progress "n of m"); folder compare and display on the UI thread.
        // A cancel drops only the new, incomplete export - the previous
        // result, temp export and incremental cache stay as they were.
        // op == null: not cancellable (part of another action).
        private async Task DoProjectVsMasterCompare(string masterRoot,
            string trigger, OperationContext op)
        {
            if (trigger == null) trigger = Strings.Main_Trigger_Manual;
            if (!await EnsureConnectionAsync())
            {
                return;
            }
            if (_tia.Snapshot.PlcName == null)
            {
                TxtStatus.Text = Strings.Main_Status_LoadFirst;
                return;
            }
            if (string.IsNullOrEmpty(masterRoot) || !Directory.Exists(masterRoot))
            {
                TxtStatus.Text = Strings.Main_Status_InvalidMaster;
                return;
            }

            // Mute the folder watcher for the whole export+compare: our own
            // Openness access makes TIA write into the project folder, and
            // those writes must not be mistaken for a user save (that was the
            // feedback loop causing repeated auto-refreshes).
            _suppressWatcher = true;
            string tempRoot = null;
            try
            {
                // Reset any leftover skip-warning styling from a previous run.
                TxtStatus.ClearValue(TextBox.ForegroundProperty);
                TxtStatus.ToolTip = null;
                TxtStatus.Text = Strings.Main_Status_ExportingCompare;

                // Keep the PREVIOUS temp export around for now: the incremental
                // exporter copies unchanged block files out of it. It is
                // deleted only AFTER the new export is built (see below).
                string prevTempExport = _lastTempExport;

                // Export the live project into a fresh temp folder that we KEEP
                // (until next compare) so take-over can read these files.
                tempRoot = Path.Combine(
                    Path.GetTempPath(),
                    "TiaNsvci_Compare_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempRoot);

                // Reuse unchanged blocks unless the project, PLC or SD format
                // changed, or the user forced a full compare. Degrades safely to
                // a full export if the previous folder/cache is missing.
                string ctx = ExportService.IncrementalCacheContext(
                    _tia.ProjectFile, _tia.Snapshot.PlcName,
                    _settings.UseSdForGraphical);
                bool sameProject = ctx == _exportCacheContext;
                bool incremental = ScopeSoftware && !_forceFullCompare
                    && sameProject && _exportModifiedCache != null
                    && !string.IsNullOrEmpty(prevTempExport)
                    && Directory.Exists(prevTempExport);
                if (!ScopeSoftware)
                {
                    ActionLog.AddLine(Strings.Main_Log_SoftwareSkippedScope);
                }

                // PLC (+ alarm texts) and the HMI kinds in scope: ExportService,
                // on the TIA thread. Inputs are read here, on the UI thread.
                CompareScope scope = CurrentScope();
                bool useSd = _settings.UseSdForGraphical;
                string incrementalFrom = incremental ? prevTempExport : null;
                Dictionary<string, long> incrementalCache = incremental ? _exportModifiedCache : null;
                string exportRoot = tempRoot;
                CancellationToken token = op != null ? op.Token : CancellationToken.None;
                IProgress<OperationProgress> progress = op != null ? op.Progress : null;
                BlockExporter exporter = await _tiaWorker.Run(t => ExportService.ExportProject(
                    _tia.Plc, _tia.CurrentProject(), exportRoot, scope, useSd,
                    incrementalFrom, incrementalCache, Strings.Compare_TempExportTitle,
                    t, progress), token);

                // Software off: force a full PLC export next time it is on.
                _exportModifiedCache = ScopeSoftware ? exporter.CurrentModified : null;
                _exportCacheContext = ctx;
                _forceFullCompare = false;

                // New export is complete -> now it is safe to drop the old one.
                if (!string.IsNullOrEmpty(prevTempExport)
                    && !prevTempExport.Equals(tempRoot,
                        StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteTempDir(prevTempExport);
                }
                _lastTempExport = tempRoot;

                // Compare master (left) against fresh project export (right).
                // Master root IS the git repo root -> use it as the baseline
                // for classifying where each change came from.
                _compareGitBaselineRoot = masterRoot;
                RunCompare(masterRoot, tempRoot);

                // This compare's right side IS the live project, so allow the
                // "→ Projekt" take-over (RunCompare defaulted it to off).
                _compareRightIsLiveProject = true;
                BtnTakeToProject.IsEnabled = true;

                // Log the comparison result, explicitly noting how it was
                // triggered (manuell / F5 / automatisch nach Speichern), so
                // the history shows how often the automatic refresh fired.
                // Counts from the FULL set so the display filter never skews
                // the summary.
                int changed = _allCompareResults.Count(
                    r => r.Status == CompareStatus.Modified);
                int onlyMaster = _allCompareResults.Count(
                    r => r.Status == CompareStatus.OnlyInLeft);
                int onlyProject = _allCompareResults.Count(
                    r => r.Status == CompareStatus.OnlyInRight);
                int identical = _allCompareResults.Count(
                    r => r.Status == CompareStatus.Identical);

                ActionLog.AddSection(
                    string.Format(Strings.Main_Log_CompareProjectMaster, trigger),
                    new List<string>
                    {
                        string.Format(Strings.Main_Log_CompareCounts, changed,
                            onlyMaster, onlyProject, identical),
                        "Master: " + masterRoot
                    });

                string reuseHint = exporter.ReusedCount > 0
                    ? string.Format(Strings.Main_Status_ReuseHint,
                        exporter.ReusedCount)
                    : "";
                SetStatusWithSkipWarning(
                    string.Format(Strings.Main_Status_CompareDone,
                        DateTime.Now.ToString("HH:mm"), reuseHint),
                    exporter.SkipReasons);
            }
            catch (OperationCanceledException)
            {
                // Only the new, incomplete export goes; nothing else changed.
                if (tempRoot != null && !tempRoot.Equals(_lastTempExport,
                        StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteTempDir(tempRoot);
                }
                TxtStatus.Text = Strings.Main_Status_CompareCancelled;
                ActionLog.AddLine(Strings.Main_Status_CompareCancelled);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_CompareError,
                    ex.Message);
            }
            finally
            {
                ReleaseWatcherDelayed();
            }
        }

        // Re-enable the folder watcher a few seconds after our own work
        // finishes, so TIA's trailing background writes don't immediately
        // trigger a fresh auto-refresh.
        private void ReleaseWatcherDelayed()
        {
            var release = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3)
            };
            release.Tick += (s, ev) =>
            {
                release.Stop();
                _suppressWatcher = false;
            };
            release.Start();
        }

        // ===================================================================
        // Compare: two arbitrary folders  (Fall C)
        // ===================================================================
        // F5 anywhere in the window triggers a refresh of the comparison.
        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.F5)
            {
                BtnRefreshCompare_Click(sender, e);
                e.Handled = true;
            }
        }

        // -------------------------------------------------------------------
        // Auto-refresh on save: watch the project's .ap20 file on disk.
        //
        // TIA raises no Openness event on save, and this tool runs OUTSIDE
        // TIA, so it cannot hook the Save button directly. Watching the WHOLE
        // project folder fired far too often (every internal TIA write). The
        // main .ap20 file is rewritten on save but not on every tiny internal
        // operation, so it is a much closer proxy for "the user saved". We
        // watch just that one file. We still debounce (TIA may touch it a
        // couple of times per save) and marshal the refresh onto the UI/STA
        // thread, since the Openness connection is thread-bound.
        // -------------------------------------------------------------------
        private void StartProjectWatcher()
        {
            StopProjectWatcher();

            if (!_settings.AutoRefreshOnSave) return;
            if (!_tia.Snapshot.IsConnected) return;

            string projectFile = _tia.Snapshot.ProjectFile;
            if (projectFile == null || !File.Exists(projectFile))
            {
                return;
            }

            string folder = Path.GetDirectoryName(projectFile);
            string fileName = Path.GetFileName(projectFile);
            if (folder == null || fileName == null) return;

            if (_saveDebounce == null)
            {
                _saveDebounce = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(2)
                };
                _saveDebounce.Tick += SaveDebounce_Tick;
            }

            // Watch ONLY the .ap20 file (Filter), not the whole tree.
            _projectWatcher = new FileSystemWatcher(folder)
            {
                Filter = fileName,
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite
                    | NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            _projectWatcher.Changed += ProjectFolder_Changed;
            _projectWatcher.Created += ProjectFolder_Changed;
            _projectWatcher.Renamed += ProjectFolder_Changed;

            TxtStatus.Text = string.Format(Strings.Main_Status_AutoRefreshActive,
                fileName);
        }

        private void StopProjectWatcher()
        {
            if (_projectWatcher != null)
            {
                _projectWatcher.EnableRaisingEvents = false;
                _projectWatcher.Changed -= ProjectFolder_Changed;
                _projectWatcher.Created -= ProjectFolder_Changed;
                _projectWatcher.Renamed -= ProjectFolder_Changed;
                _projectWatcher.Dispose();
                _projectWatcher = null;
            }
            if (_saveDebounce != null)
            {
                _saveDebounce.Stop();
            }
        }

        // Fired on a worker thread for every file write during a save. We do
        // not refresh here; we (re)start the debounce timer on the UI thread
        // so an entire save burst collapses into a single refresh.
        private void ProjectFolder_Changed(object sender, FileSystemEventArgs e)
        {
            // Ignore everything while WE are exporting/comparing - those writes
            // are caused by our own Openness access, not by a user save. This
            // breaks the feedback loop (export -> TIA writes -> watcher fires
            // -> export -> ...).
            if (_suppressWatcher) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_saveDebounce == null) return;
                if (_suppressWatcher) return;
                _saveDebounce.Stop();
                _saveDebounce.Start();
            }));
        }

        // Fires once after writes settle -> do the actual refresh.
        private void SaveDebounce_Tick(object sender, EventArgs e)
        {
            _saveDebounce.Stop();

            // A save during a running action is not lost: one refresh runs
            // once that action has ended (later saves fold into it).
            _ops.RunWhenIdle(() => RunTiaActionAsync(Strings.Op_Compare, AutoRefreshAfterSave,
                cancellable: true));
        }

        private async Task AutoRefreshAfterSave(OperationContext op)
        {
            // Only auto-refresh when a Project↔Master comparison is active;
            // otherwise there is nothing meaningful to refresh.
            if (_compareLeftRoot == null || !_compareRightIsLiveProject)
            {
                return;
            }

            // Enforce a minimum gap between automatic refreshes. Even if TIA
            // keeps touching the project folder in the background, we refresh
            // at most once per gap - no machine-gun re-exports.
            if (DateTime.Now - _lastAutoRefresh < MinAutoRefreshGap)
            {
                return;
            }
            _lastAutoRefresh = DateTime.Now;

            TxtStatus.Text = Strings.Main_Status_ProjectChanged;
            await DoProjectVsMasterCompare(_compareLeftRoot,
                Strings.Main_Trigger_AutoSave, op);
        }

        // Refresh (F5 / button): repeat the LAST comparison from scratch.
        // - If the last compare was Project↔Master: re-export the live project
        //   and compare against the same master folder again. This is the
        //   "I changed something in TIA, show me what's different now" action.
        // - If it was a two-folder compare: just re-run that folder compare.
        // Does nothing useful if no comparison has been run yet.
        private void BtnRefreshCompare_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Compare, BtnRefreshCompareCore, cancellable: true);
        }

        private async Task BtnRefreshCompareCore(OperationContext op)
        {
            if (_compareLeftRoot == null)
            {
                TxtStatus.Text = Strings.Main_Status_NoCompareYet;
                return;
            }

            if (_compareRightIsLiveProject)
            {
                // Re-export the project and compare against the same master.
                await DoProjectVsMasterCompare(_compareLeftRoot,
                    Strings.Main_Trigger_Refresh, op);
            }
            else
            {
                // Repeat the two-folder compare with the same two folders.
                try
                {
                    RunCompare(_compareLeftRoot, _compareRightRoot);
                    TxtStatus.Text = string.Format(Strings.Main_Status_RefreshedTwoFolders,
                        _allCompareResults.Count);

                    ActionLog.AddSection(
                        Strings.Main_Log_CompareTwoRefresh,
                        new List<string>
                        {
                            string.Format(Strings.Main_Log_Entries,
                                _allCompareResults.Count),
                            string.Format(Strings.Main_Log_Left, _compareLeftRoot),
                            string.Format(Strings.Main_Log_Right, _compareRightRoot)
                        });
                }
                catch (Exception ex)
                {
                    TxtStatus.Text = string.Format(Strings.Main_Status_RefreshError,
                        ex.Message);
                }
            }
        }

        // Escape hatch for the incremental compare: force a full re-export of
        // every block, ignoring the ModifiedDate cache. Use when a change is
        // suspected but not shown (e.g. if TIA did not bump a ModifiedDate).
        private void BtnFullCompare_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Compare, BtnFullCompareCore, cancellable: true);
        }

        private async Task BtnFullCompareCore(OperationContext op)
        {
            _forceFullCompare = true;
            _exportModifiedCache = null;

            if (_compareLeftRoot != null && _compareRightIsLiveProject)
            {
                await DoProjectVsMasterCompare(_compareLeftRoot,
                    Strings.Main_Trigger_Full, op);
            }
            else
            {
                // No live Project↔Master compare active yet - start one; the
                // force flag is consumed by that run.
                await BtnCompareProjectVsMasterCore(op);
            }
        }

        private void BtnCompareTwoFolders_Click(object sender, RoutedEventArgs e)
        {
            string leftRoot = PickFolder(Strings.Main_Pick_FirstFolder);
            if (leftRoot == null) return;

            string rightRoot = PickFolder(Strings.Main_Pick_SecondFolder);
            if (rightRoot == null) return;

            try
            {
                // Two arbitrary folders: no git baseline -> no origin
                // classification, changes stay a plain "geändert".
                _compareGitBaselineRoot = null;
                RunCompare(leftRoot, rightRoot);
                TxtStatus.Text = string.Format(Strings.Main_Status_CompareDoneTwoFolders,
                    _allCompareResults.Count);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_CompareError,
                    ex.Message);
            }
        }

        // Shared compare routine - fills the compare list.
        private void RunCompare(string leftRoot, string rightRoot)
        {
            _allCompareResults.Clear();

            // Remember roots for the take-over step.
            _compareLeftRoot = leftRoot;
            _compareRightRoot = rightRoot;

            // Default: the right side is NOT the live project. The
            // Project↔Master compare sets this to true explicitly afterwards.
            _compareRightIsLiveProject = false;

            // Compare + scope filter + change origin + change blocks live in
            // CompareService (Core), shared with the nsvci CLI.
            // A new comparison invalidates any cached dependency graph; it is
            // rebuilt lazily from the master root when first needed.
            _masterSymbolIndex = null;
            _masterDepGraph = null;

            foreach (var r in CompareService.CompareFolders(leftRoot, rightRoot,
                _settings.IgnorePatterns, CurrentScope(), _compareGitBaselineRoot))
            {
                _allCompareResults.Add(r);
            }

            // Populate the visible list from the full set, applying the filter.
            ApplyCompareFilter();

            // Fresh compare -> nothing selected yet; reset the header toggle.
            if (ChkSelectAll != null) ChkSelectAll.IsChecked = false;

            // Take-over to master is now possible.
            BtnTakeToMaster.IsEnabled = true;

            // Take-over to the PROJECT is only valid when the right side IS
            // the live TIA project (the Project↔Master compare). For a
            // two-arbitrary-folders compare it would import into whatever
            // project happens to be open - which is unrelated and dangerous.
            BtnTakeToProject.IsEnabled = _compareRightIsLiveProject;
        }

        // Version-line detection and change-block counting: CompareService.

        // Classify a modified block/UDT by how dangerous the change is for the
        // objects that depend on it (blast-radius severity), returning the full
        // result (reasons) and stamping r.Severity for the badge. Null when the
        // row is not a classifiable PLC object (identical / one-sided / tag table
        // / non-symbol). The old/new orientation follows the change origin so
        // "added" vs "removed" reflects the direction the change actually goes
        // (project -> master by default; master -> project when the master moved).
        private SeverityResult ClassifyRow(CompareResult r, SymbolIndex index)
        {
            if (r.Status != CompareStatus.Modified) return null;
            if (r.LeftFullPath == null || r.RightFullPath == null) return null;

            string ext = Path.GetExtension(r.RelativePath).ToLowerInvariant();
            if (ext != ".scl" && ext != ".xml" && ext != ".s7dcl") return null;

            bool? optimized = null;
            if (index != null)
            {
                SymbolInfo sym = index.Resolve(
                    Path.GetFileNameWithoutExtension(r.RelativePath));
                if (sym != null)
                {
                    if (sym.Kind == SymbolKind.TagTable) return null; // no interface
                    optimized = sym.IsOptimized;
                }
            }

            try
            {
                string leftText = FolderComparer.ReadTextFile(r.LeftFullPath);   // master
                string rightText = FolderComparer.ReadTextFile(r.RightFullPath); // project

                string oldText, newText;
                if (r.Origin == ChangeOrigin.Master)
                {
                    // The master moved; the project still holds the old state.
                    oldText = rightText;
                    newText = leftText;
                }
                else
                {
                    // Default / project-origin: the project holds the new state.
                    oldText = leftText;
                    newText = rightText;
                }

                SeverityResult result = SeverityClassifier.Classify(
                    oldText, newText, ext == ".xml", optimized);
                r.Severity = result.Severity;
                return result;
            }
            catch
            {
                return null;   // leave Severity None on any read/parse failure
            }
        }

        // -------------------------------------------------------------------
        // "Änderung erklären" (blast-radius view)
        // -------------------------------------------------------------------

        // Right-click selects the row under the cursor so the context menu acts
        // on it (WPF ListView does not select on right-click by default).
        private void LstCompare_PreviewMouseRightButtonDown(object sender,
            System.Windows.Input.MouseButtonEventArgs e)
        {
            DependencyObject dep = e.OriginalSource as DependencyObject;
            while (dep != null && !(dep is ListViewItem))
                dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);
            if (dep is ListViewItem item) item.IsSelected = true;
        }

        private void ExplainChange_Click(object sender, RoutedEventArgs e)
        {
            var row = LstCompare.SelectedItem as CompareResult;
            if (row == null)
            {
                ThemedMessageBox.Show(this, Strings.Main_Msg_NoRowSelected,
                    Strings.Main_Msg_ExplainTitle,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (row.Status != CompareStatus.Modified)
            {
                ThemedMessageBox.Show(this,
                    string.Format(Strings.Main_Msg_ExplainOnlyModified,
                        row.StatusText), Strings.Main_Msg_ExplainTitle,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!EnsureDepGraph())
            {
                ThemedMessageBox.Show(this,
                    Strings.Main_Msg_NoMasterForAnalysis,
                    Strings.Main_Msg_ExplainTitle,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                ExplainReport report = BuildExplainReport(row);
                var win = new ExplainChangeWindow(row, report) { Owner = this };
                win.Show();
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(this,
                    string.Format(Strings.Main_Msg_AnalysisFailed, ex.Message),
                    Strings.Main_Msg_ExplainTitle, MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        // Context-menu "Diff öffnen": same as double-clicking the row.
        private void ExplainContextDiff_Click(object sender, RoutedEventArgs e)
        {
            LstCompare_MouseDoubleClick(sender, e);
        }

        // Build (once) and cache the master's symbol index + dependency graph.
        // Rebuilt after each compare (fields cleared in RunCompare). Returns
        // false if there is no master root to build from.
        private bool EnsureDepGraph()
        {
            if (_masterDepGraph != null) return true;

            string root = _compareLeftRoot;   // master side of the last compare
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return false;

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                _masterSymbolIndex = SymbolIndex.Build(root);
                _masterDepGraph = DependencyGraph.Build(_masterSymbolIndex);
                return true;
            }
            catch
            {
                _masterSymbolIndex = null;
                _masterDepGraph = null;
                return false;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        // Import ordering moved to ImportService (TiaNsvci.Core).

        // Assemble the facts shown in the explain window: severity + reasons,
        // then the direct and transitive dependents (reverse reachability).
        private ExplainReport BuildExplainReport(CompareResult row)
        {
            var report = new ExplainReport { Title = row.RelativePath };

            SeverityResult sev = ClassifyRow(row, _masterSymbolIndex);
            if (sev != null) report.Reasons.AddRange(sev.Reasons);
            report.ChangeBlocks = row.ChangeBlocks ?? -1;

            string name = Path.GetFileNameWithoutExtension(row.RelativePath);
            SymbolInfo sym = _masterSymbolIndex != null
                ? _masterSymbolIndex.Resolve(name) : null;

            if (sym == null)
            {
                report.KindText = Strings.Main_Explain_NotInIndex;
                report.Coverage = CoverageNote(false);
                return report;
            }

            report.KindText = KindLabel(sym.Kind)
                + (sym.IsOptimized.HasValue
                    ? (sym.IsOptimized.Value ? Strings.Main_Explain_Optimized
                        : Strings.Main_Explain_NotOptimized)
                    : "");

            var direct = new HashSet<string>(
                _masterDepGraph.DirectDependents(name),
                StringComparer.OrdinalIgnoreCase);
            HashSet<string> all = _masterDepGraph.TransitiveDependents(name);

            report.Direct = direct
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(DisplayDependent).ToList();
            report.Indirect = all
                .Where(n => !direct.Contains(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(DisplayDependent).ToList();

            report.Coverage = CoverageNote(true);
            return report;
        }

        private string DisplayDependent(string name)
        {
            SymbolInfo s = _masterSymbolIndex != null
                ? _masterSymbolIndex.Resolve(name) : null;
            return s != null ? name + "  ·  " + KindLabel(s.Kind) : name;
        }

        private static string KindLabel(SymbolKind k)
        {
            switch (k)
            {
                case SymbolKind.FunctionBlock:     return "FB";
                case SymbolKind.Function:          return "FC";
                case SymbolKind.OrganizationBlock: return "OB";
                case SymbolKind.DataBlock:         return "DB";
                case SymbolKind.Udt:               return "UDT";
                case SymbolKind.TagTable:          return "Tags";
                default:                           return "?";
            }
        }

        private static string CoverageNote(bool symbolFound)
        {
            string basis = Strings.Main_Explain_CoverageBasis;
            if (!symbolFound)
                basis = Strings.Main_Explain_Unresolved + basis;
            return basis;
        }

        // Rebuild the visible (bound) list from the full result set, applying
        // the persisted display filter. Keeps the sort from RunCompare since
        // _allCompareResults is already ordered.
        private void ApplyCompareFilter()
        {
            _compareResults.Clear();
            foreach (var r in _allCompareResults)
            {
                if (_settings.HideIdenticalInCompare
                    && r.Status == CompareStatus.Identical)
                {
                    continue;
                }
                _compareResults.Add(r);
            }
            UpdateCompareSummary();
            UpdateSelectionCount();
            UpdateCompareEmptyState();
        }

        // ---- Empty states ------------------------------------------------
        // An empty list says why it is empty and offers the one action that
        // fills it: connect, compare, or show the hidden identical files.

        private Action _compareEmptyAction;
        private Action _historyEmptyAction;

        private void UpdateCompareEmptyState()
        {
            if (CompareEmpty == null) return;
            if (_compareResults.Count > 0)
            {
                CompareEmpty.Visibility = Visibility.Collapsed;
                return;
            }

            if (_allCompareResults.Count > 0)
            {
                // Everything left is identical and the filter hides it. The
                // summary line above would say the same: hide it meanwhile.
                ShowEmpty(CompareEmpty, CompareEmptyGlyph, CompareEmptyTitle, CompareEmptyBody,
                    CompareEmptyAction, "\uE73E", Strings.Empty_IdenticalTitle,
                    string.Format(Strings.Empty_IdenticalBody, _allCompareResults.Count),
                    Strings.Empty_ShowIdentical, false);
                _compareEmptyAction = () => ChkHideIdentical.IsChecked = false;
                if (TxtCompareSummary != null)
                    TxtCompareSummary.Visibility = Visibility.Collapsed;
            }
            else if (!_pillConnected)
            {
                ShowEmpty(CompareEmpty, CompareEmptyGlyph, CompareEmptyTitle, CompareEmptyBody,
                    CompareEmptyAction, "\uE71B", Strings.Empty_NotConnectedTitle,
                    Strings.Main_Status_Start, Strings.Main_ConnectTia, true);
                _compareEmptyAction = () => BtnConnect_Click(this, new RoutedEventArgs());
            }
            else
            {
                ShowEmpty(CompareEmpty, CompareEmptyGlyph, CompareEmptyTitle, CompareEmptyBody,
                    CompareEmptyAction, "\uE8AB", Strings.Empty_ReadyTitle,
                    Strings.Empty_ReadyBody, Strings.Main_CompareProjectVsMaster, true);
                _compareEmptyAction = () => BtnCompareProjectVsMaster_Click(this, new RoutedEventArgs());
            }
        }

        private bool _gitIsRepo;
        private bool _historyFailed;

        private void UpdateHistoryEmptyState()
        {
            if (HistoryEmpty == null) return;
            if (_history.Count > 0)
            {
                HistoryEmpty.Visibility = Visibility.Collapsed;
                return;
            }

            if (_gitRepoRoot == null)
            {
                ShowEmpty(HistoryEmpty, HistoryEmptyGlyph, HistoryEmptyTitle, HistoryEmptyBody,
                    HistoryEmptyAction, "\uE8B7", Strings.Empty_NoRepoTitle,
                    Strings.Empty_NoRepoBody, Strings.Main_GitPickRepo, false);
                _historyEmptyAction = () => BtnGitPickRepo_Click(this, new RoutedEventArgs());
            }
            else if (!_gitIsRepo)
            {
                ShowEmpty(HistoryEmpty, HistoryEmptyGlyph, HistoryEmptyTitle, HistoryEmptyBody,
                    HistoryEmptyAction, "\uE8B7", Strings.Empty_NotRepoTitle,
                    Strings.Empty_NotRepoBody, Strings.Main_GitInit, false);
                _historyEmptyAction = () => BtnGitInit_Click(this, new RoutedEventArgs());
            }
            else if (_historyFailed)
            {
                ShowEmpty(HistoryEmpty, HistoryEmptyGlyph, HistoryEmptyTitle, HistoryEmptyBody,
                    HistoryEmptyAction, "\uE783", Strings.Empty_HistoryErrorTitle,
                    Strings.Empty_HistoryErrorBody, null, false);
                _historyEmptyAction = null;
            }
            else
            {
                ShowEmpty(HistoryEmpty, HistoryEmptyGlyph, HistoryEmptyTitle, HistoryEmptyBody,
                    HistoryEmptyAction, "\uE81C", Strings.Empty_NoCommitsTitle,
                    Strings.Empty_NoCommitsBody, null, false);
                _historyEmptyAction = null;
            }
        }

        // primary: the empty state's action is the screen's main next step.
        private static void ShowEmpty(FrameworkElement panel, TextBlock glyph, TextBlock title,
            TextBlock body, Button action, string glyphText, string titleText,
            string bodyText, string actionText, bool primary)
        {
            glyph.Text = glyphText;
            title.Text = titleText;
            body.Text = bodyText;
            action.Visibility = actionText != null ? Visibility.Visible : Visibility.Collapsed;
            action.Content = actionText;
            if (primary) action.SetResourceReference(StyleProperty, "PrimaryButton");
            else action.ClearValue(StyleProperty);
            panel.Visibility = Visibility.Visible;
        }

        // Banner glyph, glyph colour and border follow the message severity.
        // Info keeps the neutral card look; only problems get colour.
        private void TxtStatus_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TxtStatusGlyph == null || StatusBanner == null) return;
            switch (StatusClassifier.Classify(TxtStatus.Text))
            {
                case StatusSeverity.Error:
                    TxtStatusGlyph.Text = "";
                    TxtStatusGlyph.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                    StatusBanner.SetResourceReference(Border.BorderBrushProperty, "DangerBrush");
                    break;
                case StatusSeverity.Warning:
                    TxtStatusGlyph.Text = "";
                    TxtStatusGlyph.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                    StatusBanner.SetResourceReference(Border.BorderBrushProperty, "WarningBrush");
                    break;
                default:
                    TxtStatusGlyph.Text = "";
                    TxtStatusGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    StatusBanner.ClearValue(Border.BorderBrushProperty);
                    break;
            }
        }

        private void CompareEmptyAction_Click(object sender, RoutedEventArgs e)
        {
            _compareEmptyAction?.Invoke();
        }

        private void HistoryEmptyAction_Click(object sender, RoutedEventArgs e)
        {
            _historyEmptyAction?.Invoke();
        }

        // One quiet line above the list: what differs, by direction.
        // Counted from the FULL set so the display filter never skews it.
        private void UpdateCompareSummary()
        {
            if (TxtCompareSummary == null) return;
            if (_allCompareResults.Count == 0)
            {
                TxtCompareSummary.Visibility = Visibility.Collapsed;
                return;
            }

            int inProject = 0, inMaster = 0, both = 0, other = 0;
            int onlyMaster = 0, onlyProject = 0, identical = 0;
            foreach (var r in _allCompareResults)
            {
                switch (r.Status)
                {
                    case CompareStatus.Identical: identical++; break;
                    case CompareStatus.OnlyInLeft: onlyMaster++; break;
                    case CompareStatus.OnlyInRight: onlyProject++; break;
                    case CompareStatus.Modified:
                        if (r.Origin == ChangeOrigin.Project) inProject++;
                        else if (r.Origin == ChangeOrigin.Master) inMaster++;
                        else if (r.Origin == ChangeOrigin.Both) both++;
                        else other++;
                        break;
                }
            }

            var parts = new List<string>();
            if (inProject > 0) parts.Add(string.Format(Strings.Main_Sum_InProject, inProject));
            if (inMaster > 0) parts.Add(string.Format(Strings.Main_Sum_InMaster, inMaster));
            if (both > 0) parts.Add(string.Format(Strings.Main_Sum_Both, both));
            if (other > 0) parts.Add(string.Format(Strings.Main_Sum_Other, other));
            if (onlyProject > 0) parts.Add(string.Format(Strings.Main_Sum_OnlyProject, onlyProject));
            if (onlyMaster > 0) parts.Add(string.Format(Strings.Main_Sum_OnlyMaster, onlyMaster));

            TxtCompareSummary.Text = parts.Count == 0
                ? string.Format(Strings.Main_Sum_AllIdentical, identical)
                : string.Join("  ·  ", parts) + "  ·  "
                    + string.Format(Strings.Main_Sum_IdenticalCount, identical);
            TxtCompareSummary.Visibility = Visibility.Visible;
        }

        // "N ausgewählt" next to the take-over buttons.
        private void UpdateSelectionCount()
        {
            if (TxtSelectionCount == null) return;
            int n = _compareResults.Count(r => r.IsSelected);
            TxtSelectionCount.Text = n == 0 ? Strings.Main_NothingSelected
                : n == 1 ? Strings.Main_Sel_One
                : string.Format(Strings.Main_Sel_Many, n);

            // Per direction, only the files it acts on (same filters as the
            // take-over handlers): identical files do nothing either way, and
            // files only in the project can't be imported from the master.
            int toMaster = _compareResults.Count(r => r.IsSelected
                && (r.Status == CompareStatus.Modified
                    || r.Status == CompareStatus.OnlyInRight
                    || r.Status == CompareStatus.OnlyInLeft));
            int toProject = _compareResults.Count(r => r.IsSelected
                && (r.Status == CompareStatus.Modified
                    || r.Status == CompareStatus.OnlyInLeft));
            SetCount(TxtToMasterCount, toMaster);
            SetCount(TxtToProjectCount, toProject);
        }

        // GridView has no star width: give the last column (file path, commit
        // message) whatever the list has left, so maximizing uses the space.
        private void StretchLastColumn(object sender, SizeChangedEventArgs e)
        {
            var list = sender as ListView;
            var grid = list?.View as GridView;
            if (grid == null || grid.Columns.Count == 0) return;

            double others = 0;
            for (int i = 0; i < grid.Columns.Count - 1; i++)
                others += grid.Columns[i].ActualWidth;
            // Viewport = list width minus a visible scrollbar; 10 = row padding.
            var sv = FindDescendant<ScrollViewer>(list);
            double available = sv != null && sv.ViewportWidth > 0
                ? sv.ViewportWidth
                : list.ActualWidth - SystemParameters.VerticalScrollBarWidth;
            grid.Columns[grid.Columns.Count - 1].Width = Math.Max(200, available - others - 10);
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                var hit = child as T ?? FindDescendant<T>(child);
                if (hit != null) return hit;
            }
            return null;
        }

        private static void SetCount(TextBlock target, int count)
        {
            if (target == null) return;
            target.Text = count.ToString();
            target.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RowCheck_Click(object sender, RoutedEventArgs e)
        {
            UpdateSelectionCount();
        }

        // ---- compare/export scope (the "Umfang" checkboxes) -------------
        // Which object kinds are exported and compared. Unchecked kinds are
        // skipped on the next export (faster) and excluded from the result set
        // (so they never show as phantom "only in master" or get deployed).

        private static bool Scope(CheckBox c)
        {
            return c == null || c.IsChecked == true;   // null (pre-init) = on
        }

        private bool ScopeSoftware { get { return Scope(ChkScopeSoftware); } }
        private bool ScopePlcTypes { get { return Scope(ChkScopePlcTypes); } }
        private bool ScopeTextLists { get { return Scope(ChkScopeTextLists); } }
        private bool ScopeTags { get { return Scope(ChkScopeTags); } }
        private bool ScopeScreens { get { return Scope(ChkScopeScreens); } }
        private bool ScopePopups { get { return Scope(ChkScopePopups); } }
        private bool ScopeTemplates { get { return Scope(ChkScopeTemplates); } }
        private bool ScopeSlideins { get { return Scope(ChkScopeSlideins); } }
        private bool ScopeFaceplates { get { return Scope(ChkScopeFaceplates); } }

        // The current "Umfang" checkboxes as a Core CompareScope.
        private CompareScope CurrentScope()
        {
            return new CompareScope
            {
                Software = ScopeSoftware, PlcTypes = ScopePlcTypes,
                TextLists = ScopeTextLists,
                Tags = ScopeTags, Screens = ScopeScreens, Popups = ScopePopups,
                Templates = ScopeTemplates, Slideins = ScopeSlideins,
                Faceplates = ScopeFaceplates
            };
        }

        // True when the given compare path belongs to a currently enabled kind.
        private bool IsPathInScope(string relativePath)
        {
            return CurrentScope().IsPathInScope(relativePath);
        }

        // Scope checkbox toggled: the change applies to the NEXT export/compare
        // (re-export is the slow part the user is controlling), so just hint it.
        private void ChkScope_Changed(object sender, RoutedEventArgs e)
        {
            UpdateScopeLabel();
            if (_allCompareResults != null && _allCompareResults.Count > 0
                && TxtStatus != null)
            {
                TxtStatus.Text = Strings.Main_Status_ScopeChanged;
            }
        }

        private void BtnScope_Click(object sender, RoutedEventArgs e)
        {
            if (PopScope != null) PopScope.IsOpen = !PopScope.IsOpen;
        }

        // "Umfang: alle" / "Umfang: 5 von 8" on the dropdown button.
        private void UpdateScopeLabel()
        {
            if (TxtScope == null) return;
            var boxes = new[] { ChkScopeSoftware, ChkScopePlcTypes, ChkScopeTextLists,
                ChkScopeTags, ChkScopeScreens, ChkScopePopups,
                ChkScopeTemplates, ChkScopeSlideins, ChkScopeFaceplates };
            int on = boxes.Count(Scope);
            TxtScope.Text = on == boxes.Length ? Strings.Main_ScopeAll
                : on == 0 ? Strings.Main_ScopeNone
                : string.Format(Strings.Main_ScopeSome, on, boxes.Length);
        }

        // Header checkbox: select/deselect all VISIBLE compare rows at once.
        // Acts on _compareResults (the filtered, shown set) so hidden rows are
        // never silently selected for a take-over. e.Handled stops the click
        // from also triggering the column's sort.
        private void ChkSelectAll_Click(object sender, RoutedEventArgs e)
        {
            bool check = ChkSelectAll.IsChecked == true;
            foreach (var r in _compareResults)
            {
                r.IsSelected = check;
            }
            UpdateSelectionCount();
            e.Handled = true;
        }

        // "Identische ausblenden" toggled -> persist and re-apply the filter.
        private void ChkHideIdentical_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressHideIdenticalEvent) return;

            _settings.HideIdenticalInCompare =
                ChkHideIdentical != null && ChkHideIdentical.IsChecked == true;
            _settings.Save();
            ApplyCompareFilter();
        }

        // Change-origin classification: CompareService.ClassifyChangeOrigin.

        // Keyboard on the compare list. One selection model: the ticks decide
        // what a take-over acts on; highlighting (click, Shift/Ctrl, Ctrl+A)
        // only picks rows, and Space turns the highlighted rows into ticks.
        //   Space  tick the highlighted rows (all ticked already: untick them)
        //   Enter  open the diff of the focused row (same as double-click)
        private void LstCompare_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // A focused row checkbox handles Space itself.
            if (e.OriginalSource is CheckBox) return;

            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
            {
                var rows = LstCompare.SelectedItems.OfType<CompareResult>().ToList();
                if (rows.Count == 0) return;
                bool tick = rows.Any(r => !r.IsSelected);
                foreach (var r in rows) r.IsSelected = tick;
                UpdateSelectionCount();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                LstCompare_MouseDoubleClick(sender, e);
                e.Handled = true;
            }
        }

        // Enter on a commit = double-click (show what it changed).
        private void LstHistory_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                LstHistory_MouseDoubleClick(sender, e);
                e.Handled = true;
            }
        }

        // Ctrl+Enter in the message box commits (when Commit is available).
        private void TxtCommitMessage_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control
                && BtnGitCommit.IsEnabled)
            {
                BtnGitCommit_Click(sender, e);
                e.Handled = true;
            }
        }

        // Double-click a row -> open the line-by-line diff window.
        private void LstCompare_MouseDoubleClick(object sender, RoutedEventArgs e)
        {
            var selected = LstCompare.SelectedItem as CompareResult;
            if (selected == null) return;

            // At least one side must exist to show anything. A file that only
            // exists in the project (OnlyInRight) or only in the master
            // (OnlyInLeft) opens fine: the diff then shows every line as
            // added/removed, which is exactly what you want to review before
            // a take-over.
            bool leftExists = selected.LeftFullPath != null
                && File.Exists(selected.LeftFullPath);
            bool rightExists = selected.RightFullPath != null
                && File.Exists(selected.RightFullPath);

            if (!leftExists && !rightExists)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_FileOnNeitherSide,
                    selected.StatusText);
                return;
            }

            var diffWindow = new DiffWindow(selected, this, _settings);
            diffWindow.Owner = this;
            diffWindow.Show();
        }

        // -------------------------------------------------------------------
        // Take selected files from PROJECT into MASTER (Schritt 1)
        // Only copies files on disk - no TIA project is modified.
        // -------------------------------------------------------------------
        private void BtnTakeToMaster_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_ApplyToMaster, op => BtnTakeToMasterCore());
        }

        private async Task BtnTakeToMasterCore()
        {
            // Which side is the master? In "Projekt ↔ Master" the LEFT root
            // is the master, the RIGHT root is the project (temp export).
            if (_compareLeftRoot == null || _compareRightRoot == null)
            {
                TxtStatus.Text = Strings.Main_Status_CompareFirst;
                return;
            }

            // Gather the checked rows that actually exist on the project side.
            var selected = _compareResults
                .Where(r => r.IsSelected)
                .ToList();

            if (selected.Count == 0)
            {
                TxtStatus.Text = Strings.Main_Status_NoFileSelected;
                return;
            }

            // Files that exist only in the master can't be taken FROM project
            // - but they CAN be deleted from the master: they were removed in
            // the project, and checking them means "mirror that removal".
            var takeable = selected
                .Where(r => r.Status == CompareStatus.Modified
                         || r.Status == CompareStatus.OnlyInRight)
                .ToList();

            var deletable = selected
                .Where(r => r.Status == CompareStatus.OnlyInLeft)
                .ToList();

            if (takeable.Count == 0 && deletable.Count == 0)
            {
                TxtStatus.Text = Strings.Main_Status_NothingTakeable;
                return;
            }

            // Build the confirmation text.
            var sb = new StringBuilder();
            if (takeable.Count > 0)
            {
                sb.AppendLine(Strings.Main_Msg_TakeToMasterOverwrite);
                sb.AppendLine();
                foreach (var r in takeable)
                {
                    sb.AppendLine("   " + r.RelativePath + "  (" + r.StatusText + ")");
                }
            }
            if (deletable.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(Strings.Main_Msg_TakeToMasterDelete);
                sb.AppendLine();
                foreach (var r in deletable)
                {
                    sb.AppendLine("   " + r.RelativePath);
                }
                sb.AppendLine();
                sb.AppendLine(Strings.Main_Msg_GitRestorable);
            }
            sb.AppendLine();
            sb.AppendLine(Strings.Main_Msg_BackupQuestion);
            sb.AppendLine();
            sb.AppendLine(Strings.Main_Msg_Proceed);

            var answer = ThemedMessageBox.Show(sb.ToString(),
                Strings.Main_Msg_ConfirmToMasterTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
            {
                TxtStatus.Text = Strings.Main_Status_TakeoverCancelled;
                return;
            }

            // Perform the copy: project file (right) -> master (left).
            int copied = 0;
            var errors = new List<string>();

            foreach (var r in takeable)
            {
                try
                {
                    // Project-side source file.
                    string source = r.RightFullPath
                        ?? Path.Combine(_compareRightRoot, r.RelativePath);

                    // Master-side target (may not exist yet for OnlyInRight).
                    string target = Path.Combine(_compareLeftRoot, r.RelativePath);

                    // Make sure the target subfolder exists.
                    Directory.CreateDirectory(Path.GetDirectoryName(target));

                    File.Copy(source, target, overwrite: true);
                    copied++;
                }
                catch (Exception ex)
                {
                    errors.Add(r.RelativePath + ": " + ex.Message);
                }
            }

            // Perform the deletions: remove master files whose blocks no
            // longer exist in the project.
            int deleted = 0;
            foreach (var r in deletable)
            {
                try
                {
                    string target = r.LeftFullPath
                        ?? Path.Combine(_compareLeftRoot, r.RelativePath);

                    if (File.Exists(target))
                    {
                        File.Delete(target);
                        deleted++;
                    }

                    // SD blocks are a .s7dcl/.s7res pair - remove the sidecar
                    // too (harmless if it was checked as its own row and is
                    // already gone).
                    string sidecar = null;
                    if (target.EndsWith(".s7dcl",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        sidecar = Path.ChangeExtension(target, ".s7res");
                    }
                    else if (target.EndsWith(".s7res",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        sidecar = Path.ChangeExtension(target, ".s7dcl");
                    }
                    if (sidecar != null && File.Exists(sidecar))
                    {
                        File.Delete(sidecar);
                    }

                    // Clean up now-empty folders up to the master root, so
                    // deleted groups don't leave empty directory husks.
                    string dir = Path.GetDirectoryName(target);
                    while (dir != null
                        && !string.Equals(dir.TrimEnd('\\'),
                            _compareLeftRoot.TrimEnd('\\'),
                            StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(dir)
                        && Directory.GetFileSystemEntries(dir).Length == 0)
                    {
                        Directory.Delete(dir);
                        dir = Path.GetDirectoryName(dir);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(r.RelativePath + ": " + ex.Message);
                }
            }

            string msg = string.Format(Strings.Main_Status_TakenToMaster, copied)
                + (deleted > 0
                    ? string.Format(Strings.Main_Status_TakenDeletedSuffix, deleted)
                    : ".");
            if (errors.Count > 0)
            {
                msg += string.Format(Strings.Main_Status_ErrorsSuffix, errors.Count);
            }
            TxtStatus.Text = msg;

            // Log this take-over.
            var logLines = new List<string>();
            foreach (var r in takeable)
            {
                logLines.Add(string.Format(Strings.Main_Log_TakenOver,
                    r.RelativePath, r.StatusText));
            }
            foreach (var r in deletable)
            {
                logLines.Add(string.Format(Strings.Main_Log_DeletedInProject,
                    r.RelativePath));
            }
            foreach (var err in errors)
            {
                logLines.Add(string.Format(Strings.Main_Log_ErrorLine, err));
            }
            ActionLog.AddSection(Strings.Main_Log_TakeoverToMaster, logLines);

            // Pre-fill or auto-create a Git commit for what was taken over.
            // Only the files that actually copied without error are included.
            var committed = takeable
                .Concat(deletable)
                .Where(r => !errors.Any(
                    err => err.StartsWith(r.RelativePath + ":")))
                .ToList();
            await HandleCommitAfterTakeover(committed);

            // Refresh the comparison so the taken-over files now show
            // as "identical".
            if (_tia.Snapshot.PlcName != null && Directory.Exists(_compareRightRoot))
            {
                RunCompare(_compareLeftRoot, _compareRightRoot);
            }
        }

        // Delete the previous kept temp export, if present.
        private void CleanupTempExport()
        {
            TryDeleteTempDir(_lastTempExport);
            _lastTempExport = null;

            // The incremental baseline lived in that folder - drop the cache so
            // the next compare starts with a clean full export.
            _exportModifiedCache = null;
            _exportCacheContext = null;
        }

        // Best-effort recursive delete of a temp export folder. Never throws;
        // leftovers are cleaned by TempCleaner / the OS eventually.
        private static void TryDeleteTempDir(string dir)
        {
            try
            {
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Non-fatal.
            }
        }

        // -------------------------------------------------------------------
        // Take selected files from MASTER into PROJECT (Schritt 2)
        // This WRITES into the live TIA project - with safety backup first.
        // -------------------------------------------------------------------
        private void BtnTakeToProject_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_ApplyToProject, BtnTakeToProjectCore, cancellable: true);
        }

        // Phases (audit F-18 Teil 2, Schritt 9): questions on the UI thread,
        // archive, plan, import and compile on the TIA thread. The PLC
        // part is one transaction: cancel or an unexpected
        // error rolls it back completely (prototype P2).
        private async Task BtnTakeToProjectCore(OperationContext op)
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }
            if (_tia.Snapshot.PlcName == null)
            {
                TxtStatus.Text = Strings.Main_Status_LoadFirstConnect;
                return;
            }

            // Safety: only import into the project when the current comparison
            // actually had the live project on the right side. After a
            // two-folder compare, importing would write into an unrelated open
            // project. The button is normally disabled then, but guard anyway.
            if (!_compareRightIsLiveProject)
            {
                ThemedMessageBox.Show(
                    Strings.Main_Msg_LastCompareTwoFolders,
                    Strings.Main_Msg_ToProjectBlockedTitle,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (_compareLeftRoot == null)
            {
                TxtStatus.Text = Strings.Main_Status_CompareFirst;
                return;
            }

            // Master is the LEFT root in "Projekt ↔ Master".
            // We take the master version of the selected files into the project.
            var selected = _compareResults.Where(r => r.IsSelected).ToList();
            if (selected.Count == 0)
            {
                TxtStatus.Text = Strings.Main_Status_NoFileSelected;
                return;
            }

            // Only files that exist in the master can be imported into project.
            var importable = selected
                .Where(r => r.Status == CompareStatus.Modified
                         || r.Status == CompareStatus.OnlyInLeft)
                .ToList();

            if (importable.Count == 0)
            {
                TxtStatus.Text = Strings.Main_Status_FilesNotInMaster;
                return;
            }

            // --- Confirmation: what gets overwritten, archive first? -------
            string configuredArchiveDir = ConfiguredArchiveDir();
            var confirm = new ImportConfirmWindow(
                importable.Select(r => r.RelativePath).ToList(),
                _settings.ArchiveBeforeImport,
                configuredArchiveDir)
            { Owner = this };

            if (confirm.ShowDialog() != true)
            {
                TxtStatus.Text = Strings.Main_Status_TakeoverCancelled;
                return;
            }

            // --- Archive first if ticked --------------------------------
            if (confirm.CreateArchive)
            {
                string backupDir = configuredArchiveDir
                    ?? PickFolder(Strings.Main_Pick_BackupFolder);
                if (backupDir == null)
                {
                    TxtStatus.Text = Strings.Main_Status_NoBackupFolder;
                    return;
                }

                try
                {
                    TxtStatus.Text = Strings.Main_Status_CreatingArchive;
                    string archivePath = await _tiaWorker.Run(
                        t => ProjectArchiver.Archive(_tia.CurrentProject(), backupDir));
                    TxtStatus.Text = string.Format(Strings.Main_Status_BackupCreated,
                        archivePath);
                }
                catch (Exception ex)
                {
                    TxtStatus.Text = string.Format(
                        Strings.Main_Status_BackupErrorTakeover, ex.Message);
                    return;
                }
            }

            // --- Plan + import (route, order, guards: ImportService) -----
            var masterFiles = importable
                .Select(r => MasterPathOf(r))
                .ToList();
            PlannedImport planned = await PlanImportWithGuardsAsync(masterFiles,
                OriginsFor(importable), Strings.Main_Title_TakeoverArrowProject);
            if (planned == null)
            {
                TxtStatus.Text = Strings.Main_Status_TakeoverCancelled;
                return;
            }
            ImportPlan plan = planned.Plan;

            var swImport = System.Diagnostics.Stopwatch.StartNew();
            ImportReport report = await ExecuteImportAsync(planned, op,
                Strings.Main_Title_TakeoverArrowProject);
            swImport.Stop();
            if (report == null)
            {
                return;   // not run; ExecuteImportAsync reported why
            }

            // --- Compile to surface any dependency problems --------------
            // Reading out the compiler messages is the slow part; the counts
            // come free. Honour the two "auslesen" settings (errors on by
            // default, warnings off) so the common case stays fast.
            // Not cancellable (the API has no cancel), outside the transaction.
            bool readErrors = _settings.ReadCompileErrors;
            bool readWarnings = _settings.ReadCompileWarnings;
            var swCompile = System.Diagnostics.Stopwatch.StartNew();
            CompileOutcome compile = await _tiaWorker.Run(t => CompileService.CompilePlc(_tia.Plc,
                readErrors, readWarnings));
            swCompile.Stop();
            string compileSummary = compile.Summary;
            string compileShort = compile.ShortSummary;

            // Log this import into the session log; compile messages grouped
            // by severity so warnings are legible there rather than in a popup.
            var importLog = new List<string>(report.Log);
            importLog.Add("");
            importLog.Add(string.Format(Strings.Main_Log_CompileLine, compileSummary));
            importLog.AddRange(CompileLogFormatter.Format(compile));

            // When a severity was present but not read out (by setting), say so
            // in the log, so the counts in the banner are never a dead end.
            if (compile.ErrorCount > 0 && !_settings.ReadCompileErrors)
            {
                importLog.Add(string.Format(Strings.Main_Log_ErrorsNotRead,
                    Strings.Main_Set_ReadErrors));
            }
            if (compile.WarningCount > 0 && !_settings.ReadCompileWarnings)
            {
                importLog.Add(string.Format(Strings.Main_Log_WarningsNotRead,
                    Strings.Main_Set_ReadWarnings));
            }

            // Timing: show where the wall-clock time goes. "Übersetzen" = the
            // compile call; "Auslesen" = walking the message tree over Openness
            // COM (the slow part, now skippable via the two "auslesen" settings).
            long compileMs = compile.CompileMillis;
            long collectMs = compile.CollectMillis;
            importLog.Add("");
            importLog.Add(Strings.Main_Log_Timing);
            importLog.Add(string.Format(Strings.Main_Log_TimeImport,
                swImport.ElapsedMilliseconds));
            importLog.Add(string.Format(Strings.Main_Log_TimeCompileTotal,
                swCompile.ElapsedMilliseconds));
            importLog.Add(string.Format(Strings.Main_Log_TimeTranslate,
                compileMs >= 0 ? compileMs + " ms" : "n/a"));
            importLog.Add(string.Format(Strings.Main_Log_TimeCollect,
                collectMs >= 0 ? collectMs + " ms" : "n/a",
                compile.Messages.Count));
            ActionLog.AddSection(Strings.Main_Log_TakeoverToProject, importLog);

            // Persistent audit trail (operator import into TIA).
            await LogGuiImportAsync(
                plan.Accepted.Select(i => MasterLayout.RelativePath(_gitRepoRoot, i.File)
                    ?? System.IO.Path.GetFileName(i.File)),
                report.TotalFailed, "plc", compile.Ok);

            // Audible "finished" cue: the import can run for minutes, so the
            // operator may have stepped away from the screen. Play before the
            // (modal) result window so the sound fires the moment work is done.
            PlayDoneSound(compile.ErrorCount > 0 || report.TotalFailed > 0);

            // Prominent, themed result: the two key signals up front, compile
            // warnings moved to the log. "Protokoll öffnen" jumps there.
            var view = ImportResultBuilder.Build(
                report, plan.Refusals.Count(), compile);
            var resultWin = new ResultWindow(view) { Owner = this };
            resultWin.ShowDialog();
            if (resultWin.OpenLogRequested)
            {
                ShowLogWindow();
            }

            TxtStatus.Text = string.Format(Strings.Main_Status_TakeoverToProjectDone,
                report.TotalImported, report.TotalFailed,
                plan.Refusals.Count(), compileShort);
        }

        // Plays a short "finished" cue so an operator who stepped away during a
        // long import hears that it is done. A softer note on success, the
        // exclamation note when something needs attention. Never throws - no
        // audio device or muted sound must not break the import.
        private static void PlayDoneSound(bool hadProblems)
        {
            try
            {
                if (hadProblems)
                    System.Media.SystemSounds.Exclamation.Play();
                else
                    System.Media.SystemSounds.Asterisk.Play();
            }
            catch
            {
                // No sound device / disabled: silently ignore.
            }
        }

        // Master-side path of a compare row (left root = master).
        private string MasterPathOf(CompareResult r)
        {
            return r.LeftFullPath ?? Path.Combine(_compareLeftRoot, r.RelativePath);
        }

        // Write one operator entry into the persistent import audit log. Logs
        // into the real master repo (_gitRepoRoot), never a temp stage dir;
        // project/PLC names are read on the Openness (STA) worker. Best effort:
        // a missing repo or a write error never breaks the finished import.
        private async Task LogGuiImportAsync(IEnumerable<string> masterRelativeFiles,
            int failed, string compileMode, bool compileOk)
        {
            if (_gitRepoRoot == null)
            {
                ActionLog.AddLine("import-log: kein Git-Repo gewählt – Import nicht protokolliert");
                return;
            }
            string[] names = await _tiaWorker.Run(t => new[]
            {
                _tia.CurrentProject() != null ? _tia.CurrentProject().Name : null,
                _tia.Plc != null ? _tia.Plc.Name : null
            });
            string actorName;
            string actor = ImportAuditLog.ResolveActor(null, out actorName);   // operator + Windows user
            var entry = new ImportAuditEntry
            {
                Ts = DateTimeOffset.Now,
                Actor = actor,
                ActorName = actorName,
                Origin = "Bediener (GUI)",
                Project = names[0],
                Plc = names[1],
                Files = masterRelativeFiles.ToList(),
                Failed = failed,
                Compile = compileMode,
                CompileOk = compileOk,
                ToolVersion = AppVersion.Current
            };
            ImportAuditLog.FillGitState(_gitRepoRoot, entry);
            ImportAuditLog.Append(_gitRepoRoot, entry);
        }

        // An SD pair is imported via its .s7dcl; map a .s7res path to it.
        private static string SdEntryPath(string file)
        {
            return file.EndsWith(".s7res", StringComparison.OrdinalIgnoreCase)
                ? Path.ChangeExtension(file, ".s7dcl") : file;
        }

        // Change origin per master file, for the import origin guard.
        private Dictionary<string, ChangeOrigin> OriginsFor(
            IEnumerable<CompareResult> rows)
        {
            var map = new Dictionary<string, ChangeOrigin>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
            {
                string f = MasterPathOf(r);
                map[f] = r.Origin;
                // A .s7res row is imported via its .s7dcl: carry the origin.
                if (f.EndsWith(".s7res", StringComparison.OrdinalIgnoreCase))
                {
                    string dcl = Path.ChangeExtension(f, ".s7dcl");
                    ChangeOrigin existing;
                    if (!map.TryGetValue(dcl, out existing)
                        || existing == ChangeOrigin.None
                        || existing == ChangeOrigin.Master)
                    {
                        map[dcl] = r.Origin;
                    }
                }
            }
            return map;
        }

        // A planned import: the service (bound to the TIA objects, used only
        // on the TIA thread) and its plan (plain data).
        private sealed class PlannedImport
        {
            public ImportService Service;
            public ImportPlan Plan;
        }

        // Plan an import with the guards and settle the overridable refusals
        // with the user. Hard refusals (F-blocks, instance DBs, deny list,
        // know-how) are never imported; they are listed in the result.
        // Returns null if the user cancels or nothing is left to import.
        // Planning reads TIA (existing blocks): TIA thread; questions: here.
        private async Task<PlannedImport> PlanImportWithGuardsAsync(List<string> files,
            Dictionary<string, ChangeOrigin> origins, string title)
        {
            EnsureDepGraph();
            var guards = new ImportGuardOptions
            {
                DenyList = _settings.ImportDenyList
                    ?? ImportGuardOptions.DefaultDenyList()
            };
            string masterRoot = _compareLeftRoot;
            SymbolIndex index = _masterSymbolIndex;
            DependencyGraph graph = _masterDepGraph;
            var planned = await _tiaWorker.Run(t =>
            {
                var s = new ImportService(_tia.Plc, _tia.CurrentProject(), masterRoot,
                    guards, index, graph);
                return new PlannedImport { Service = s, Plan = s.Plan(files, origins) };
            });
            ImportService service = planned.Service;
            ImportPlan plan = planned.Plan;

            var forceable = plan.Refusals.Where(i => i.CanForce).ToList();
            if (forceable.Count > 0)
            {
                var sb = new StringBuilder();
                sb.AppendLine(Strings.Main_Msg_ForceHeader);
                sb.AppendLine();
                foreach (var i in forceable)
                {
                    sb.AppendLine("   " + Path.GetFileName(i.File) + "  - "
                        + i.Reason);
                }
                sb.AppendLine();
                sb.AppendLine(Strings.Main_Msg_ForceYes);
                sb.AppendLine(Strings.Main_Msg_ForceNo);
                sb.AppendLine(Strings.Main_Msg_ChoiceCancel);
                var answer = ThemedMessageBox.Show(sb.ToString(), title,
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
                if (answer == MessageBoxResult.Cancel) return null;
                if (answer == MessageBoxResult.Yes)
                {
                    guards.ForceOrigin = true;
                    plan = await _tiaWorker.Run(t => service.Plan(files, origins));
                }
            }

            if (!plan.Accepted.Any())
            {
                var sb = new StringBuilder();
                sb.AppendLine(Strings.Main_Msg_AllRefused);
                sb.AppendLine();
                foreach (var i in plan.Refusals)
                {
                    sb.AppendLine("   " + Path.GetFileName(i.File) + "  - "
                        + i.Reason);
                }
                ThemedMessageBox.Show(sb.ToString(), title, MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return null;
            }
            return new PlannedImport { Service = service, Plan = plan };
        }

        // Runs a planned import on the TIA thread. Before writing: still the
        // project the plan (and the questions) were about. The PLC part runs
        // in one TIA transaction (ImportService, portal given).
        // Returns null when nothing was imported for a reason shown here
        // (other project, lock busy, cancelled before start, rolled back).
        private async Task<ImportReport> ExecuteImportAsync(PlannedImport planned,
            OperationContext op, string title)
        {
            string projectFile = _tia.Snapshot.ProjectFile;
            ImportReport report;
            _suppressWatcher = true;
            try
            {
                report = await _tiaWorker.Run(t =>
                {
                    if (!TiaSession.SameProjectFile(
                            TiaConnection.PathOf(_tia.CurrentProject()), projectFile))
                    {
                        return null;
                    }
                    return planned.Service.Execute(planned.Plan,
                        op != null ? t : CancellationToken.None,
                        op != null ? op.Progress : null,
                        _tia.Portal);
                }, op != null ? op.Token : CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                // Cancelled while queued: nothing was written.
                TxtStatus.Text = Strings.Main_Status_ImportCancelledNothing;
                ActionLog.AddLine(Strings.Main_Status_ImportCancelledNothing);
                return null;
            }
            finally
            {
                ReleaseWatcherDelayed();
            }

            if (report == null)
            {
                TxtStatus.Text = Strings.Main_Status_ProjectChangedBeforeImport;
                ActionLog.AddLine(Strings.Main_Status_ProjectChangedBeforeImport);
                return null;
            }
            if (report.LockBusy)
            {
                ThemedMessageBox.Show(string.Join("\n", report.Log), title,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtStatus.Text = Strings.Main_Status_TakeoverCancelledLocked;
                return null;
            }
            if (report.RolledBack)
            {
                // Project as before: no compile, no result window.
                ActionLog.AddSection(title, report.Log);
                string line = report.RollbackLine();
                TxtStatus.Text = line;
                PlayDoneSound(true);
                ThemedMessageBox.Show(line, title, MessageBoxButton.OK,
                    report.RollbackError == null
                        ? MessageBoxImage.Information : MessageBoxImage.Warning);
                return null;
            }
            return report;
        }

        // Errors and warnings of a compile as text lines, capped.
        private static List<string> CompileMessageLines(CompileOutcome compile,
            int max)
        {
            var lines = new List<string>();
            var relevant = compile.Messages
                .Where(m => m.State == "Error" || m.State == "Warning")
                .OrderBy(m => m.State == "Error" ? 0 : 1)
                .ToList();
            foreach (var m in relevant.Take(max))
            {
                lines.Add((m.State == "Error" ? Strings.Main_Compile_ErrorPrefix
                    : Strings.Main_Compile_WarningPrefix)
                    + m.Path + " -> " + m.Description);
            }
            if (relevant.Count > max)
            {
                lines.Add(string.Format(Strings.Main_Compile_MoreMessages,
                    relevant.Count - max));
            }
            return lines;
        }

        // Shared "write DB_VersionInfo + compile" step (VersionStampService)
        // used by the manual menu entry and the after-commit stamp. Throws on
        // failure; each caller decides how to report it (menu: status,
        // commit: note).
        // Write + compile on the TIA thread (audit F-18 Teil 2, Schritt 9);
        // not cancellable (one write, then the compile).
        private async Task<VersionStampResult> WriteVersionDbAndCompileAsync(
            string hash, string branch)
        {
            VersionStampResult r = await _tiaWorker.Run(
                t => VersionStampService.WriteAndCompile(_tia.Plc, hash, branch));
            LogCompileMessages(r.Compile);
            return r;
        }

        // Called right after a commit made by the tool. Returns text to
        // append to the Git output (starts with a newline), or "" when
        // nothing needs saying. A stamp problem is reported as its own line
        // and never as a failed commit: the commit itself already succeeded.
        private async Task<string> StampVersionDbAfterCommit(GitService git,
            string headBefore)
        {
            if (!_settings.WriteVersionDbAfterCommit) return "";

            string headAfter;
            try
            {
                headAfter = git.GetHeadHashOrEmpty();
            }
            catch
            {
                return "";
            }

            // The machine registry knows the master of the open project. If
            // the tool cannot tell (project not registered), the stamp runs
            // like the manual button.
            string registeredMaster = null;
            if (_tia.Snapshot.PlcName != null)
            {
                try
                {
                    string projectFile = _tia.Snapshot.ProjectFile;
                    MachineEntry entry = (projectFile != null)
                        ? _machines.FindByProjectFile(
                            Path.GetFileName(projectFile))
                        : null;
                    registeredMaster = entry != null ? entry.MasterRootPath : null;
                }
                catch
                {
                    // Registry lookup is only a safety check; fall through.
                }
            }

            string nl = Environment.NewLine + Environment.NewLine;
            switch (VersionStampService.Decide(headBefore, headAfter,
                _tia.Snapshot.PlcName != null, registeredMaster, _gitRepoRoot))
            {
                case VersionStampDecision.NoNewCommit:
                    return "";  // no new commit -> nothing to stamp
                case VersionStampDecision.NoProject:
                    return nl + Strings.Main_Ver_NoProject;
                case VersionStampDecision.OtherMaster:
                    return nl + string.Format(Strings.Main_Ver_OtherMaster,
                        registeredMaster);
            }

            // Our own Openness write + compile makes TIA touch the project
            // file; mute the save watcher like the export/compare paths do,
            // so this does not trigger an automatic re-export. Only release
            // it again if WE muted it.
            bool mutedByUs = !_suppressWatcher;
            _suppressWatcher = true;
            try
            {
                string hash = git.GetCurrentCommitShortHash();
                string branch = git.GetCurrentBranch();

                TxtStatus.Text = Strings.Main_Status_WritingVersionDb;
                VersionStampResult stamp = await WriteVersionDbAndCompileAsync(hash, branch);
                string info = stamp.Info;
                string compile = stamp.Compile.Summary;
                int errs = stamp.Compile.ErrorCount;

                ActionLog.AddSection(Strings.Main_Log_VersionDbAfterCommit,
                    new[] { info, string.Format(Strings.Main_Log_CompileLine, compile) });
                TxtStatus.Text = info + "  |  " + compile;

                string result = nl + info + Environment.NewLine
                    + string.Format(Strings.Main_Log_CompileLine, compile);
                if (errs > 0)
                {
                    result += Environment.NewLine
                        + Strings.Main_Ver_WarnCompileErrors;
                }
                result += Environment.NewLine + Strings.Main_Ver_NoteDownload;
                return result;
            }
            catch (Exception ex)
            {
                ActionLog.AddSection(Strings.Main_Log_VersionDbFailedAfterCommit,
                    new[] { ex.Message });
                TxtStatus.Text = string.Format(Strings.Main_Status_VersionDbFailed,
                    ex.Message);
                return nl + string.Format(Strings.Main_Ver_CommitOkDbFailed,
                    ex.Message);
            }
            finally
            {
                if (mutedByUs)
                {
                    ReleaseWatcherDelayed();
                }
            }
        }

        // Manually write DB_VersionInfo with the current master HEAD hash
        // into the connected project (outside of a full deployment).
        private void BtnWriteVersionDb_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_VersionDb, op => BtnWriteVersionDbCore());
        }

        private async Task BtnWriteVersionDbCore()
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }
            if (_tia.Snapshot.PlcName == null)
            {
                TxtStatus.Text = Strings.Main_Status_LoadFirstConnect;
                return;
            }
            if (_gitRepoRoot == null)
            {
                ThemedMessageBox.Show(
                    Strings.Main_Msg_NoGitRepoVersionDb,
                    Strings.Main_Msg_VersionDbTitle, MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            string hash, branch;
            try
            {
                var git = new GitService(_gitRepoRoot);
                hash = git.GetCurrentCommitShortHash();
                branch = git.GetCurrentBranch();
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_HashFailed,
                    ex.Message);
                return;
            }
            if (hash.Length == 0)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_HashFailed,
                    Strings.Git_NoCommitYet);
                return;
            }

            var confirm = ThemedMessageBox.Show(
                string.Format(Strings.Main_Msg_VersionDbConfirm,
                    VersionInfoDb.BlockName, hash, branch),
                Strings.Main_Msg_VersionDbWriteTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                TxtStatus.Text = Strings.Main_Status_WritingVersionDb;
                _suppressWatcher = true;
                VersionStampResult stamp;
                try
                {
                    stamp = await WriteVersionDbAndCompileAsync(hash, branch);
                }
                finally
                {
                    ReleaseWatcherDelayed();
                }
                string info = stamp.Info;
                string compile = stamp.Compile.Summary;

                ActionLog.AddSection(Strings.Main_Log_VersionDbManual,
                    new[] { info, string.Format(Strings.Main_Log_CompileLine, compile) });

                TxtStatus.Text = info + "  |  " + compile;
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_VersionDbFailed,
                    ex.Message);
                ActionLog.AddSection(Strings.Main_Log_VersionDbFailed,
                    new[] { ex.Message });
            }
        }

        // Called by the DiffWindow: import a merged block (selected hunks
        // applied to the project version) back into the live TIA project.
        // Same safety flow as the file-wise import: backup ? + import + compile.
        // The DiffWindow is not modal: it may call while another TIA action
        // shows a dialog. Refused then, with a dialog in front of the diff
        // window; false tells the DiffWindow that nothing was imported.
        // Since Schritt 9 asynchronous: the DiffWindow awaits it. An error the
        // flow does not handle itself is reported like any TIA action.
        public async Task<bool> ImportMergedBlockAsync(string relativePath, string ext,
            string mergedText, int hunkCount,
            string sidecarSourcePath = null)
        {
            bool accepted;
            try
            {
                accepted = await _ops.TryRunAsync(Strings.Op_MergeImport, true,
                    op => ImportMergedBlockCore(op, relativePath, ext, mergedText,
                        hunkCount, sidecarSourcePath));
            }
            catch (Exception ex)
            {
                string text = string.Format(Strings.Op_Failed, Strings.Op_MergeImport, ex.Message);
                TxtStatus.Text = text;
                ActionLog.AddSection(text, new[] { ex.ToString() });
                return true;
            }
            if (accepted) return true;
            ThemedMessageBox.Show(string.Format(Strings.Op_Busy, _ops.CurrentName),
                Strings.Op_MergeImport, MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        private async Task ImportMergedBlockCore(OperationContext op, string relativePath,
            string ext, string mergedText, int hunkCount, string sidecarSourcePath)
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }

            // hunkCount < 0 signals a WHOLE-FILE take-over (not a hunk merge);
            // the dialog and log wording adapt accordingly. The safety flow
            // (backup option + import + compile) is identical either way.
            bool wholeFile = hunkCount < 0;
            string actionLabel = wholeFile
                ? Strings.Main_Action_WholeFile
                : Strings.Main_Action_Hunk;

            // Stage the merged text in the master folder layout and import it
            // through ImportService, like the file-wise take-over and the CLI:
            // same guards, same routing, same OpennessWriteLock. This used to
            // call BlockImporter directly on <temp>\<file name>, which lost the
            // block's group (the block landed in the PLC root or clashed with
            // the existing one), skipped the write lock, and ran the guards
            // only when a master compare was loaded.
            string stageRoot = null;
            try
            {
                string staged = ImportService.StageMergedFile(relativePath,
                    mergedText, sidecarSourcePath, out stageRoot);

                var guards = new ImportGuardOptions
                {
                    DenyList = _settings.ImportDenyList
                        ?? ImportGuardOptions.DefaultDenyList()
                };
                string planRoot = stageRoot;
                PlannedImport planned = await _tiaWorker.Run(t =>
                {
                    var s = new ImportService(_tia.Plc, _tia.CurrentProject(), planRoot, guards);
                    return new PlannedImport { Service = s, Plan = s.Plan(new[] { staged }) };
                });
                ImportPlan plan = planned.Plan;

                // Hard guards (F-blocks, instance DBs, deny list, know-how),
                // checked on the merged content that is actually imported.
                var hard = plan.Refusals.FirstOrDefault(i => !i.CanForce);
                if (hard != null)
                {
                    ThemedMessageBox.Show(Path.GetFileName(hard.File) + "\n\n"
                        + hard.Reason,
                        string.Format(Strings.Main_Msg_ActionBlocked, actionLabel),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    TxtStatus.Text = string.Format(Strings.Main_Status_TakeoverBlocked,
                        hard.Reason);
                    return;
                }

                // Confirmation with archive option (same as file-wise import).
                string headline = wholeFile
                    ? Strings.ImportConfirm_MergeWholeHeadline
                    : hunkCount == 1
                        ? Strings.ImportConfirm_MergeHunksHeadlineOne
                        : string.Format(Strings.ImportConfirm_MergeHunksHeadlineMany, hunkCount);
                string risk = wholeFile
                    ? Strings.Main_Msg_MergeRiskWhole
                    : Strings.Main_Msg_MergeRiskHunks;

                string configuredArchiveDir = ConfiguredArchiveDir();
                var confirm = new ImportConfirmWindow(headline, risk,
                    new[] { relativePath }, _settings.ArchiveBeforeImport,
                    configuredArchiveDir)
                { Owner = this, Title = actionLabel };

                if (confirm.ShowDialog() != true)
                {
                    TxtStatus.Text = Strings.Main_Status_TakeoverCancelled;
                    return;
                }

                if (confirm.CreateArchive)
                {
                    string backupDir = configuredArchiveDir
                        ?? PickFolder(Strings.Main_Pick_BackupFolder);
                    if (backupDir == null)
                    {
                        TxtStatus.Text = Strings.Main_Status_NoBackupFolder;
                        return;
                    }
                    try
                    {
                        string archivePath = await _tiaWorker.Run(
                            t => ProjectArchiver.Archive(_tia.CurrentProject(), backupDir));
                        TxtStatus.Text = string.Format(Strings.Main_Status_BackupCreated,
                            archivePath);
                    }
                    catch (Exception ex)
                    {
                        TxtStatus.Text = string.Format(
                            Strings.Main_Status_BackupErrorAborted, ex.Message);
                        return;
                    }
                }

                ImportReport report = await ExecuteImportAsync(planned, op, actionLabel);
                if (report == null)
                {
                    return;   // not run / rolled back; reported there
                }

                // Compile to surface any problems (TIA thread, not cancellable).
                CompileOutcome compiled = await _tiaWorker.Run(t => CompileService.CompilePlc(_tia.Plc));
                LogCompileMessages(compiled);
                string compileSummary = compiled.Summary;

                // Persistent audit trail (operator merge/whole-file import).
                await LogGuiImportAsync(new[] { relativePath }, report.TotalFailed, "plc", compiled.Ok);

                var importLog = new List<string>(report.Log);
                importLog.Add(string.Format(Strings.Main_Log_CompileLine, compileSummary));
                ActionLog.AddSection(actionLabel + ": "
                    + relativePath, importLog);

                ThemedMessageBox.Show(
                    string.Format(Strings.Main_Msg_MergeResult,
                        report.TotalImported, report.TotalFailed,
                        compileSummary),
                    string.Format(Strings.Main_Msg_ResultTitle, actionLabel),
                    MessageBoxButton.OK, MessageBoxImage.Information);

                TxtStatus.Text = string.Format(Strings.Main_Status_ActionDone,
                    actionLabel, compileSummary);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_TakeoverError,
                    ex.Message);
            }
            finally
            {
                StagedFile.TryDeleteDir(stageRoot);
            }
        }

        private static void LogCompileMessages(CompileOutcome outcome)
        {
            if (outcome.ErrorCount > 0 || outcome.WarningCount > 0)
            {
                ActionLog.AddSection(Strings.Main_Log_CompileMessages,
                    CompileMessageLines(outcome, int.MaxValue));
            }
        }

        // ===================================================================
        // Git
        // ===================================================================
        private string _gitRepoRoot;

        private readonly ObservableCollection<GitCommit> _history
            = new ObservableCollection<GitCommit>();

        // Persistent settings (remembers the backup path).
        private AppSettings _settings = AppSettings.Load();

        // Machine registry: stable identity per machine (ID, name, branch,
        // archive path). Replaces the filename-keyed dictionaries as the
        // source of truth; migrated automatically from them on first run.
        private MachineRegistry _machines;

        private void BtnGitPickRepo_Click(object sender, RoutedEventArgs e)
        {
            string folder = PickFolder(Strings.Main_Pick_GitRepo);
            if (folder == null) return;

            ApplyGitRepo(folder);
        }

        // Point the whole Git tab at the given folder (repo root). Extracted
        // so the tab can also FOLLOW the resolved master automatically when
        // switching between different machines' projects.
        private void ApplyGitRepo(string folder)
        {
            _gitRepoRoot = folder;
            LstHistory.ItemsSource = _history;

            var git = new GitService(_gitRepoRoot);
            bool isRepo = git.IsRepository();

            TxtGitOutput.Text = string.Format(Strings.Main_Git_Folder, _gitRepoRoot)
                + Environment.NewLine
                + (isRepo ? Strings.Main_Git_IsRepo
                          : Strings.Main_Git_NotRepo);

            BtnGitInit.IsEnabled = !isRepo;
            BtnGitStatus.IsEnabled = isRepo;
            BtnPendingChanges.IsEnabled = isRepo;
            BtnGitCommit.IsEnabled = isRepo;
            BtnGitRefreshHistory.IsEnabled = isRepo;

            // Backup is only meaningful once we have a real repo.
            BtnBackupSetup.IsEnabled = isRepo;
            BtnBackupNow.IsEnabled = isRepo
                && !string.IsNullOrEmpty(_settings.BackupRemotePath);

            // Branch UI becomes available with a real repo.
            CmbBranches.IsEnabled = isRepo;
            BtnBranchNew.IsEnabled = isRepo;
            BtnBranchMerge.IsEnabled = isRepo;
            BtnAssignBranch.IsEnabled = isRepo;
            BtnBranchArchivePath.IsEnabled = isRepo;

            _gitIsRepo = isRepo;
            if (isRepo)
            {
                LoadHistory();
                LoadBranches();
            }
            else
            {
                // A folder without a repo has no history: don't keep showing
                // the previous repo's commits.
                _history.Clear();
                UpdateHistoryEmptyState();
            }
            UpdatePill();
        }

        // If the Git tab is not already pointing at the given master folder,
        // move it there. Called whenever a master is resolved, so switching
        // between unrelated machines automatically brings history, branches
        // and the branch<->project check along - no manual re-pick needed.
        private void FollowGitRepoToMaster(string masterRoot)
        {
            if (string.IsNullOrWhiteSpace(masterRoot)
                || !Directory.Exists(masterRoot))
            {
                return;
            }
            if (_gitRepoRoot != null && string.Equals(
                _gitRepoRoot.TrimEnd('\\'), masterRoot.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            {
                return;  // already there
            }

            ApplyGitRepo(masterRoot);
        }

        // Fill the branch dropdown and select the current branch. Also runs
        // the project<->branch consistency check.
        private bool _suppressBranchEvent = false;
        private void LoadBranches()
        {
            if (_gitRepoRoot == null) return;
            try
            {
                var git = new GitService(_gitRepoRoot);
                var branches = git.GetBranches();
                string current = git.GetCurrentBranch();

                _suppressBranchEvent = true;
                CmbBranches.ItemsSource = branches;
                CmbBranches.SelectedItem = current;
                _suppressBranchEvent = false;

                UpdateMergeButtonLabel(current);
                CheckBranchMatchesProject(current);
            }
            catch (Exception ex)
            {
                TxtGitOutput.Text = string.Format(Strings.Main_Git_BranchInfoError,
                    ex.Message);
            }
        }

        // Adjust the merge button's label so it always says what it will
        // actually do: on main it merges a chosen machine branch INTO main;
        // on a machine branch it merges main INTO that branch.
        private void UpdateMergeButtonLabel(string currentBranch)
        {
            bool onMain = string.Equals(currentBranch, "main",
                StringComparison.OrdinalIgnoreCase)
                || string.Equals(currentBranch, "master",
                StringComparison.OrdinalIgnoreCase);

            BtnBranchMerge.Header = onMain
                ? Strings.Main_MergeIntoMain
                : Strings.Main_BranchMerge;
            BtnBranchMerge.ToolTip = onMain
                ? Strings.Main_MergeIntoMainTip
                : Strings.Main_BranchMergeTip;
        }

        // Warn (do NOT auto-switch) if the checked-out branch does not match
        // the branch mapped to the currently open TIA project. This is the
        // safety net for per-machine branching.
        private void CheckBranchMatchesProject(string currentBranch)
        {
            try { CheckBranchMatchesProjectCore(currentBranch); }
            finally { UpdatePill(); }
        }

        private void CheckBranchMatchesProjectCore(string currentBranch)
        {
            TxtBranchWarn.Text = "";

            string projectFile = _tia.Snapshot.ProjectFile;
            if (projectFile == null) return;  // no project open yet

            string projName = System.IO.Path.GetFileName(projectFile);

            // Registry is the source of truth (stable per-machine entry).
            MachineEntry entry = _machines.FindByProjectFile(projName);

            if (entry == null || string.IsNullOrWhiteSpace(entry.Branch))
            {
                // Unknown project (or known but without a branch yet): offer
                // to remember the current mapping.
                var ask = ThemedMessageBox.Show(
                    string.Format(Strings.Main_Msg_ProjectNoBranch,
                        projName, currentBranch),
                    Strings.Main_Msg_AssignTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ask == MessageBoxResult.Yes)
                {
                    if (entry == null)
                    {
                        entry = _machines.GetOrCreateForProject(projName);
                    }
                    entry.Branch = currentBranch;
                    _machines.Save();
                    TxtBranchWarn.Text = "";
                }
                return;
            }

            if (!string.Equals(entry.Branch, currentBranch,
                StringComparison.OrdinalIgnoreCase))
            {
                TxtBranchWarn.Text = string.Format(Strings.Main_Warn_BranchMismatch,
                    projName, entry.Branch, currentBranch);
            }
        }

        // Re-assign the open project to the CURRENTLY active branch. This is
        // the correction path when the stored mapping is wrong or the machine
        // deliberately moved to a different branch. Shows old -> new before
        // changing anything.
        private void BtnAssignBranch_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null) return;

            string projectFile = _tia.Snapshot.ProjectFile;
            if (projectFile == null)
            {
                ThemedMessageBox.Show(
                    Strings.Main_Msg_NoProjectAssign,
                    Strings.Main_Msg_ChangeAssignTitle, MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            string projName = System.IO.Path.GetFileName(projectFile);
            string currentBranch;
            try
            {
                currentBranch = new GitService(_gitRepoRoot)
                    .GetCurrentBranch();
            }
            catch (Exception ex)
            {
                TxtGitOutput.Text = string.Format(Strings.Main_Git_BranchUnknown,
                    ex.Message);
                return;
            }

            MachineEntry entry = _machines.FindByProjectFile(projName);
            string oldBranch = (entry != null
                && !string.IsNullOrWhiteSpace(entry.Branch))
                ? entry.Branch : Strings.Main_NoneF;

            var confirm = ThemedMessageBox.Show(
                string.Format(Strings.Main_Msg_AssignConfirm, projName,
                    currentBranch, oldBranch),
                Strings.Main_Msg_ChangeAssignTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            if (entry == null)
            {
                entry = _machines.GetOrCreateForProject(projName);
            }
            entry.Branch = currentBranch;
            _machines.Save();

            ActionLog.AddSection(Strings.Main_Log_AssignChanged,
                new[] { projName + ": " + oldBranch + " -> " + currentBranch });

            // Re-run the check so the red warning disappears immediately.
            CheckBranchMatchesProject(currentBranch);
            TxtStatus.Text = string.Format(Strings.Main_Status_AssignSaved,
                projName, currentBranch);
        }

        // Current Git branch, or null if no repo is selected / readable.
        private string TryGetCurrentBranch()
        {
            if (_gitRepoRoot == null) return null;
            try
            {
                string b = new GitService(_gitRepoRoot).GetCurrentBranch();
                return string.IsNullOrWhiteSpace(b) ? null : b;
            }
            catch
            {
                return null;
            }
        }

        // Define the fixed .zap archive folder for the CURRENT branch.
        private void BtnBranchArchivePath_Click(object sender,
            RoutedEventArgs e)
        {
            string branch = TryGetCurrentBranch();
            if (branch == null)
            {
                TxtGitOutput.Text = Strings.Main_Git_NoBranchFound;
                return;
            }

            string oldPath;
            _settings.BranchArchivePathMap.TryGetValue(branch, out oldPath);

            string chosen = PickFolder(
                string.Format(Strings.Main_Pick_BranchArchive, branch));
            if (chosen == null) return;

            _settings.BranchArchivePathMap[branch] = chosen;
            _settings.Save();

            ActionLog.AddSection(Strings.Main_Log_BranchArchiveSet,
                new[]
                {
                    branch + ": "
                    + (string.IsNullOrEmpty(oldPath) ? Strings.Main_NoneM : oldPath)
                    + " -> " + chosen
                });

            TxtStatus.Text = string.Format(Strings.Main_Status_BranchArchiveSaved,
                branch, chosen);
        }

        private void BtnGitInit_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null) return;
            var git = new GitService(_gitRepoRoot);

            TxtGitOutput.Text = git.InitRepository();
            if (!git.LastSucceeded) return;

            // After init, the other actions become available.
            BtnGitInit.IsEnabled = false;
            BtnGitStatus.IsEnabled = true;
            BtnPendingChanges.IsEnabled = true;
            BtnGitCommit.IsEnabled = true;
            BtnGitRefreshHistory.IsEnabled = true;
            BtnBackupSetup.IsEnabled = true;
            _gitIsRepo = true;
            UpdateHistoryEmptyState();
        }

        private void BtnGitStatus_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null) return;
            var git = new GitService(_gitRepoRoot);

            string status = git.GetStatus();
            TxtGitOutput.Text = string.IsNullOrWhiteSpace(status)
                ? Strings.Main_Git_NoChanges
                : status;
        }

        // Oeffnet einen Review-Screen fuer alle Dateien, die beim naechsten
        // Commit erfasst werden (staged + unstaged + untracked). Reine Ansicht.
        private void BtnPendingChanges_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null) return;

            var w = new PendingChangesWindow(_gitRepoRoot) { Owner = this };
            w.ShowDialog();
        }

        private void BtnGitCommit_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Commit, op => BtnGitCommitCore());
        }

        private async Task BtnGitCommitCore()
        {
            if (_gitRepoRoot == null) return;

            string msg = TxtCommitMessage.Text;
            if (string.IsNullOrWhiteSpace(msg))
            {
                TxtGitOutput.Text = Strings.Main_Git_EnterCommitMessage;
                return;
            }

            var git = new GitService(_gitRepoRoot);
            string headBefore = git.GetHeadHashOrEmpty();
            string commitOutput = git.Commit(msg);
            TxtGitOutput.Text = commitOutput
                + await StampVersionDbAfterCommit(git, headBefore);

            // Failed commit: keep the message so the user can retry.
            if (git.LastSucceeded) TxtCommitMessage.Clear();
            LoadHistory();
        }

        private void BtnGitRefreshHistory_Click(object sender, RoutedEventArgs e)
        {
            LoadHistory();
        }

        // Double-click a commit -> open the commit detail window (files +
        // diff + restore options).
        private void LstHistory_MouseDoubleClick(object sender,
            RoutedEventArgs e)
        {
            var commit = LstHistory.SelectedItem as GitCommit;
            if (commit == null) return;
            if (_gitRepoRoot == null)
            {
                TxtGitOutput.Text = Strings.Main_Git_NoRepoSelected;
                return;
            }

            var win = new CommitWindow(_gitRepoRoot, commit, this);
            win.Owner = this;
            win.Show();
        }

        // Switch branch when the user picks another one. Guards against a
        // dirty working tree (uncommitted changes), because switching would
        // otherwise fail or risk changes.
        private void CmbBranches_SelectionChanged(object sender,
            SelectionChangedEventArgs e)
        {
            if (_suppressBranchEvent) return;
            if (_gitRepoRoot == null) return;

            string target = CmbBranches.SelectedItem as string;
            if (target == null) return;

            var git = new GitService(_gitRepoRoot);
            string current;
            bool dirty;
            try
            {
                current = git.GetCurrentBranch();
                if (string.Equals(target, current,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return;  // already on it
                }
                dirty = git.HasUncommittedChanges();
            }
            catch (GitException ex)
            {
                TxtGitOutput.Text = string.Format(Strings.Main_Git_BranchSwitch, target)
                    + Environment.NewLine + ex.Message;
                LoadBranches();  // back to what git really has checked out
                return;
            }

            // Dirty tree? Warn and revert the selection.
            if (dirty)
            {
                ThemedMessageBox.Show(
                    Strings.Main_Msg_UncommittedMaster,
                    Strings.Main_Msg_SwitchImpossible,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                _suppressBranchEvent = true;
                CmbBranches.SelectedItem = current;
                _suppressBranchEvent = false;
                return;
            }

            string output = git.CheckoutBranch(target);
            TxtGitOutput.Text = string.Format(Strings.Main_Git_BranchSwitch, target)
                + Environment.NewLine + output;

            if (!git.LastSucceeded)
            {
                // Refused (e.g. files in the way): still on 'current'.
                ActionLog.AddSection(string.Format(Strings.Main_Log_BranchSwitchFailed, target),
                    new[] { output });
                _suppressBranchEvent = true;
                CmbBranches.SelectedItem = current;
                _suppressBranchEvent = false;
                return;
            }

            ActionLog.AddSection(string.Format(Strings.Main_Log_BranchSwitched, target),
                new[] { output });

            LoadHistory();
            UpdateMergeButtonLabel(target);
            CheckBranchMatchesProject(target);
        }

        private void BtnBranchNew_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null) return;

            string name = PromptText(
                Strings.Main_Prompt_NewBranchName,
                Strings.Main_Prompt_NewBranchTitle);
            if (string.IsNullOrWhiteSpace(name)) return;

            // Normalize: git branch names shouldn't have spaces.
            name = name.Trim().Replace(' ', '-');

            var git = new GitService(_gitRepoRoot);
            bool dirty;
            try
            {
                dirty = git.HasUncommittedChanges();
            }
            catch (GitException ex)
            {
                TxtGitOutput.Text = string.Format(Strings.Main_Git_NewBranch, name)
                    + Environment.NewLine + ex.Message;
                return;
            }
            if (dirty)
            {
                ThemedMessageBox.Show(
                    Strings.Main_Msg_UncommittedNewBranch,
                    Strings.Main_Msg_NotPossible,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string output = git.CreateBranch(name);
            TxtGitOutput.Text = string.Format(Strings.Main_Git_NewBranch, name)
                + Environment.NewLine + output;
            ActionLog.AddSection(string.Format(Strings.Main_Log_NewBranch, name),
                new[] { output });

            LoadBranches();
        }

        // Merges branches for the per-machine workflow. Direction depends on
        // where you currently are:
        //   - On an "anlage-x" branch: brings shared fixes FROM main INTO
        //     the machine (main -> anlage-x). This is the common case.
        //   - On "main": lets you pick a machine branch and bring ITS changes
        //     INTO main (anlage-x -> main) - for when a fix made on one
        //     machine should become part of the shared baseline.
        private void BtnBranchMerge_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null) return;

            var git = new GitService(_gitRepoRoot);
            string current;
            List<string> branches;
            try
            {
                current = git.GetCurrentBranch();
                branches = git.GetBranches();
            }
            catch (GitException ex)
            {
                TxtGitOutput.Text = ex.Message;
                return;
            }

            bool onMain = string.Equals(current, "main",
                StringComparison.OrdinalIgnoreCase)
                || string.Equals(current, "master",
                StringComparison.OrdinalIgnoreCase);

            if (onMain)
            {
                // Merging a machine branch INTO main: ask which one.
                var others = branches
                    .Where(b => !string.Equals(b, current,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (others.Count == 0)
                {
                    ThemedMessageBox.Show(
                        Strings.Main_Msg_NoOtherBranches,
                        Strings.Main_Msg_Note, MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                string chosen = PromptChoice(
                    string.Format(Strings.Main_Prompt_WhichBranch, current),
                    string.Format(Strings.Main_Prompt_MergeTitle, current),
                    others);
                if (chosen == null) return;

                PerformMergeWithPreview(git, chosen, current);
            }
            else
            {
                // Common case: bring shared fixes from main into this machine.
                PerformMergeWithPreview(git, "main", current);
            }
        }

        // Shared logic for both merge directions: preview conflicts, confirm
        // (harder confirmation if overlapping changes were found), execute,
        // log, refresh history. 'sourceBranch' is merged INTO 'targetBranch'
        // (which must be the currently checked-out branch).
        private void PerformMergeWithPreview(GitService git,
            string sourceBranch, string targetBranch)
        {
            List<string> conflictCandidates;
            try
            {
                conflictCandidates = git.PreviewMergeConflicts(sourceBranch);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Main_Msg_ConflictPreviewFailed,
                        ex.Message),
                    Strings.Main_Msg_CheckError,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool proceed;
            if (conflictCandidates.Count > 0)
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Format(Strings.Main_Msg_ConflictWarnHeader,
                    conflictCandidates.Count, sourceBranch, targetBranch));
                sb.AppendLine();
                foreach (string f in conflictCandidates)
                {
                    sb.AppendLine("   " + f);
                }
                sb.AppendLine();
                sb.AppendLine(Strings.Main_Msg_ConflictWarnBody);
                sb.AppendLine();
                sb.AppendLine(Strings.Main_Msg_MergeAnyway);

                var warnResult = ThemedMessageBox.Show(sb.ToString(),
                    Strings.Main_Msg_ConflictsTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);
                proceed = warnResult == MessageBoxResult.Yes;
            }
            else
            {
                var confirm = ThemedMessageBox.Show(
                    string.Format(Strings.Main_Msg_MergeConfirm,
                        sourceBranch, targetBranch),
                    string.Format(Strings.Main_Msg_MergeConfirmTitle,
                        sourceBranch, targetBranch),
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                proceed = confirm == MessageBoxResult.Yes;
            }

            if (!proceed) return;

            string output = git.MergeBranch(sourceBranch);
            TxtGitOutput.Text = string.Format(Strings.Main_Git_MergeResult,
                sourceBranch, targetBranch) + Environment.NewLine + output;
            ActionLog.AddSection(
                "Merge " + sourceBranch + " -> " + targetBranch,
                new[]
                {
                    string.Format(Strings.Main_Log_ConflictCandidates,
                        conflictCandidates.Count),
                    output
                });

            LoadHistory();
        }

        // Show the local usage statistics: every tracked feature sorted by
        // use count, plus main-window buttons that were NEVER clicked -
        // the data basis for deciding what to improve or remove.
        private void BtnShowUsage_Click(object sender, RoutedEventArgs e)
        {
            var known = new List<string>();
            CollectButtonNames(this, known);

            string report = UsageTracker.BuildReport(known);

            var win = new Window
            {
                Title = Strings.Main_Usage_Title,
                Width = 640,
                Height = 700,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var box = new TextBox
            {
                Text = report,
                IsReadOnly = true,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap
            };
            win.Content = box;
            win.SourceInitialized += (s, ev) =>
                DarkTitleBar.Apply(win, ThemeManager.IsDark);
            win.Show();
        }

        // Diagnostic: probe whether this TIA/Openness version can export
        // technology objects or their technology DBs. Read-only; see
        // TechnologyObjectProbe for the rationale. Shows the report in a
        // scrollable window and also writes it to a temp file for sharing.
        private void BtnProbeTo_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Diagnose, op => BtnProbeToCore());
        }

        private async Task BtnProbeToCore()
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }
            if (_tia.Snapshot.PlcName == null)
            {
                TxtStatus.Text = Strings.Main_Status_ConnectFirst;
                return;
            }

            List<string> report;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                report = await _tiaWorker.Run(t => TechnologyObjectProbe.Run(_tia.Plc));
            }
            catch (Exception ex)
            {
                report = new List<string>
                {
                    Strings.Main_Probe_Aborted,
                    ex.ToString()
                };
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            ShowDiagnosticReport(Strings.Main_Probe_ToTitle,
                "TiaNsvci_TOProbe_", Strings.Main_Probe_ToLog, report);
        }

        // Diagnostic: enumerate the project's HMI devices and their text lists,
        // classifying classic (WinCC Comfort/Advanced) vs WinCC Unified.
        // Read-only; needs the project, not just the PLC.
        private void BtnProbeHmi_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_Diagnose, op => BtnProbeHmiCore());
        }

        private async Task BtnProbeHmiCore()
        {
            if (!await EnsureConnectionAsync())
            {
                return;
            }

            // TIA thread; null = no project open (checked before the probe,
            // like before).
            List<string> report;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                report = await _tiaWorker.Run(t =>
                {
                    Project project = _tia.CurrentProject();
                    return project != null ? HmiTextListProbe.Run(project) : null;
                });
                if (report == null)
                {
                    TxtStatus.Text = Strings.Main_Status_NoProjectOpen;
                    return;
                }
            }
            catch (Exception ex)
            {
                report = new List<string>
                {
                    Strings.Main_Probe_Aborted,
                    ex.ToString()
                };
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            ShowDiagnosticReport(Strings.Main_Probe_HmiTitle,
                "TiaNsvci_HmiProbe_", Strings.Main_Probe_HmiTitle, report);
        }

        // Shared presentation for diagnostic reports: persist a copy to %TEMP%,
        // record it in the session log, and show it in a scrollable window with
        // an "open report" button.
        private void ShowDiagnosticReport(string title, string filePrefix,
            string logSection, List<string> report)
        {
            string filePath = null;
            try
            {
                filePath = Path.Combine(Path.GetTempPath(),
                    filePrefix + DateTime.Now.ToString("yyyyMMdd_HHmmss")
                    + ".txt");
                File.WriteAllText(filePath,
                    string.Join(Environment.NewLine, report));
            }
            catch
            {
                filePath = null;
            }
            ActionLog.AddSection(logSection, report);

            string text = string.Join(Environment.NewLine, report);
            if (filePath != null)
            {
                text = string.Format(Strings.Main_Probe_ReportSaved, filePath)
                    + Environment.NewLine + Environment.NewLine + text;
            }

            var win = new Window
            {
                Title = title,
                Width = 760,
                Height = 700,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });

            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap
            };
            Grid.SetRow(box, 0);
            grid.Children.Add(box);

            var openBtn = new Button
            {
                Name = "BtnOpenProbeReport",
                Content = Strings.Main_Probe_OpenReport,
                Margin = new Thickness(8),
                Padding = new Thickness(12, 4, 12, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
                IsEnabled = filePath != null
            };
            openBtn.Click += (s, ev) =>
            {
                try
                {
                    if (filePath != null)
                        System.Diagnostics.Process.Start(filePath);
                }
                catch { /* opening the report is best-effort */ }
            };
            Grid.SetRow(openBtn, 1);
            grid.Children.Add(openBtn);

            win.Content = grid;
            win.SourceInitialized += (s, ev) =>
                DarkTitleBar.Apply(win, ThemeManager.IsDark);
            win.Show();
        }

        // HMI exports per kind: ExportService (Core). Best-effort, no-op
        // without (classic) HMI.
        // One HMI kind -> master; its log section is written also when the
        // user cancels in the middle (then marked as cancelled).
        private static string ExportHmiKind(string kind, List<string> log, Func<string> export)
        {
            try
            {
                return export();
            }
            catch (OperationCanceledException)
            {
                log.Add(Strings.Op_LogCancelled);
                throw;
            }
            finally
            {
                ActionLog.AddSection(kind + " → Master", log);
            }
        }

        private void ReportHmiExportCancelled(LastProgress last)
        {
            string text = last.Value == null
                ? Strings.Main_Status_HmiExportCancelledUnchanged
                : string.Format(Strings.Main_Status_HmiExportCancelledPartial,
                    FormatProgressPoint(last.Value));
            TxtStatus.Text = text;
            ActionLog.AddLine(text);
        }

        // "Bausteine – 37 von 120" for the partial-result messages.
        private static string FormatProgressPoint(OperationProgress p)
        {
            return p.Total > 0
                ? string.Format(Strings.Op_ProgressPointOf, p.Phase, p.Done, p.Total)
                : string.Format(Strings.Op_ProgressPoint, p.Phase, p.Done);
        }

        // Remembers the last progress on the reporting (TIA) thread - exact,
        // unlike the banner which is updated later via the dispatcher - and
        // passes every report on.
        private sealed class LastProgress : IProgress<OperationProgress>
        {
            private readonly IProgress<OperationProgress> _next;
            private volatile OperationProgress _value;

            public LastProgress(IProgress<OperationProgress> next) { _next = next; }

            public OperationProgress Value { get { return _value; } }

            public void Reset() { _value = null; }

            public void Report(OperationProgress value)
            {
                _value = value;
                if (_next != null) _next.Report(value);
            }
        }

        // Export all HMI text lists of the open project into the master
        // (HMI/<name>/TextLists/...). Read-only w.r.t. the project.
        private void BtnHmiExport_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_HmiExport, BtnHmiExportCore, cancellable: true);
        }

        // TIA thread (audit F-18 Teil 2, Schritt 8); cancel between two text
        // lists, every file written is complete.
        private async Task BtnHmiExportCore(OperationContext op)
        {
            if (!await EnsureConnectionAsync()) return;
            if (!_tia.Snapshot.IsConnected)
            {
                TxtStatus.Text = Strings.Main_Status_NoProjectOpen;
                return;
            }
            string masterRoot = ResolveMasterRoot(
                Strings.Main_Pick_MasterHmiTextLists);
            if (masterRoot == null) return;

            var last = new LastProgress(op.Progress);
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                string info = await _tiaWorker.Run(t =>
                {
                    Project project = _tia.CurrentProject();
                    if (project == null) return null;
                    var handler = new HmiTextListHandler { Cancellation = t, Progress = last };
                    return ExportHmiKind(Strings.Kind_HmiTextLists, handler.Log,
                        () => handler.ExportToFolder(project, masterRoot));
                }, op.Token);
                TxtStatus.Text = info == null
                    ? Strings.Main_Status_NoProjectOpen
                    : info + string.Format(Strings.Main_Status_TargetSuffix, masterRoot);
            }
            catch (OperationCanceledException)
            {
                ReportHmiExportCancelled(last);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_HmiExportError,
                    ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        // Export all HMI screens of the open project into the master
        // (HMI/<name>/Screens/...). Read-only w.r.t. the project. This is the
        // export-first step toward a screen generator (the exported XML is the
        // template).
        private void BtnHmiScreenExport_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_HmiExport, BtnHmiScreenExportCore, cancellable: true);
        }

        // TIA thread (audit F-18 Teil 2, Schritt 8); same order of kinds as
        // before, cancel between two objects. Kinds already done stay done.
        private async Task BtnHmiScreenExportCore(OperationContext op)
        {
            if (!await EnsureConnectionAsync()) return;
            if (!_tia.Snapshot.IsConnected)
            {
                TxtStatus.Text = Strings.Main_Status_NoProjectOpen;
                return;
            }
            string masterRoot = ResolveMasterRoot(
                Strings.Main_Pick_MasterHmiScreens);
            if (masterRoot == null) return;

            var last = new LastProgress(op.Progress);
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                string summary = await _tiaWorker.Run(t =>
                {
                    Project project = _tia.CurrentProject();
                    if (project == null) return null;

                    var handler = new HmiScreenHandler { Cancellation = t, Progress = last };
                    string info = ExportHmiKind(Strings.Kind_HmiScreens, handler.Log,
                        () => handler.ExportToFolder(project, masterRoot));

                    var tagHandler = new HmiTagTableHandler { Cancellation = t, Progress = last };
                    string tagInfo = ExportHmiKind(Strings.Kind_HmiTagTables, tagHandler.Log,
                        () => tagHandler.ExportToFolder(project, masterRoot));

                    var popupHandler = new HmiScreenPopupHandler { Cancellation = t, Progress = last };
                    string popupInfo = ExportHmiKind(Strings.Kind_HmiPopups, popupHandler.Log,
                        () => popupHandler.ExportToFolder(project, masterRoot));

                    var templateHandler = new HmiScreenTemplateHandler { Cancellation = t, Progress = last };
                    string templateInfo = ExportHmiKind(Strings.Kind_HmiTemplates, templateHandler.Log,
                        () => templateHandler.ExportToFolder(project, masterRoot));

                    var slideinHandler = new HmiScreenSlideinHandler { Cancellation = t, Progress = last };
                    string slideinInfo = ExportHmiKind(Strings.Kind_HmiSlideins, slideinHandler.Log,
                        () => slideinHandler.ExportToFolder(project, masterRoot));

                    var faceplateHandler = new HmiFaceplateHandler { Cancellation = t, Progress = last };
                    string faceplateInfo = ExportHmiKind(Strings.Kind_HmiFaceplates, faceplateHandler.Log,
                        () => faceplateHandler.ExportToFolder(project, masterRoot));

                    return info + " | " + tagInfo + " | " + popupInfo
                        + " | " + templateInfo + " | " + slideinInfo + " | "
                        + faceplateInfo;
                }, op.Token);
                TxtStatus.Text = summary == null
                    ? Strings.Main_Status_NoProjectOpen
                    : summary + string.Format(Strings.Main_Status_TargetSuffix, masterRoot);
            }
            catch (OperationCanceledException)
            {
                ReportHmiExportCancelled(last);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_HmiScreenExportError,
                    ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        // Import HMI text lists from the master back into the open project.
        // Writes into the live project, so it confirms first and mutes the
        // folder watcher during the Openness writes.
        private void BtnHmiImport_Click(object sender, RoutedEventArgs e)
        {
            RunTiaActionAsync(Strings.Op_HmiImport, op => BtnHmiImportCore());
        }

        // TIA thread (audit F-18 Teil 2, Schritt 9); HMI import is not
        // cancellable (its rollback is not proven, see P2).
        private async Task BtnHmiImportCore()
        {
            if (!await EnsureConnectionAsync()) return;
            if (!_tia.Snapshot.IsConnected)
            {
                TxtStatus.Text = Strings.Main_Status_NoProjectOpen;
                return;
            }
            string masterRoot = ResolveMasterRoot(
                Strings.Main_Pick_MasterWithHmiTextLists);
            if (masterRoot == null) return;

            var confirm = ThemedMessageBox.Show(
                Strings.Main_Msg_HmiImportConfirm,
                Strings.Main_Title_HmiTextListsToProject,
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _suppressWatcher = true;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var handler = new HmiTextListHandler();
                string info = await _tiaWorker.Run(t =>
                {
                    Project project = _tia.CurrentProject();
                    return project != null ? handler.ImportFromFolder(project, masterRoot) : null;
                });
                if (info == null)
                {
                    TxtStatus.Text = Strings.Main_Status_NoProjectOpen;
                    return;
                }
                ActionLog.AddSection(Strings.Main_Title_HmiTextListsToProject,
                    handler.Log);
                ThemedMessageBox.Show(string.Join(Environment.NewLine, handler.Log),
                    Strings.Main_Msg_HmiImportResultTitle,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                TxtStatus.Text = info;
            }
            catch (Exception ex)
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_HmiImportError,
                    ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                ReleaseWatcherDelayed();
            }
        }

        // Walk the logical tree and collect the names of all named buttons.
        private static void CollectButtonNames(object node, List<string> into)
        {
            var btn = node as Button;
            if (btn != null && !string.IsNullOrEmpty(btn.Name))
            {
                into.Add(btn.Name);
            }
            // Named menu entries are former buttons (same usage key).
            var mi = node as MenuItem;
            if (mi != null && !string.IsNullOrEmpty(mi.Name))
            {
                into.Add(mi.Name);
            }

            var dep = node as DependencyObject;
            if (dep == null) return;

            // ContextMenus are not logical children - walk them explicitly.
            var fe = node as FrameworkElement;
            if (fe != null && fe.ContextMenu != null)
            {
                CollectButtonNames(fe.ContextMenu, into);
            }

            foreach (object child in LogicalTreeHelper.GetChildren(dep))
            {
                CollectButtonNames(child, into);
            }
        }

        // Minimal text input dialog (WPF has none built in).
        private string PromptText(string message, string title)
        {
            var dlg = new Window
            {
                Title = title,
                Width = 400,
                Height = 160,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };
            var panel = new StackPanel { Margin = new Thickness(12) };
            panel.Children.Add(new TextBlock
            {
                Text = message,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var box = new TextBox { Height = 26 };
            panel.Children.Add(box);
            var ok = new Button
            {
                Content = "OK",
                Width = 90,
                Height = 28,
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                IsDefault = true
            };
            string result = null;
            ok.Click += (s, ev) => { result = box.Text; dlg.DialogResult = true; };
            panel.Children.Add(ok);
            dlg.Content = panel;
            box.Focus();
            return dlg.ShowDialog() == true ? result : null;
        }

        // Minimal choice dialog (dropdown): returns the selected item, or
        // null if cancelled. Used to pick which branch to merge, instead of
        // free-text (which could be mistyped).
        private string PromptChoice(string message, string title,
            List<string> options)
        {
            var dlg = new Window
            {
                Title = title,
                Width = 420,
                Height = 200,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };
            var panel = new StackPanel { Margin = new Thickness(12) };
            panel.Children.Add(new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var combo = new ComboBox
            {
                Height = 28,
                ItemsSource = options,
                SelectedIndex = options.Count > 0 ? 0 : -1
            };
            panel.Children.Add(combo);
            var ok = new Button
            {
                Content = "OK",
                Width = 90,
                Height = 28,
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                IsDefault = true
            };
            string result = null;
            ok.Click += (s, ev) =>
            {
                result = combo.SelectedItem as string;
                dlg.DialogResult = true;
            };
            panel.Children.Add(ok);
            dlg.Content = panel;
            return dlg.ShowDialog() == true ? result : null;
        }

        private void LoadHistory()
        {
            if (_gitRepoRoot == null) return;
            var git = new GitService(_gitRepoRoot);

            _history.Clear();
            _historyFailed = false;
            try
            {
                foreach (var c in git.GetHistory())
                {
                    _history.Add(c);
                }
            }
            catch (GitException ex)
            {
                _historyFailed = true;
                TxtGitOutput.Text = string.Format(Strings.Main_Git_HistoryFailed,
                    ex.Message);
            }
            UpdateHistoryEmptyState();
        }

        // Called after a "→ Master" take-over. Depending on the setting,
        // either pre-fills the commit box (user reviews + clicks Commit) or
        // commits automatically. Does nothing if there is no git repo set up.
        private async Task HandleCommitAfterTakeover(List<CompareResult> takenOver)
        {
            if (takenOver == null || takenOver.Count == 0) return;
            if (_gitRepoRoot == null) return;

            var git = new GitService(_gitRepoRoot);
            if (!git.IsRepository()) return;

            string message = CommitMessageBuilder.Build(takenOver);

            if (_settings.AutoCommitAfterTakeover)
            {
                // Commit straight away with the generated message.
                string headBefore = git.GetHeadHashOrEmpty();
                string output = git.Commit(message);
                output += await StampVersionDbAfterCommit(git, headBefore);
                ActionLog.AddSection(Strings.Main_Log_AutoCommit,
                    new List<string> { message, "---", output });
                LoadHistory();
                TxtStatus.Text += git.LastSucceeded
                    ? Strings.Main_Status_AutoCommitCreated
                    : Strings.Main_Status_AutoCommitFailed;
            }
            else
            {
                // Pre-fill the commit box so the user can review and commit.
                if (TxtCommitMessage != null)
                {
                    TxtCommitMessage.Text = message;
                }
                TxtStatus.Text += Strings.Main_Status_CommitPrepared;
            }
        }

        // -------------------------------------------------------------------
        // Backup to server drive
        // -------------------------------------------------------------------
        // Backup setup and push are git only (no Openness) and may wait on a
        // slow network share for minutes: they run off the UI thread so the
        // window stays responsive (audit F-18). One at a time.
        private bool _backupBusy;

        private async void BtnBackupSetup_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null || _backupBusy) return;

            // Ask for the backup target folder on the server drive.
            string backupPath = PickFolder(Strings.Main_Pick_BackupTarget);
            if (backupPath == null) return;

            // Convention: store the bare repo in a ".git" named subfolder
            // so it is clearly a git backup, e.g. \\server\share\TiaMaster.git
            string bareRepo = Path.Combine(backupPath, "TiaMaster.git");

            _backupBusy = true;
            TxtGitOutput.Text = Strings.Main_Git_BackupSetupRunning;
            try
            {
                var git = new GitService(_gitRepoRoot);
                string output = await Task.Run(() => git.SetupBackup(bareRepo));
                if (!git.LastSucceeded)
                {
                    TxtGitOutput.Text = string.Format(Strings.Main_Git_BackupSetupError,
                        Environment.NewLine + output);
                    return;
                }

                // Remember it for next time.
                _settings.BackupRemotePath = bareRepo;
                _settings.Save();

                TxtGitOutput.Text = Strings.Main_Git_BackupSetUp + Environment.NewLine
                    + bareRepo + Environment.NewLine + Environment.NewLine
                    + output;

                BtnBackupNow.IsEnabled = true;
            }
            catch (Exception ex)
            {
                TxtGitOutput.Text = string.Format(Strings.Main_Git_BackupSetupError,
                    ex.Message);
            }
            finally
            {
                _backupBusy = false;
            }
        }

        private async void BtnBackupNow_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null || _backupBusy) return;

            if (string.IsNullOrEmpty(_settings.BackupRemotePath))
            {
                TxtGitOutput.Text = Strings.Main_Git_NoBackupTarget;
                return;
            }

            _backupBusy = true;
            TxtGitOutput.Text = Strings.Main_Git_BackupRunning;
            try
            {
                var git = new GitService(_gitRepoRoot);
                string output = await Task.Run(() => git.PushBackup());
                if (!git.LastSucceeded)
                {
                    TxtGitOutput.Text = string.Format(Strings.Main_Git_BackupError,
                        Environment.NewLine + output);
                    return;
                }

                TxtGitOutput.Text = Strings.Main_Git_BackupDone + Environment.NewLine
                    + _settings.BackupRemotePath + Environment.NewLine
                    + Environment.NewLine
                    + (string.IsNullOrWhiteSpace(output)
                        ? Strings.Main_Git_BackupNoMessages
                        : output);
            }
            catch (Exception ex)
            {
                TxtGitOutput.Text = string.Format(Strings.Main_Git_BackupError,
                    ex.Message);
            }
            finally
            {
                _backupBusy = false;
            }
        }

        // Open the session log window.
        private void LinkLog_Click(object sender, RoutedEventArgs e)
        {
            ShowLogWindow();
        }

        // Open the session log window (shared by the log link and the result
        // dialog's "Protokoll öffnen" button).
        private void ShowLogWindow()
        {
            var win = new LogWindow();
            win.Owner = this;
            win.Show();
        }

        // Open the persistent import audit log (.nsvci\import-log.jsonl in the
        // master repo). Needs a chosen Git repo = the master root.
        private void LinkImportLog_Click(object sender, RoutedEventArgs e)
        {
            if (_gitRepoRoot == null)
            {
                ThemedMessageBox.Show(this,
                    "Kein Git-Repo (Master) gewählt – es gibt noch kein Import-Protokoll.",
                    Strings.Common_Error, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            new ImportLogWindow(_gitRepoRoot) { Owner = this }.Show();
        }

        // ===================================================================
        // Custom window chrome: caption buttons, theme toggle, status pill
        // ===================================================================

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            SystemCommands.MinimizeWindow(this);
        }

        private void BtnMaxRestore_Click(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized)
                SystemCommands.RestoreWindow(this);
            else
                SystemCommands.MaximizeWindow(this);
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            SystemCommands.CloseWindow(this);
        }

        // Swap the maximize/restore glyph + tooltip to match the window state.
        private void UpdateMaxRestoreGlyph()
        {
            if (BtnMaxRestore == null) return;
            bool max = WindowState == WindowState.Maximized;
            BtnMaxRestore.Content = max ? "" : "";
            BtnMaxRestore.ToolTip = max ? Strings.Main_Restore : Strings.Main_Maximize;
        }

        // Top-bar theme toggle: flip the settings radios, which runs the
        // existing Theme_Changed handler (single source of truth for theming).
        private void BtnThemeToggle_Click(object sender, RoutedEventArgs e)
        {
            bool goingDark = !(RbDark != null && RbDark.IsChecked == true);
            if (RbDark != null) RbDark.IsChecked = goingDark;
            if (RbLight != null) RbLight.IsChecked = !goingDark;
        }

        // Sun glyph in dark mode (click -> go light); moon glyph in light mode.
        private void UpdateThemeToggleGlyph(bool dark)
        {
            if (BtnThemeToggle == null) return;
            BtnThemeToggle.Content = dark ? "" : "";
        }

        // "Weitere" / "Verwaltung": a plain button that drops its ContextMenu
        // down below itself on left click.
        private void BtnOpenMenu_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null || btn.ContextMenu == null) return;
            var menu = btn.ContextMenu;
            menu.PlacementTarget = btn;
            menu.Placement =
                System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.VerticalOffset = 4;
            menu.IsOpen = true;

            // Both menu buttons sit at the right edge: align the menu's right
            // edge with the button once its width is known.
            menu.UpdateLayout();
            menu.HorizontalOffset = btn.ActualWidth - menu.ActualWidth;
        }

        // Reflect connection state in the top-bar status pill. SetResourceReference
        // keeps the dot colour correct across a later theme switch.
        private void SetConnected(bool connected)
        {
            _pillConnected = connected;
            UpdatePill();
        }

        private bool _pillConnected;

        // Context strip: "<Projekt> <PLC>  ⇄  Master <Ordner> <Branch>", so the
        // pair every take-over acts on is visible on every tab. Red dot +
        // tooltip when the project belongs to another branch (same check as
        // the Git tab warning). Also puts the project into the window title.
        private void UpdatePill()
        {
            if (PillText == null || PillDot == null) return;

            string brush = "TextSecondaryBrush";
            string tip = null;
            string projectName = null;

            if (_pillConnected)
            {
                string projectFile = _tia.Snapshot.ProjectFile;
                projectName = projectFile != null
                    ? Path.GetFileNameWithoutExtension(projectFile)
                    : Strings.Main_Connected;
                PillText.Text = projectName;
                TxtCtxPlc.Text = _tia.Snapshot.PlcName ?? "";
                TxtCtxPlc.Visibility = string.IsNullOrEmpty(TxtCtxPlc.Text)
                    ? Visibility.Collapsed : Visibility.Visible;

                string master = KnownMasterRoot();
                TxtCtxMaster.Text = master != null
                    ? Path.GetFileName(master.TrimEnd('\\', '/'))
                    : Strings.Main_Ctx_NoMaster;
                TxtCtxMaster.ToolTip = master;
                // "nicht festgelegt" is a state, not a folder name: no emphasis.
                TxtCtxMaster.FontWeight = master != null ? FontWeights.SemiBold : FontWeights.Normal;
                TxtCtxMaster.SetResourceReference(TextBlock.ForegroundProperty,
                    master != null ? "TextBrush" : "TextSecondaryBrush");

                string branch = null;
                try
                {
                    if (_gitRepoRoot != null)
                        branch = new GitService(_gitRepoRoot).GetCurrentBranch();
                }
                catch { branch = null; }
                TxtCtxBranch.Text = string.IsNullOrWhiteSpace(branch)
                    ? "" : "(" + branch.Trim() + ")";
                CtxMasterPanel.Visibility = Visibility.Visible;

                bool mismatch = TxtBranchWarn != null
                    && !string.IsNullOrEmpty(TxtBranchWarn.Text);
                brush = mismatch ? "DangerBrush" : "SuccessBrush";
                tip = mismatch ? TxtBranchWarn.Text : projectFile;

                // Connected: the button only re-connects, so glyph only.
                TxtConnectLabel.Visibility = Visibility.Collapsed;
                TxtConnectGlyph.Text = "\uE72C";
                BtnConnect.ToolTip = Strings.Main_ReconnectTip;
                System.Windows.Automation.AutomationProperties.SetName(BtnConnect,
                    Strings.Main_ReconnectTip);
            }
            else
            {
                PillText.Text = Strings.Main_NotConnected;
                TxtCtxPlc.Visibility = Visibility.Collapsed;
                CtxMasterPanel.Visibility = Visibility.Collapsed;
                TxtConnectLabel.Visibility = Visibility.Visible;
                TxtConnectGlyph.Text = "\uE71B";
                BtnConnect.ToolTip = null;
                System.Windows.Automation.AutomationProperties.SetName(BtnConnect,
                    Strings.Main_ConnectTia);
            }

            PillDot.SetResourceReference(
                System.Windows.Shapes.Shape.FillProperty, brush);
            PillBorder.ToolTip = tip;

            string title = WithVersion(projectName != null
                ? projectName + " · " + Strings.App_Name
                : Strings.App_Name);
            Title = title;
            if (TxtWindowTitle != null) TxtWindowTitle.Text = title;
            UpdateCompareEmptyState();
        }

        // Master folder for the connected project WITHOUT asking or touching
        // the status line: per-project entry, then the fixed path. Null when
        // none is set (or the folder is gone). Mirrors ResolveMasterRoot.
        private string KnownMasterRoot()
        {
            string projectFile = _tia.Snapshot.ProjectFile;
            MachineEntry entry = projectFile != null
                ? _machines.FindByProjectFile(Path.GetFileName(projectFile))
                : null;
            if (entry != null && !string.IsNullOrWhiteSpace(entry.MasterRootPath)
                && Directory.Exists(entry.MasterRootPath))
            {
                return entry.MasterRootPath;
            }
            string fixedPath = _settings.MasterRootPath;
            return !string.IsNullOrWhiteSpace(fixedPath) && Directory.Exists(fixedPath)
                ? fixedPath
                : null;
        }

        // Apply the theme stored in settings and sync the radio buttons.
        private void ApplySavedTheme()
        {
            bool dark = !string.Equals(_settings.Theme, "Light",
                StringComparison.OrdinalIgnoreCase);

            ThemeManager.Apply(dark ? AppTheme.Dark : AppTheme.Light);

            // Reflect in the settings UI without triggering a save loop.
            _suppressThemeEvent = true;
            if (RbDark != null) RbDark.IsChecked = dark;
            if (RbLight != null) RbLight.IsChecked = !dark;
            _suppressThemeEvent = false;

            // Title bar follows the theme.
            DarkTitleBar.Apply(this, dark);
            UpdateThemeToggleGlyph(dark);

            // Fill the ignore-patterns field in settings.
            if (TxtIgnoreSettings != null)
            {
                TxtIgnoreSettings.Text = string.Join("; ", _settings.IgnorePatterns);
            }

            // Fill the fixed master-path field.
            if (TxtMasterPath != null)
            {
                TxtMasterPath.Text = _settings.MasterRootPath ?? "";
            }

            // Fill the fixed archive-path field.
            if (TxtArchivePath != null)
            {
                TxtArchivePath.Text = _settings.ArchiveRootPath ?? "";
            }

            // Reflect the SD export setting in its checkbox without firing the
            // change handler (which would re-save during initialization).
            if (ChkUseSd != null)
            {
                _suppressSdEvent = true;
                ChkUseSd.IsChecked = _settings.UseSdForGraphical;
                _suppressSdEvent = false;
            }

            // Language selector: pick the item whose Tag matches the setting.
            if (CmbLanguage != null)
            {
                _suppressLanguageEvent = true;
                CmbLanguage.SelectedItem = CmbLanguage.Items
                    .OfType<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals(i.Tag as string,
                        _settings.Language, StringComparison.Ordinal))
                    ?? CmbLanguage.Items[0];
                _suppressLanguageEvent = false;
            }

            // TIA version selector: same pattern; unknown value -> "auto".
            if (CmbTiaVersion != null)
            {
                _suppressTiaVersionEvent = true;
                CmbTiaVersion.SelectedItem = CmbTiaVersion.Items
                    .OfType<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals(i.Tag as string,
                        _settings.TiaVersion, StringComparison.Ordinal))
                    ?? CmbTiaVersion.Items[0];
                _suppressTiaVersionEvent = false;
            }

            // Same for the auto-connect-on-startup checkbox.
            if (ChkAutoConnect != null)
            {
                _suppressAutoConnectEvent = true;
                ChkAutoConnect.IsChecked = _settings.AutoConnectOnStartup;
                _suppressAutoConnectEvent = false;
            }

            // Same for the TIA-instance-selection-dialog checkbox.
            if (ChkTiaSelectionDialog != null)
            {
                _suppressTiaSelectionEvent = true;
                ChkTiaSelectionDialog.IsChecked = _settings.ShowTiaSelectionDialog;
                _suppressTiaSelectionEvent = false;
            }

            // Same for the auto-compare checkbox.
            if (ChkAutoCompare != null)
            {
                _suppressAutoCompareEvent = true;
                ChkAutoCompare.IsChecked = _settings.AutoCompareOnLoad;
                _suppressAutoCompareEvent = false;
            }

            // Same for the auto-commit checkbox.
            if (ChkAutoCommit != null)
            {
                _suppressAutoCommitEvent = true;
                ChkAutoCommit.IsChecked = _settings.AutoCommitAfterTakeover;
                _suppressAutoCommitEvent = false;
            }

            if (ChkArchiveBeforeImport != null)
            {
                _suppressArchiveBeforeImportEvent = true;
                ChkArchiveBeforeImport.IsChecked = _settings.ArchiveBeforeImport;
                _suppressArchiveBeforeImportEvent = false;
            }

            // Same for the version-DB-after-commit checkbox.
            if (ChkWriteVersionDb != null)
            {
                _suppressWriteVersionDbEvent = true;
                ChkWriteVersionDb.IsChecked =
                    _settings.WriteVersionDbAfterCommit;
                _suppressWriteVersionDbEvent = false;
            }

            // Same for the auto-refresh-on-save checkbox.
            if (ChkAutoRefreshOnSave != null)
            {
                _suppressAutoRefreshEvent = true;
                ChkAutoRefreshOnSave.IsChecked = _settings.AutoRefreshOnSave;
                _suppressAutoRefreshEvent = false;
            }

            // Compare display filter "Identische ausblenden".
            if (ChkHideIdentical != null)
            {
                _suppressHideIdenticalEvent = true;
                ChkHideIdentical.IsChecked = _settings.HideIdenticalInCompare;
                _suppressHideIdenticalEvent = false;
            }

            // "Kompilier-Fehler/-Warnungen auslesen" after Übernahme.
            if (ChkReadCompileErrors != null)
            {
                _suppressReadCompileErrorsEvent = true;
                ChkReadCompileErrors.IsChecked = _settings.ReadCompileErrors;
                _suppressReadCompileErrorsEvent = false;
            }
            if (ChkReadCompileWarnings != null)
            {
                _suppressReadCompileWarningsEvent = true;
                ChkReadCompileWarnings.IsChecked = _settings.ReadCompileWarnings;
                _suppressReadCompileWarningsEvent = false;
            }
        }

        private bool _suppressAutoRefreshEvent = false;

        // Auto-refresh-on-save checkbox toggled -> persist and start/stop the
        // folder watcher immediately.
        private void ChkAutoRefreshOnSave_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressAutoRefreshEvent) return;

            _settings.AutoRefreshOnSave = (ChkAutoRefreshOnSave != null
                && ChkAutoRefreshOnSave.IsChecked == true);
            _settings.Save();

            if (_settings.AutoRefreshOnSave)
            {
                // Start watching now if a project is already connected.
                StartProjectWatcher();
                TxtStatus.Text = Strings.Main_Status_AutoRefreshOn;
            }
            else
            {
                StopProjectWatcher();
                TxtStatus.Text = Strings.Main_Status_AutoRefreshOff;
            }
        }

        private bool _suppressAutoCommitEvent = false;

        // Auto-commit checkbox toggled -> persist the choice.
        private bool _suppressArchiveBeforeImportEvent;

        private void ChkArchiveBeforeImport_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressArchiveBeforeImportEvent) return;

            _settings.ArchiveBeforeImport = ChkArchiveBeforeImport.IsChecked == true;
            _settings.Save();

            TxtStatus.Text = _settings.ArchiveBeforeImport
                ? Strings.Main_Status_ArchiveBeforeImportOn
                : Strings.Main_Status_ArchiveBeforeImportOff;
        }

        private void ChkAutoCommit_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressAutoCommitEvent) return;

            _settings.AutoCommitAfterTakeover = (ChkAutoCommit != null
                && ChkAutoCommit.IsChecked == true);
            _settings.Save();

            TxtStatus.Text = _settings.AutoCommitAfterTakeover
                ? Strings.Main_Status_AutoCommitOn
                : Strings.Main_Status_AutoCommitOff;
        }

        private bool _suppressWriteVersionDbEvent = false;

        // Version-DB-after-commit checkbox toggled -> persist the choice.
        private void ChkWriteVersionDb_Changed(object sender,
            RoutedEventArgs e)
        {
            if (_suppressWriteVersionDbEvent) return;

            _settings.WriteVersionDbAfterCommit = (ChkWriteVersionDb != null
                && ChkWriteVersionDb.IsChecked == true);
            _settings.Save();

            TxtStatus.Text = _settings.WriteVersionDbAfterCommit
                ? Strings.Main_Status_VersionDbOn
                : Strings.Main_Status_VersionDbOff;
        }

        private bool _suppressReadCompileErrorsEvent = false;

        // "Kompilier-Fehler auslesen" toggled -> persist the choice.
        private void ChkReadCompileErrors_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressReadCompileErrorsEvent) return;

            _settings.ReadCompileErrors = (ChkReadCompileErrors != null
                && ChkReadCompileErrors.IsChecked == true);
            _settings.Save();

            TxtStatus.Text = _settings.ReadCompileErrors
                ? Strings.Main_Status_ReadErrorsOn
                : Strings.Main_Status_ReadErrorsOff;
        }

        private bool _suppressReadCompileWarningsEvent = false;

        // "Kompilier-Warnungen auslesen" toggled -> persist the choice.
        private void ChkReadCompileWarnings_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressReadCompileWarningsEvent) return;

            _settings.ReadCompileWarnings = (ChkReadCompileWarnings != null
                && ChkReadCompileWarnings.IsChecked == true);
            _settings.Save();

            TxtStatus.Text = _settings.ReadCompileWarnings
                ? Strings.Main_Status_ReadWarningsOn
                : Strings.Main_Status_ReadWarningsOff;
        }

        private bool _suppressSdEvent = false;

        // SD export checkbox toggled -> persist the choice.
        private void ChkUseSd_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressSdEvent) return;

            _settings.UseSdForGraphical = (ChkUseSd != null
                && ChkUseSd.IsChecked == true);
            _settings.Save();

            // The cached temp export holds graphical blocks in the old format;
            // the next compare must export them again (audit F-13).
            _exportModifiedCache = null;
            _exportCacheContext = null;

            TxtStatus.Text = _settings.UseSdForGraphical
                ? Strings.Main_Status_SdOn
                : Strings.Main_Status_SdOff;
        }

        private bool _suppressAutoConnectEvent = false;

        // Auto-connect-on-startup checkbox toggled -> persist the choice.
        private void ChkAutoConnect_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressAutoConnectEvent) return;

            _settings.AutoConnectOnStartup = (ChkAutoConnect != null
                && ChkAutoConnect.IsChecked == true);
            _settings.Save();

            TxtStatus.Text = _settings.AutoConnectOnStartup
                ? Strings.Main_Status_AutoConnectOn
                : Strings.Main_Status_AutoConnectOff;
        }

        private bool _suppressTiaSelectionEvent = false;

        // TIA-instance selection-dialog checkbox toggled -> persist the choice.
        private void ChkTiaSelectionDialog_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressTiaSelectionEvent) return;

            _settings.ShowTiaSelectionDialog = (ChkTiaSelectionDialog != null
                && ChkTiaSelectionDialog.IsChecked == true);
            _settings.Save();

            TxtStatus.Text = _settings.ShowTiaSelectionDialog
                ? Strings.Main_Status_SelectionDialogOn
                : Strings.Main_Status_SelectionDialogOff;
        }

        private bool _suppressAutoCompareEvent = false;

        // Auto-compare checkbox toggled -> persist the choice.
        private void ChkAutoCompare_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressAutoCompareEvent) return;

            _settings.AutoCompareOnLoad = (ChkAutoCompare != null
                && ChkAutoCompare.IsChecked == true);
            _settings.Save();

            TxtStatus.Text = _settings.AutoCompareOnLoad
                ? Strings.Main_Status_AutoCompareOn
                : Strings.Main_Status_AutoCompareOff;
        }

        private bool _suppressThemeEvent = false;
        private bool _suppressLanguageEvent = false;
        private bool _suppressTiaVersionEvent = false;

        // The UI culture is applied once at startup (App constructor), so a new
        // choice only takes effect after a restart - say so instead of
        // switching strings half-way.
        private void CmbLanguage_SelectionChanged(object sender,
            SelectionChangedEventArgs e)
        {
            if (_suppressLanguageEvent) return;

            var item = CmbLanguage.SelectedItem as ComboBoxItem;
            string code = item == null ? null : item.Tag as string;
            if (string.IsNullOrEmpty(code)) return;

            _settings.Language = code;
            _settings.Save();

            TxtLanguageRestart.Visibility = Visibility.Visible;
            TxtStatus.Text = Strings.Common_RestartRequired;
        }

        // The TIA API is resolved once at startup (TiaApiResolver), so the
        // choice only takes effect after a restart.
        private void CmbTiaVersion_SelectionChanged(object sender,
            SelectionChangedEventArgs e)
        {
            if (_suppressTiaVersionEvent) return;

            var item = CmbTiaVersion.SelectedItem as ComboBoxItem;
            string code = item == null ? null : item.Tag as string;
            if (string.IsNullOrEmpty(code)) return;

            _settings.TiaVersion = code;
            _settings.Save();

            TxtTiaVersionRestart.Visibility = Visibility.Visible;
            TxtStatus.Text = Strings.Common_RestartRequired;
        }

        // Radio button changed -> switch theme and save the choice.
        private void Theme_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressThemeEvent) return;

            bool dark = (RbDark != null && RbDark.IsChecked == true);
            ThemeManager.Apply(dark ? AppTheme.Dark : AppTheme.Light);
            DarkTitleBar.Apply(this, dark);
            UpdateThemeToggleGlyph(dark);

            _settings.Theme = dark ? "Dark" : "Light";
            _settings.Save();

            TxtStatus.Text = string.Format(Strings.Main_Status_ThemeChanged,
                dark ? Strings.Main_Set_Dark : Strings.Main_Set_Light);
        }

        // Save ignore patterns from the settings tab.
        // Settings fields save when they lose focus (like the checkboxes,
        // which save on click). Unchanged values save nothing and say nothing.
        private void TxtIgnoreSettings_LostFocus(object sender, RoutedEventArgs e)
        {
            var patterns = TxtIgnoreSettings.Text
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();
            if (_settings.IgnorePatterns != null
                && _settings.IgnorePatterns.SequenceEqual(patterns)) return;

            _settings.IgnorePatterns = patterns;
            _settings.Save();

            TxtStatus.Text = Strings.Main_Status_IgnoreSaved;
        }

        // Pick a folder for the fixed master path and put it in the field
        // (does not save yet - user clicks Speichern to persist).
        private void BtnBrowseMaster_Click(object sender, RoutedEventArgs e)
        {
            BrowseMasterPath();
        }

        // Also the system check's master fix. False when cancelled.
        private bool BrowseMasterPath()
        {
            string folder = PickFolder(Strings.Main_Pick_FixedMaster);
            if (folder == null) return false;

            if (TxtMasterPath != null)
            {
                TxtMasterPath.Text = folder;
                SaveMasterPath();
            }
            return true;
        }

        // Save the fixed master path from the field. An empty field clears it
        // (back to "always ask").
        private void TxtMasterPath_LostFocus(object sender, RoutedEventArgs e)
        {
            SaveMasterPath();
        }

        private void SaveMasterPath()
        {
            string path = (TxtMasterPath != null)
                ? TxtMasterPath.Text.Trim() : "";
            if (path == (_settings.MasterRootPath ?? "")) return;

            _settings.MasterRootPath = path;
            _settings.Save();

            if (string.IsNullOrEmpty(path))
            {
                TxtStatus.Text = Strings.Main_Status_MasterPathCleared;
            }
            else if (!Directory.Exists(path))
            {
                TxtStatus.Text = Strings.Main_Status_MasterPathMissing;
            }
            else
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_MasterPathSaved,
                    path);
            }
            UpdatePill();
        }

        // Assign (or re-assign) a dedicated master folder to the currently
        // connected project - the correction path when a machine family gets
        // its own master or an old mapping is wrong.
        private void BtnAssignMaster_Click(object sender, RoutedEventArgs e)
        {
            string projectFile = _tia.Snapshot.ProjectFile;
            if (projectFile == null)
            {
                ThemedMessageBox.Show(
                    Strings.Main_Msg_NoProjectAssignMaster,
                    Strings.Main_Msg_AssignMasterTitle, MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }
            string projName = System.IO.Path.GetFileName(projectFile);

            MachineEntry entry = _machines.FindByProjectFile(projName);
            string oldPath = (entry != null
                && !string.IsNullOrWhiteSpace(entry.MasterRootPath))
                ? entry.MasterRootPath : Strings.Main_NoneM;

            string chosen = PickFolder(
                string.Format(Strings.Main_Pick_MasterForProject, projName));
            if (chosen == null) return;

            var confirm = ThemedMessageBox.Show(
                string.Format(Strings.Main_Msg_AssignMasterConfirm,
                    projName, oldPath, chosen),
                Strings.Main_Msg_AssignMasterTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            if (entry == null)
            {
                entry = _machines.GetOrCreateForProject(projName);
            }
            entry.MasterRootPath = chosen;
            _machines.Save();

            ActionLog.AddSection(Strings.Main_Log_MasterAssignChanged,
                new[] { projName + ": " + oldPath + " -> " + chosen });

            FollowGitRepoToMaster(chosen);
            TxtStatus.Text = string.Format(Strings.Main_Status_MasterForProjectSaved,
                projName, chosen);
            UpdatePill();
        }

        // Pick a folder for the fixed archive path and put it in the field.
        private void BtnBrowseArchive_Click(object sender, RoutedEventArgs e)
        {
            string folder = PickFolder(Strings.Main_Pick_FixedArchive);
            if (folder == null) return;

            if (TxtArchivePath != null)
            {
                TxtArchivePath.Text = folder;
                SaveArchivePath();
            }
        }

        // Save the fixed archive path. Empty clears it (back to "always ask").
        private void TxtArchivePath_LostFocus(object sender, RoutedEventArgs e)
        {
            SaveArchivePath();
        }

        private void SaveArchivePath()
        {
            string path = (TxtArchivePath != null)
                ? TxtArchivePath.Text.Trim() : "";
            if (path == (_settings.ArchiveRootPath ?? "")) return;

            _settings.ArchiveRootPath = path;
            _settings.Save();

            if (string.IsNullOrEmpty(path))
            {
                TxtStatus.Text = Strings.Main_Status_ArchivePathCleared;
            }
            else if (!Directory.Exists(path))
            {
                TxtStatus.Text = Strings.Main_Status_ArchivePathMissing;
            }
            else
            {
                TxtStatus.Text = string.Format(Strings.Main_Status_ArchivePathSaved,
                    path);
            }
        }


        // When a tab becomes visible, its list views are now in the visual
        // tree - make sure click-to-sort is attached to them too.
        private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Defer until the newly selected tab has rendered its content.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ListViewSorter.AttachToAll(this);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // ===================================================================
        // Helpers
        // ===================================================================

        // WPF has no native folder picker - use SaveFileDialog and take the
        // directory of whatever the user selects/types.
        private string PickFolder(string title)
        {
            var dlg = new SaveFileDialog
            {
                Title = title + Strings.Main_Pick_TitleSuffix,
                FileName = Strings.Main_Pick_DefaultFileName,
                Filter = Strings.Main_Pick_Filter
            };

            if (dlg.ShowDialog() != true)
            {
                return null;
            }

            return Path.GetDirectoryName(dlg.FileName);
        }

        // Return the master folder to use. If a fixed path is configured in
        // settings and it still exists, use it without prompting. Otherwise
        // fall back to the folder dialog with the given title. Returns null if
        // the user cancels the dialog.
        // Resolve the master folder, in order of specificity:
        //   1) per-project master from the machine registry (each unrelated
        //      machine family has its own master),
        //   2) the global fixed master path (legacy / single-family setups),
        //   3) ask - and offer to remember per project.
        // Whatever wins, the Git tab follows automatically.
        private string ResolveMasterRoot(string dialogTitle)
        {
            string projectFile = _tia.Snapshot.ProjectFile;
            string projName = projectFile != null
                ? Path.GetFileName(projectFile) : null;

            // 1) Per-project master from the registry.
            MachineEntry entry = (projName != null)
                ? _machines.FindByProjectFile(projName)
                : null;

            if (entry != null
                && !string.IsNullOrWhiteSpace(entry.MasterRootPath))
            {
                if (Directory.Exists(entry.MasterRootPath))
                {
                    FollowGitRepoToMaster(entry.MasterRootPath);
                    return entry.MasterRootPath;
                }
                TxtStatus.Text = string.Format(Strings.Main_Status_StoredMasterMissing,
                    projName);
            }

            // 2) Global fixed path (kept as fallback for single-family use).
            string fixedPath = _settings.MasterRootPath;
            if (!string.IsNullOrWhiteSpace(fixedPath))
            {
                if (Directory.Exists(fixedPath))
                {
                    FollowGitRepoToMaster(fixedPath);
                    return fixedPath;
                }

                // Configured but gone - tell the user and fall back to asking.
                TxtStatus.Text = string.Format(Strings.Main_Status_FixedMasterMissing,
                    fixedPath);
            }

            // 3) Ask, then offer to remember for THIS project.
            string chosen = PickFolder(dialogTitle);
            if (chosen == null) return null;

            if (projName != null)
            {
                var remember = ThemedMessageBox.Show(
                    string.Format(Strings.Main_Msg_RememberMaster, projName,
                        chosen),
                    Strings.Main_Msg_RememberMasterTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (remember == MessageBoxResult.Yes)
                {
                    if (entry == null)
                    {
                        entry = _machines.GetOrCreateForProject(projName);
                    }
                    entry.MasterRootPath = chosen;
                    _machines.Save();
                    UpdatePill();
                }
            }

            FollowGitRepoToMaster(chosen);
            return chosen;
        }

        // All PLCs of the project, also in device groups and nested device
        // items (audit F-14). One PLC: used directly. Several: the PLC stored
        // for this machine, else the user chooses (stored if the machine is
        // known). Returns null with the status text set if none is usable.
        // Works on the PLC names only (read on the TIA thread); returns the
        // index into them, -1 = none.
        private int ChoosePlc(List<string> names, string projectFile)
        {
            if (names.Count == 0)
            {
                TxtStatus.Text = Strings.Tia_NoPlcInProject;
                return -1;
            }
            if (names.Count == 1) return 0;

            MachineEntry entry = projectFile != null
                ? _machines.FindByProjectFile(System.IO.Path.GetFileName(projectFile))
                : null;

            string error;
            if (entry != null && !string.IsNullOrWhiteSpace(entry.PlcName))
            {
                int stored = TiaSession.SelectPlcIndex(names, entry.PlcName, out error);
                if (stored >= 0) return stored;
                // Stored PLC no longer exists (renamed/removed): ask again.
                ActionLog.AddLine(error);
            }

            string chosen = PromptChoice(Strings.Main_Prompt_ChoosePlc,
                Strings.Main_Prompt_ChoosePlcTitle, names);
            int index = chosen != null
                ? TiaSession.SelectPlcIndex(names, chosen, out error) : -1;
            if (index < 0)
            {
                TxtStatus.Text = Strings.Main_Status_NoPlcChosen;
                return -1;
            }

            if (entry != null)
            {
                entry.PlcName = names[index];
                _machines.Save();
            }
            return index;
        }

        // Plain block data for the UI list; runs where the TIA objects live.
        private static List<BlockInfo> ReadBlocks(PlcBlockGroup group)
        {
            var into = new List<BlockInfo>();
            ReadBlocks(group, into);
            return into;
        }

        private static void ReadBlocks(PlcBlockGroup group, List<BlockInfo> into)
        {
            foreach (PlcBlock block in group.Blocks)
            {
                into.Add(new BlockInfo
                {
                    Name = block.Name,
                    BlockType = block.GetType().Name,
                    Number = block.Number
                });
            }
            foreach (PlcBlockGroup subGroup in group.Groups)
            {
                ReadBlocks(subGroup, into);
            }
        }
    }

    public class BlockInfo
    {
        public string Name { get; set; }
        public string BlockType { get; set; }
        public int Number { get; set; }
    }
}