using System.Collections.Generic;
using System.Windows;

namespace TiaNsvci
{
    // The assembled facts about one change, produced by MainWindow (which owns
    // the symbol index + dependency graph) and merely displayed here. Keeping the
    // window a pure view means all the analysis lives in one place.
    public class ExplainReport
    {
        public string Title;                 // relative file path
        public string KindText;              // "FunctionBlock, optimized" / "—"
        public List<string> Reasons = new List<string>();
        public int ChangeBlocks;             // -1 = n/a
        public List<string> Direct = new List<string>();   // "Name · Kind"
        public List<string> Indirect = new List<string>();
        public string Coverage;
    }

    // "Why is this file affected?" - shows the severity of a change plus
    // the objects that depend (directly and transitively) on the changed one,
    // and states honestly what the analysis can and cannot see.
    public partial class ExplainChangeWindow : Window
    {
        public ExplainChangeWindow(CompareResult row, ExplainReport report)
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) =>
                DarkTitleBar.Apply(this, ThemeManager.IsDark);

            TxtFile.Text = report.Title;

            // Severity badge reuses the compare model's colour + label mapping.
            if (row.Severity == ChangeSeverity.None)
            {
                BdgSeverity.Visibility = Visibility.Collapsed;
            }
            else
            {
                BdgSeverity.Background = SeverityPalette.For(row.Severity);
                TxtSeverity.Text = row.SeverityText;
            }
            TxtKind.Text = report.KindText;

            IcReasons.ItemsSource = report.Reasons.Count > 0
                ? report.Reasons
                : new List<string> { Strings.Explain_NoInterfaceChange };

            TxtChangeBlocks.Text = report.ChangeBlocks >= 0
                ? string.Format(Strings.Explain_ChangeBlocks, report.ChangeBlocks)
                : "";

            TxtDirectHeader.Text = string.Format(Strings.Explain_Direct,
                report.Direct.Count);
            IcDirect.ItemsSource = report.Direct.Count > 0
                ? report.Direct
                : new List<string> { Strings.Explain_NobodyDirect };

            TxtIndirectHeader.Text = string.Format(Strings.Explain_Indirect,
                report.Indirect.Count);
            IcIndirect.ItemsSource = report.Indirect.Count > 0
                ? report.Indirect
                : new List<string> { "—" };

            TxtCoverage.Text = report.Coverage;
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
