using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TiaNsvci
{
    // Row view-models for the VIRTUALIZED diff view. One object per visible
    // row; the ListBox DataTemplates bind to these instead of the code-behind
    // building WPF Paragraph/Run trees. Because the list is UI-virtualized,
    // only the rows currently on screen are ever materialized, so memory stays
    // constant no matter how many lines the file has.
    public abstract class DiffRowBase
    {
    }

    // One coloured segment of a diff line (used for SCL syntax highlighting:
    // a line can carry several segments in different colours).
    public class DiffSegment
    {
        public string Text { get; set; }
        public Brush Brush { get; set; }
    }

    // A single diff line: left/right gutter number, a marker (+/-/space) and
    // the text, with a per-line background (Added/Removed/Unchanged) and the
    // pre-computed coloured text segments.
    public class DiffCodeRow : DiffRowBase
    {
        public string Gutter { get; set; }
        public Brush GutterBrush { get; set; }
        public Brush Background { get; set; }

        // Pre-computed coloured runs for the marker + text part of the line.
        public IList<DiffSegment> Segments { get; set; }
    }

    // A hunk header row ("Take over block N") carrying a checkbox whose state
    // is bound straight onto the hunk's IsSelected flag that HunkMerger reads.
    public class DiffHunkHeaderRow : DiffRowBase, INotifyPropertyChanged
    {
        private readonly DiffHunk _hunk;

        public DiffHunkHeaderRow(DiffHunk hunk)
        {
            _hunk = hunk;
        }

        public DiffHunk Hunk { get { return _hunk; } }

        public string Label
        {
            get { return string.Format(Strings.Diff_HunkTake, _hunk.HunkNumber); }
        }

        // Two-way bound to the checkbox; writes directly through to the hunk
        // so the existing HunkMerger selection logic keeps working unchanged.
        public bool IsChecked
        {
            get { return _hunk.IsSelected; }
            set
            {
                if (_hunk.IsSelected == value) return;
                _hunk.IsSelected = value;
                PropertyChanged?.Invoke(this,
                    new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    // Attached property that fills a TextBlock's Inlines from a list of
    // coloured segments. Works correctly with VirtualizationMode=Recycling:
    // the callback fires whenever a recycled container is re-bound to another
    // row, clearing and rebuilding the inlines each time.
    public static class DiffInlines
    {
        public static readonly DependencyProperty SegmentsProperty =
            DependencyProperty.RegisterAttached(
                "Segments",
                typeof(IList<DiffSegment>),
                typeof(DiffInlines),
                new PropertyMetadata(null, OnSegmentsChanged));

        public static void SetSegments(DependencyObject o, IList<DiffSegment> v)
        {
            o.SetValue(SegmentsProperty, v);
        }

        public static IList<DiffSegment> GetSegments(DependencyObject o)
        {
            return (IList<DiffSegment>)o.GetValue(SegmentsProperty);
        }

        private static void OnSegmentsChanged(DependencyObject d,
            DependencyPropertyChangedEventArgs e)
        {
            var tb = d as TextBlock;
            if (tb == null) return;

            tb.Inlines.Clear();

            var segments = e.NewValue as IList<DiffSegment>;
            if (segments == null) return;

            foreach (var seg in segments)
            {
                tb.Inlines.Add(new Run(seg.Text) { Foreground = seg.Brush });
            }
        }
    }
}
