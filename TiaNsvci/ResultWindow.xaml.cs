using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TiaNsvci
{
    // Themed result window for "Takeover → Project": a colour-coded status
    // banner, the import + compile signals, the compile errors (if any) and a
    // way into the full log. Pure presentation of an ImportResultView.
    public partial class ResultWindow : Window
    {
        public bool OpenLogRequested { get; private set; }

        public ResultWindow(ImportResultView view)
        {
            InitializeComponent();
            this.SourceInitialized += (s, e) => DarkTitleBar.Apply(this, ThemeManager.IsDark);

            BannerGlyph.Text = GlyphFor(view.Severity);
            BannerGlyph.Foreground = BrushFor(view.Severity);
            BannerHeadline.Text = view.Headline;

            foreach (ResultSignal signal in view.Signals)
            {
                SignalsPanel.Children.Add(BuildSignalRow(signal));
            }

            if (view.ErrorLines.Count > 0)
            {
                ErrorsCard.Visibility = Visibility.Visible;
                foreach (string line in view.ErrorLines)
                {
                    ErrorsPanel.Children.Add(new TextBlock
                    {
                        Text = line,
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 1, 0, 1),
                        Foreground = (Brush)TryFindResource("TextBrush")
                    });
                }
            }

            if (view.MoreInLog)
            {
                FooterNote.Visibility = Visibility.Visible;
            }
        }

        private FrameworkElement BuildSignalRow(ResultSignal signal)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 10)
            };

            row.Children.Add(new TextBlock
            {
                Text = GlyphFor(signal.Severity),
                FontFamily = (FontFamily)TryFindResource("IconFont"),
                FontSize = 14,
                Foreground = BrushFor(signal.Severity),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 10, 0)
            });

            var texts = new StackPanel();
            texts.Children.Add(new TextBlock
            {
                Text = signal.Title,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)TryFindResource("TextBrush")
            });
            if (!string.IsNullOrEmpty(signal.Detail))
            {
                texts.Children.Add(new TextBlock
                {
                    Text = signal.Detail,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                    Foreground = (Brush)TryFindResource("TextSecondaryBrush")
                });
            }
            row.Children.Add(texts);
            return row;
        }

        private Brush BrushFor(ResultSeverity severity)
        {
            string key = severity == ResultSeverity.Ok ? "SuccessBrush"
                : severity == ResultSeverity.Warning ? "WarningBrush"
                : "DangerBrush";
            return (Brush)TryFindResource(key) ?? Brushes.Gray;
        }

        private static string GlyphFor(ResultSeverity severity)
        {
            // Segoe Fluent Icons: CheckMark / Warning / ErrorBadge
            return severity == ResultSeverity.Ok ? "\uE73E"
                : severity == ResultSeverity.Warning ? "\uE7BA"
                : "\uE783";
        }

        private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
        {
            OpenLogRequested = true;
            Close();
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
