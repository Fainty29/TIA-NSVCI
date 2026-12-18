using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TiaNsvci
{
    // Themed message box. Drop-in for MessageBox.Show: same overloads, same
    // MessageBoxResult values, so call sites only swap the class name.
    public static class ThemedMessageBox
    {
        public static MessageBoxResult Show(string text)
        {
            return Show(null, text, "", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(string text, string caption)
        {
            return Show(null, text, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(string text, string caption, MessageBoxButton button)
        {
            return Show(null, text, caption, button, MessageBoxImage.None, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(string text, string caption, MessageBoxButton button,
            MessageBoxImage icon)
        {
            return Show(null, text, caption, button, icon, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(string text, string caption, MessageBoxButton button,
            MessageBoxImage icon, MessageBoxResult defaultResult)
        {
            return Show(null, text, caption, button, icon, defaultResult);
        }

        public static MessageBoxResult Show(Window owner, string text)
        {
            return Show(owner, text, "", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(Window owner, string text, string caption)
        {
            return Show(owner, text, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(Window owner, string text, string caption,
            MessageBoxButton button)
        {
            return Show(owner, text, caption, button, MessageBoxImage.None, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(Window owner, string text, string caption,
            MessageBoxButton button, MessageBoxImage icon)
        {
            return Show(owner, text, caption, button, icon, MessageBoxResult.None);
        }

        public static MessageBoxResult Show(Window owner, string text, string caption,
            MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult)
        {
            System.Windows.Threading.Dispatcher ui = Application.Current != null
                ? Application.Current.Dispatcher : null;

            // No WPF application (very early start-up): fall back to the system box.
            if (ui == null)
            {
                return MessageBox.Show(text, caption, button, icon, defaultResult);
            }

            // Called from a worker thread: show on the UI thread, wait for the answer.
            if (!ui.CheckAccess())
            {
                return (MessageBoxResult)ui.Invoke(new Func<MessageBoxResult>(
                    () => Show(owner, text, caption, button, icon, defaultResult)));
            }

            try
            {
                if (owner == null || !owner.IsLoaded)
                {
                    owner = Application.Current.Windows.OfType<Window>()
                        .FirstOrDefault(w => w.IsActive && w.IsLoaded)
                        ?? (Application.Current.MainWindow != null && Application.Current.MainWindow.IsLoaded
                            ? Application.Current.MainWindow : null);
                }
                var dlg = new MessageDialog(text, caption, button, icon, defaultResult);
                if (owner != null && !ReferenceEquals(owner, dlg))
                {
                    dlg.Owner = owner;
                }
                else
                {
                    dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
                dlg.ShowDialog();
                return dlg.Result;
            }
            catch (InvalidOperationException)
            {
                // Owner not shown yet / being closed: the system box always works.
                return MessageBox.Show(text, caption, button, icon, defaultResult);
            }
        }
    }

    public partial class MessageDialog : Window
    {
        private readonly string _text;
        private readonly MessageBoxResult _closeResult;

        public MessageBoxResult Result { get; private set; }

        public MessageDialog(string text, string caption, MessageBoxButton button,
            MessageBoxImage icon, MessageBoxResult defaultResult)
        {
            InitializeComponent();
            SourceInitialized += (s, e) => DarkTitleBar.Apply(this, ThemeManager.IsDark);

            _text = text ?? "";
            Title = string.IsNullOrEmpty(caption) ? "TIA NSVCI" : caption;
            TxtMessage.Text = _text;
            ApplyGlyph(icon);

            // Closing with X / Esc: the answer that is safe, like System MessageBox.
            switch (button)
            {
                case MessageBoxButton.OK: _closeResult = MessageBoxResult.OK; break;
                case MessageBoxButton.YesNo: _closeResult = MessageBoxResult.No; break;
                default: _closeResult = MessageBoxResult.Cancel; break;
            }
            Result = _closeResult;

            switch (button)
            {
                case MessageBoxButton.OK:
                    AddButton(MessageBoxResult.OK, Strings.Common_Ok, defaultResult, true);
                    break;
                case MessageBoxButton.OKCancel:
                    AddButton(MessageBoxResult.Cancel, Strings.Main_Cancel, defaultResult, false);
                    AddButton(MessageBoxResult.OK, Strings.Common_Ok, defaultResult, true);
                    break;
                case MessageBoxButton.YesNo:
                    // The default answer (blue) always sits last, next to where the
                    // eye ends; a safe default "No" therefore comes after "Yes".
                    if (defaultResult == MessageBoxResult.No)
                    {
                        AddButton(MessageBoxResult.Yes, Strings.Common_Yes, defaultResult, false);
                        AddButton(MessageBoxResult.No, Strings.Common_No, defaultResult, true);
                    }
                    else
                    {
                        AddButton(MessageBoxResult.No, Strings.Common_No, defaultResult, false);
                        AddButton(MessageBoxResult.Yes, Strings.Common_Yes, defaultResult, true);
                    }
                    break;
                case MessageBoxButton.YesNoCancel:
                    AddButton(MessageBoxResult.Cancel, Strings.Main_Cancel, defaultResult, false);
                    if (defaultResult == MessageBoxResult.No)
                    {
                        AddButton(MessageBoxResult.Yes, Strings.Common_Yes, defaultResult, false);
                        AddButton(MessageBoxResult.No, Strings.Common_No, defaultResult, true);
                    }
                    else
                    {
                        AddButton(MessageBoxResult.No, Strings.Common_No, defaultResult, false);
                        AddButton(MessageBoxResult.Yes, Strings.Common_Yes, defaultResult, true);
                    }
                    break;
            }

            // Escape closes with the safe answer, except YesNo (no Cancel there).
            if (button != MessageBoxButton.YesNo)
            {
                PreviewKeyDown += (s, e) =>
                {
                    if (e.Key == Key.Escape) { Close(); e.Handled = true; }
                };
            }
            // Ctrl+C copies the whole text (long diagnostics), like the system box.
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    try { Clipboard.SetText(_text); } catch (System.Runtime.InteropServices.ExternalException) { }
                    e.Handled = true;
                }
            };
        }

        private void ApplyGlyph(MessageBoxImage icon)
        {
            string key; string glyph;
            switch (icon)
            {
                case MessageBoxImage.Error: glyph = "\uE783"; key = "DangerBrush"; break;       // ErrorBadge
                case MessageBoxImage.Warning: glyph = "\uE7BA"; key = "WarningBrush"; break;     // Warning
                case MessageBoxImage.Question: glyph = "\uE897"; key = "AccentBrush"; break;     // Help
                case MessageBoxImage.Information: glyph = "\uE946"; key = "AccentBrush"; break;  // Info
                default: Glyph.Visibility = Visibility.Collapsed; return;
            }
            Glyph.Text = glyph;
            Glyph.SetResourceReference(TextBlock.ForegroundProperty, key);
        }

        private void AddButton(MessageBoxResult result, string label, MessageBoxResult defaultResult, bool primary)
        {
            var btn = new Button { Content = label, MinWidth = 88 };
            if (Footer.Children.Count > 0) btn.Margin = new Thickness(8, 0, 0, 0);

            // The default answer (Enter) is also the visual primary action.
            bool isDefault = defaultResult != MessageBoxResult.None ? defaultResult == result : primary;
            btn.IsDefault = isDefault;
            if (isDefault)
            {
                btn.SetResourceReference(StyleProperty, "PrimaryButton");
                Loaded += (s, e) => btn.Focus();
            }

            btn.Click += (s, e) => { Result = result; Close(); };
            Footer.Children.Add(btn);
        }
    }
}
