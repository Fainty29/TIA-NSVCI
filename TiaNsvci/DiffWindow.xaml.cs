using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TiaNsvci
{
    public partial class DiffWindow : Window
    {
        // Remember both file paths so the "open"/merge logic can use them.
        private string _leftPath;
        private string _rightPath;
        private string _relativePath;
        private string _ext;

        // Current diff + hunks, kept so take-over can build the merged text.
        private List<DiffLine> _diff;
        private List<DiffHunk> _hunks;

        // Reference back to the main window for project import/compile.
        private MainWindow _main;

        // App settings, so the "jump to first change" preference persists.
        private AppSettings _settings;

        // Guards the checkbox handler while we set its state programmatically,
        // so initializing it from settings does not trigger a save/jump.
        private bool _initializingJumpChk;

        // Per hunk: the virtualized row where it starts (for minimap jump) and
        // its relative position 0..1 in the file (for minimap drawing).
        private readonly List<HunkAnchor> _hunkAnchors = new List<HunkAnchor>();

        // Per-theme brushes for the diff rows, built once per ShowDiff and
        // frozen so the virtualized rows can share them cheaply.
        private Brush _gutterBrush;
        private Brush _addedBg, _removedBg, _unchangedBg;
        private Brush _addedFg, _removedFg, _unchangedFg;

        private class HunkAnchor
        {
            public DiffHunk Hunk;
            public DiffRowBase Row;      // first row of the hunk (header/code)
            public double RelativePos;   // 0..1 position in the file
            public bool HasRemoved;      // for color (red) vs added (green)
        }

        public DiffWindow(CompareResult result, MainWindow main = null,
            AppSettings settings = null)
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) => DarkTitleBar.Apply(this, ThemeManager.IsDark);
            // ESC closes the window. PreviewKeyDown (tunneling) catches it even
            // when a child control like the RichTextBox has keyboard focus.
            this.PreviewKeyDown += DiffWindow_PreviewKeyDown;
            _main = main;
            _settings = settings ?? new AppSettings();
            _leftPath = result.LeftFullPath;
            _rightPath = result.RightFullPath;
            _relativePath = result.RelativePath;
            ShowDiff(result);

            // Once the document is laid out, optionally jump to the first change.
            this.Loaded += DiffWindow_Loaded;
        }

        private void DiffWindow_PreviewKeyDown(object sender,
            System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        private void DiffWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_settings.DiffJumpToFirstChange) return;
            if (_hunkAnchors.Count == 0) return;

            // Defer to Background priority so the ListBox has generated its
            // containers before we scroll the first change into view.
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => JumpToHunk(_hunkAnchors[0])));
        }

        private void ShowDiff(CompareResult result)
        {
            string sideInfo = Strings.Diff_SideInfo;
            bool hasLeft = result.LeftFullPath != null
                && System.IO.File.Exists(result.LeftFullPath);
            bool hasRight = result.RightFullPath != null
                && System.IO.File.Exists(result.RightFullPath);
            if (hasLeft && !hasRight)
            {
                sideInfo = Strings.Diff_OnlyInMaster;
            }
            else if (!hasLeft && hasRight)
            {
                sideInfo = Strings.Diff_OnlyInProject;
            }
            TxtFile.Text = result.RelativePath;
            TxtFile.ToolTip = result.RelativePath;
            TxtSides.Text = sideInfo;

            string ext = System.IO.Path.GetExtension(result.RelativePath)
                .ToLowerInvariant();
            _ext = ext;

            // Enable SCL keyword highlighting for .scl and SD text files
            // (.s7dcl/.s7res use SCL-like structured text).
            _highlightSyntax = (ext == ".scl"
                || ext == ".s7dcl" || ext == ".s7res");

            // Build the theme-dependent row brushes once (frozen, shared).
            BuildThemeBrushes();

            // Project archives can't be diffed - offer to open instead.
            if (ArchiveExtension.IsArchive(ext))
            {
                ShowNote(string.Format(Strings.Diff_Archive, result.StatusText));
                return;
            }

            string leftText;
            string rightText;

            // Excel text lists: convert to readable text via the extractor,
            // then run the normal line diff on that text. Also offer the
            // "open in Excel" buttons for a full look.
            if (ext == ".xlsx" || ext == ".xls")
            {
                PnlOpenButtons.Visibility = Visibility.Visible;
                BtnOpenLeft.IsEnabled = _leftPath != null && File.Exists(_leftPath);
                BtnOpenRight.IsEnabled = _rightPath != null && File.Exists(_rightPath);

                try
                {
                    leftText = (_leftPath != null && File.Exists(_leftPath))
                        ? XlsxTextExtractor.ToText(_leftPath) : "";
                    rightText = (_rightPath != null && File.Exists(_rightPath))
                        ? XlsxTextExtractor.ToText(_rightPath) : "";
                }
                catch (Exception exr)
                {
                    ShowNote(string.Format(Strings.Diff_ExcelReadFailed,
                        exr.Message));
                    return;
                }
            }
            else
            {
                // Text formats (SCL/XML): read and normalize.
                leftText = result.LeftFullPath != null
                    ? FolderComparer.ReadTextFile(result.LeftFullPath) : "";
                rightText = result.RightFullPath != null
                    ? FolderComparer.ReadTextFile(result.RightFullPath) : "";

                leftText = FolderComparer.Normalize(leftText);
                rightText = FolderComparer.Normalize(rightText);
            }

            List<DiffLine> diff = LineDiff.Diff(leftText, rightText);

            // Remember for take-over and group into hunks.
            _diff = diff;
            _hunks = LineDiff.GroupIntoHunks(diff);
            _hunkAnchors.Clear();

            // Show the hunk take-over bar only for real text files
            // (SCL/XML/SD) that have at least one change, and only when both
            // sides exist.
            bool mergeable = IsImportableTextBlock(_ext)
                && _hunks.Count > 0
                && _leftPath != null && _rightPath != null;
            PnlHunkBar.Visibility = mergeable
                ? Visibility.Visible : Visibility.Collapsed;
            ChkJumpFirst.Visibility = PnlHunkBar.Visibility;
            if (mergeable)
            {
                TxtHunkInfo.Text = _hunks.Count == 1
                    ? Strings.Diff_HunkOne
                    : string.Format(Strings.Diff_HunkMany, _hunks.Count);

                // Reflect the persisted preference without triggering a save.
                _initializingJumpChk = true;
                ChkJumpFirst.IsChecked = _settings.DiffJumpToFirstChange;
                _initializingJumpChk = false;
            }

            // Whole-file take-over bar: independent of hunks. It is useful even
            // when there are no clean hunks (e.g. file exists on one side only,
            // or binary diffs). Each direction is enabled only when it is
            // actually possible:
            //   → Master  : needs the project-side file to exist as the source.
            //   → Projekt : needs the master-side file AND a live project, and
            //               only for importable text blocks (.scl/.xml); the
            //               importer cannot push Excel/binary back into TIA.
            bool canWholeToMaster = _rightPath != null && File.Exists(_rightPath);
            bool canWholeToProject = _main != null
                && _leftPath != null && File.Exists(_leftPath)
                && IsImportableTextBlock(_ext);

            BtnWholeFileToMaster.IsEnabled = canWholeToMaster;
            BtnWholeFileToProject.IsEnabled = canWholeToProject;
            PnlWholeFileBar.Visibility =
                (canWholeToMaster || canWholeToProject)
                ? Visibility.Visible : Visibility.Collapsed;

            // ---- Build the virtualized row list ------------------------------
            // One row per diff line (plus a header row per hunk when mergeable).
            // The ListBox materializes only the rows on screen, so the WHOLE
            // file is rendered without a cap and memory stays constant even for
            // tens of thousands of lines - this replaces the earlier
            // fold+cap workaround that only rendered the changed hunks.
            var rows = new List<DiffRowBase>();

            // Running line counters for each side.
            int leftNo = 0;
            int rightNo = 0;

            // Map: diff index -> hunk that STARTS there (for the header row).
            var hunkStart = new Dictionary<int, DiffHunk>();
            foreach (var h in _hunks)
            {
                hunkStart[h.StartIndex] = h;
            }

            for (int idx = 0; idx < diff.Count; idx++)
            {
                DiffLine line = diff[idx];

                DiffHunk hunkHere;
                bool startsHunk = hunkStart.TryGetValue(idx, out hunkHere);

                // When a hunk starts here and it is mergeable, insert a
                // checkbox header row above the first changed line.
                DiffRowBase anchorRow = null;
                if (startsHunk && mergeable)
                {
                    var header = new DiffHunkHeaderRow(hunkHere);
                    rows.Add(header);
                    anchorRow = header;
                }

                DiffCodeRow codeRow = BuildCodeRow(line, ref leftNo, ref rightNo);
                rows.Add(codeRow);

                // Record a minimap anchor for every hunk (points at its header
                // when present, otherwise at its first code row).
                if (startsHunk)
                {
                    bool hasRemoved = hunkHere.Lines.Exists(
                        l => l.Kind == DiffKind.Removed);
                    _hunkAnchors.Add(new HunkAnchor
                    {
                        Hunk = hunkHere,
                        Row = anchorRow ?? codeRow,
                        RelativePos = diff.Count > 1
                            ? (double)idx / diff.Count : 0,
                        HasRemoved = hasRemoved
                    });
                }
            }

            DiffList.Visibility = Visibility.Visible;
            TxtNote.Visibility = Visibility.Collapsed;
            DiffList.ItemsSource = rows;

            // Draw the change-overview minimap from the recorded anchors.
            DrawMinimap();
        }

        // Build one code row view-model, advancing the gutter counters and
        // pre-computing its background and coloured text segments.
        private DiffCodeRow BuildCodeRow(DiffLine line, ref int leftNo,
            ref int rightNo)
        {
            string marker;
            Brush background;
            string leftCol;
            string rightCol;
            Brush textColor;

            switch (line.Kind)
            {
                case DiffKind.Added:
                    rightNo++;
                    leftCol = "";          // no master line here
                    rightCol = rightNo.ToString();
                    marker = "+ ";
                    background = _addedBg;
                    textColor = _addedFg;
                    break;

                case DiffKind.Removed:
                    leftNo++;
                    leftCol = leftNo.ToString();
                    rightCol = "";         // no project line here
                    marker = "- ";
                    background = _removedBg;
                    textColor = _removedFg;
                    break;

                default: // Unchanged
                    leftNo++;
                    rightNo++;
                    leftCol = leftNo.ToString();
                    rightCol = rightNo.ToString();
                    marker = "  ";
                    background = _unchangedBg;
                    textColor = _unchangedFg;
                    break;
            }

            // Line number gutter: left | right, right-aligned to 4 chars.
            string gutter = PadLeft(leftCol, 4) + " " + PadLeft(rightCol, 4) + " | ";

            var segments = new List<DiffSegment>();

            // For unchanged lines in SCL/SD files, apply syntax highlighting so
            // keywords stand out; changed lines keep the dominant diff colour.
            if (line.Kind == DiffKind.Unchanged && _highlightSyntax)
            {
                segments.Add(new DiffSegment { Text = marker, Brush = textColor });
                AppendHighlighted(segments, line.Text);
            }
            else
            {
                segments.Add(new DiffSegment
                {
                    Text = marker + line.Text,
                    Brush = textColor
                });
            }

            return new DiffCodeRow
            {
                Gutter = gutter,
                GutterBrush = _gutterBrush,
                Background = background,
                Segments = segments
            };
        }

        // Create the frozen per-theme brushes used by the diff rows.
        private void BuildThemeBrushes()
        {
            bool dark = ThemeManager.IsDark;

            _gutterBrush = Freeze(new SolidColorBrush(
                Color.FromRgb(0x85, 0x85, 0x85)));

            _addedBg = Freeze(new SolidColorBrush(dark
                ? Color.FromRgb(0x1E, 0x3A, 0x1E)
                : Color.FromRgb(0xD2, 0xFF, 0xD2)));
            _removedBg = Freeze(new SolidColorBrush(dark
                ? Color.FromRgb(0x3A, 0x1E, 0x1E)
                : Color.FromRgb(0xFF, 0xD2, 0xD2)));
            _unchangedBg = Brushes.Transparent;

            _addedFg = Freeze(new SolidColorBrush(dark
                ? Color.FromRgb(0x6A, 0x99, 0x55)
                : Color.FromRgb(0x10, 0x60, 0x10)));
            _removedFg = Freeze(new SolidColorBrush(dark
                ? Color.FromRgb(0xF4, 0x87, 0x71)
                : Color.FromRgb(0x80, 0x10, 0x10)));
            _unchangedFg = Freeze(new SolidColorBrush(dark
                ? Color.FromRgb(0xD4, 0xD4, 0xD4)
                : Color.FromRgb(0x1E, 0x1E, 0x1E)));
        }

        private static Brush Freeze(SolidColorBrush b)
        {
            if (b.CanFreeze) b.Freeze();
            return b;
        }

        // Show a plain wrapped message instead of the diff list (used for
        // non-diffable files: .zapNN, Excel read errors).
        private void ShowNote(string text)
        {
            TxtNote.Text = text;
            TxtNote.Visibility = Visibility.Visible;
            DiffList.Visibility = Visibility.Collapsed;
            DiffList.ItemsSource = null;
            _hunkAnchors.Clear();
            DrawMinimap();
        }

        // Draw one clickable marker per hunk on the minimap canvas.
        private void DrawMinimap()
        {
            if (MinimapCanvas == null) return;
            MinimapCanvas.Children.Clear();

            double h = MinimapCanvas.ActualHeight;
            double w = MinimapCanvas.ActualWidth;
            if (h <= 0 || w <= 0) return;       // not laid out yet
            if (_hunkAnchors.Count == 0) return;

            foreach (var anchor in _hunkAnchors)
            {
                double y = anchor.RelativePos * h;

                var marker = new System.Windows.Shapes.Rectangle
                {
                    Width = w,
                    Height = 4,
                    Fill = anchor.HasRemoved
                        ? new SolidColorBrush(Color.FromRgb(0xF4, 0x87, 0x71))
                        : new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55)),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Block " + anchor.Hunk.HunkNumber
                        + ": " + anchor.Hunk.Preview
                };

                // Click jumps to the hunk in the diff.
                HunkAnchor captured = anchor;
                marker.MouseLeftButtonDown += (s, e) => JumpToHunk(captured);

                Canvas.SetLeft(marker, 0);
                Canvas.SetTop(marker, Math.Max(0, y - 2));
                MinimapCanvas.Children.Add(marker);
            }
        }

        // Persist the "jump to first change" preference. When switched on,
        // jump right away so the effect is immediate, not only next time.
        private void ChkJumpFirst_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializingJumpChk) return;

            _settings.DiffJumpToFirstChange = ChkJumpFirst.IsChecked == true;
            _settings.Save();

            if (_settings.DiffJumpToFirstChange && _hunkAnchors.Count > 0)
            {
                JumpToHunk(_hunkAnchors[0]);
            }
        }

        // Scroll the diff so the given hunk's start is near the TOP of the view,
        // with a few lines of context above it.
        //
        // ScrollIntoView alone is not enough: it only guarantees the row is
        // *visible*, and when it has to scroll down it bottom-aligns the row -
        // so the first change would stick to the bottom edge with its actual
        // changed content pushed off-screen below. We therefore first use
        // ScrollIntoView to realize the (virtualized) row, then lift it to the
        // top via the ScrollViewer so the change and its following lines are
        // actually readable.
        private void JumpToHunk(HunkAnchor anchor)
        {
            try
            {
                if (anchor?.Row == null) return;

                // Step 1: realize the row and bring it into view (pixel-based
                // virtualization needs this before the container exists).
                DiffList.ScrollIntoView(anchor.Row);
                DiffList.UpdateLayout();

                // Step 2: position it near the top of the viewport.
                var sv = GetScrollViewer(DiffList);
                var container = DiffList.ItemContainerGenerator
                    .ContainerFromItem(anchor.Row) as FrameworkElement;
                if (sv == null || container == null) return;

                Point pos = container.TransformToAncestor(sv)
                    .Transform(new Point(0, 0));

                // Leave ~3 rows of context above the change (clamped to the top).
                double context = container.ActualHeight * 3;
                double target = sv.VerticalOffset + pos.Y - context;
                if (target < 0) target = 0;
                sv.ScrollToVerticalOffset(target);
            }
            catch
            {
                // If positioning fails, do nothing (non-fatal).
            }
        }

        // Find the ScrollViewer inside the DiffList's control template so we can
        // drive the vertical offset directly (the ListBox itself exposes no
        // offset API).
        private static ScrollViewer GetScrollViewer(DependencyObject root)
        {
            var asScrollViewer = root as ScrollViewer;
            if (asScrollViewer != null) return asScrollViewer;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = GetScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        // Redraw the minimap when the canvas gets/changes its size.
        private void MinimapCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            DrawMinimap();
        }

        // Right-align a string into a field of the given width.
        private string PadLeft(string s, int width)
        {
            if (s.Length >= width) return s;
            return new string(' ', width - s.Length) + s;
        }

        // ---- Hunk take-over --------------------------------------------

        // Single source of truth for which text-block extensions can be
        // imported back into the project (and are therefore mergeable in the
        // diff). SD blocks are .s7dcl/.s7res; the importer treats .s7dcl as
        // the entry point but both halves are editable text, so both are
        // mergeable for hunk/whole-file take-over.
        private static bool IsImportableTextBlock(string ext)
        {
            return ext == ".scl"
                || ext == ".xml"
                || ext == ".s7dcl"
                || ext == ".s7res";
        }

        // Count the currently selected hunks. The header-row checkboxes write
        // their state straight onto each hunk's IsSelected via the binding, so
        // here we only need to tally them for the merge.
        private int ApplySelectionToHunks()
        {
            return _hunks == null ? 0 : _hunks.Count(h => h.IsSelected);
        }

        // Take selected hunks INTO THE MASTER (Projekt -> Master).
        // Pure file write - just save the merged text to the master file.
        private void BtnHunksToMaster_Click(object sender, RoutedEventArgs e)
        {
            int n = ApplySelectionToHunks();
            if (n == 0)
            {
                TxtHunkInfo.Text = Strings.Diff_NoBlocksSelected;
                return;
            }

            string merged = HunkMerger.Merge(_diff, _hunks, MergeDirection.ToMaster);

            try
            {
                FolderComparer.WriteTextFile(_leftPath, merged);
                ActionLog.AddSection(
                    string.Format(Strings.Diff_LogHunkToMaster, _relativePath),
                    new List<string>
                    { string.Format(Strings.Diff_LogBlocksTaken, n) });

                TxtHunkInfo.Text = string.Format(
                    Strings.Diff_InfoBlocksToMaster, n);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Diff_MasterWriteError, ex.Message),
                    Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // Take selected hunks INTO THE PROJECT (Master -> Projekt).
        // Builds the merged block text and hands it to the main window,
        // which imports it into TIA (with backup + compile).
        private async void BtnHunksToProject_Click(object sender, RoutedEventArgs e)
        {
            if (_main == null)
            {
                ThemedMessageBox.Show(Strings.Diff_NoProjectContext,
                    Strings.Main_Msg_Note,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int n = ApplySelectionToHunks();
            if (n == 0)
            {
                TxtHunkInfo.Text = Strings.Diff_NoBlocksSelected;
                return;
            }

            string merged = HunkMerger.Merge(_diff, _hunks, MergeDirection.ToProject);

            // Hand off to the main window: it writes a temp file and runs the
            // existing import + backup + compile flow. For SD blocks, pass the
            // master-side partner file so the pair stays complete.
            if (!await _main.ImportMergedBlockAsync(_relativePath, _ext, merged, n,
                GetSdSidecarPath(_leftPath)))
            {
                return;   // another TIA action is running; nothing imported
            }

            TxtHunkInfo.Text = string.Format(
                Strings.Diff_InfoBlocksToProject, n);
        }

        // Take the WHOLE FILE into the MASTER (Projekt -> Master).
        // Pure byte-for-byte file copy of the project version over the master
        // version. Byte copy keeps the encoding intact (no re-decode), so
        // umlauts stay correct. Works even if the master file does not exist
        // yet (file is only in the project).
        private void BtnWholeFileToMaster_Click(object sender, RoutedEventArgs e)
        {
            if (_rightPath == null || !File.Exists(_rightPath))
            {
                ThemedMessageBox.Show(Strings.Diff_NoProjectVersion,
                    Strings.Main_Msg_Note,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = ThemedMessageBox.Show(
                string.Format(Strings.Diff_WholeToMasterConfirm, _relativePath),
                Strings.Diff_WholeToMasterTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                // Master target may live in a subfolder that does not exist yet.
                string dir = Path.GetDirectoryName(_leftPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.Copy(_rightPath, _leftPath, overwrite: true);

                ActionLog.AddSection(
                    string.Format(Strings.Diff_LogWholeToMaster, _relativePath),
                    new List<string> { Strings.Diff_LogWholeOverwritten });

                TxtWholeFileInfo.Text = Strings.Diff_InfoWholeToMaster;
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Diff_MasterWriteError, ex.Message),
                    Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // Take the WHOLE FILE into the PROJECT (Master -> Projekt).
        // Reads the complete master file and hands it to the main window,
        // which runs the SAME import + backup + compile flow as the hunk
        // path. No bypass of any safety step.
        private async void BtnWholeFileToProject_Click(object sender, RoutedEventArgs e)
        {
            if (_main == null)
            {
                ThemedMessageBox.Show(Strings.Diff_NoProjectContext,
                    Strings.Main_Msg_Note,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_leftPath == null || !File.Exists(_leftPath))
            {
                ThemedMessageBox.Show(Strings.Diff_NoMasterVersion,
                    Strings.Main_Msg_Note,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var answer = ThemedMessageBox.Show(
                string.Format(Strings.Diff_WholeToProjectConfirm, _relativePath),
                Strings.Diff_WholeToProjectTitle,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            // Read the full master content with the project's UTF-8 policy,
            // then route it through the existing, safeguarded import flow.
            // For SD blocks, also pass the master-side partner file so the
            // .s7dcl/.s7res pair stays complete during import.
            string fullText = FolderComparer.ReadTextFile(_leftPath);
            if (!await _main.ImportMergedBlockAsync(_relativePath, _ext, fullText, -1,
                GetSdSidecarPath(_leftPath)))
            {
                return;   // another TIA action is running; nothing imported
            }

            TxtWholeFileInfo.Text = Strings.Diff_InfoWholeToProject;
        }

        // For an SD block file (.s7dcl/.s7res), return the path of its partner
        // file on the same (master) side; null for non-SD files. Used so the
        // import always has the complete pair available.
        private static string GetSdSidecarPath(string path)
        {
            if (path == null) return null;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string dir = Path.GetDirectoryName(path);
            string baseName = Path.GetFileNameWithoutExtension(path);

            if (ext == ".s7dcl")
            {
                string partner = Path.Combine(dir, baseName + ".s7res");
                return File.Exists(partner) ? partner : null;
            }
            if (ext == ".s7res")
            {
                string partner = Path.Combine(dir, baseName + ".s7dcl");
                return File.Exists(partner) ? partner : null;
            }
            return null;
        }

        // ---- SCL syntax highlighting ----------------------------------

        // SCL keywords (control flow, declarations, types) - VS Code colors.
        private static readonly HashSet<string> SclKeywords =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IF","THEN","ELSE","ELSIF","END_IF","CASE","OF","END_CASE",
            "FOR","TO","BY","DO","END_FOR","WHILE","END_WHILE","REPEAT",
            "UNTIL","END_REPEAT","RETURN","EXIT","CONTINUE","GOTO",
            "FUNCTION","END_FUNCTION","FUNCTION_BLOCK","END_FUNCTION_BLOCK",
            "VAR","VAR_INPUT","VAR_OUTPUT","VAR_IN_OUT","VAR_TEMP",
            "VAR_GLOBAL","VAR_CONSTANT","END_VAR","STRUCT","END_STRUCT",
            "TYPE","END_TYPE","DATA_BLOCK","END_DATA_BLOCK","ORGANIZATION_BLOCK",
            "END_ORGANIZATION_BLOCK","BEGIN","REGION","END_REGION","VERSION",
            "AND","OR","XOR","NOT","MOD","DIV","TRUE","FALSE","NULL"
        };

        // SCL data types.
        private static readonly HashSet<string> SclTypes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BOOL","BYTE","WORD","DWORD","LWORD","INT","DINT","SINT","USINT",
            "UINT","UDINT","LINT","ULINT","REAL","LREAL","TIME","DATE",
            "TIME_OF_DAY","STRING","CHAR","WCHAR","ARRAY","POINTER","ANY",
            "VARIANT","STRUCT"
        };

        // Whether to apply SCL highlighting (only for .scl content).
        private bool _highlightSyntax = false;

        // Shared frozen brushes for SCL highlighting (VS Code colours).
        private static readonly Brush SclKeywordBrush =
            Freeze(new SolidColorBrush(Color.FromRgb(0x56, 0x9C, 0xD6))); // blue
        private static readonly Brush SclTypeBrush =
            Freeze(new SolidColorBrush(Color.FromRgb(0x4E, 0xC9, 0xB0))); // teal
        private static readonly Brush SclNumberBrush =
            Freeze(new SolidColorBrush(Color.FromRgb(0xB5, 0xCE, 0xA8))); // light green
        private static readonly Brush SclDefaultBrush =
            Freeze(new SolidColorBrush(Color.FromRgb(0xD4, 0xD4, 0xD4))); // default text
        private static readonly Brush SclCommentBrush =
            Freeze(new SolidColorBrush(Color.FromRgb(0x6A, 0x99, 0x55))); // green

        // Tokenize a line and append colored segments.
        private void AppendHighlighted(IList<DiffSegment> segments, string text)
        {
            // Comment: everything after // is a comment (green).
            int commentIdx = text.IndexOf("//", StringComparison.Ordinal);
            string code = text;
            string comment = null;
            if (commentIdx >= 0)
            {
                code = text.Substring(0, commentIdx);
                comment = text.Substring(commentIdx);
            }

            // Split the code part into word / non-word tokens, keeping both.
            var tokens = System.Text.RegularExpressions.Regex.Split(
                code, @"([^A-Za-z0-9_])");

            foreach (string tok in tokens)
            {
                if (string.IsNullOrEmpty(tok)) continue;

                Brush color;
                if (SclKeywords.Contains(tok))
                {
                    color = SclKeywordBrush;
                }
                else if (SclTypes.Contains(tok))
                {
                    color = SclTypeBrush;
                }
                else if (System.Text.RegularExpressions.Regex.IsMatch(tok, @"^[0-9]+$"))
                {
                    color = SclNumberBrush;
                }
                else
                {
                    color = SclDefaultBrush;
                }

                segments.Add(new DiffSegment { Text = tok, Brush = color });
            }

            // Append the comment in green if present.
            if (comment != null)
            {
                segments.Add(new DiffSegment { Text = comment, Brush = SclCommentBrush });
            }
        }

        // Open the master-side file with its default application (Excel).
        private void BtnOpenLeft_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDistinct(_leftPath, "MASTER");
        }

        // Open the project-side file with its default application (Excel).
        private void BtnOpenRight_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDistinct(_rightPath, "PROJECT");
        }

        // Excel refuses to open two workbooks with the SAME file name at the
        // same time, even from different folders. Both versions are named
        // identically (e.g. PlcAlarmTextLists.xlsx), so we copy the file to a
        // temp file with a distinct name (..._MASTER.xlsx / ..._PROJEKT.xlsx)
        // and open that copy instead.
        private void OpenFileDistinct(string path, string sideLabel)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Diff_FileNotFound,
                        path ?? Strings.Diff_PathEmpty),
                    Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                string nameNoExt = Path.GetFileNameWithoutExtension(path);
                string ext = Path.GetExtension(path);

                // Distinct temp name so Excel can open both side by side.
                // Prefix with the tool tag so TempCleaner can remove it later.
                string tempName = "TiaNsvci_View_" + sideLabel + "_"
                    + nameNoExt + ext;
                string tempPath = Path.Combine(Path.GetTempPath(), tempName);

                // Refresh the copy each time (file may have changed).
                File.Copy(path, tempPath, overwrite: true);

                Process.Start(new ProcessStartInfo
                {
                    FileName = tempPath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    string.Format(Strings.Diff_OpenFileError, ex.Message),
                    Strings.Common_Error,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}