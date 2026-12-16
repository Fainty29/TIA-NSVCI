using System.Windows.Media;

namespace TiaNsvci
{
    // Fixed badge colours for the severity column, chosen to stay legible on
    // both the dark and light themes: the badge carries its own background and
    // white text sits on top, so no theme-dependent foreground is needed.
    // Moved here from FolderComparer.cs so the core stays free of WPF.
    internal static class SeverityPalette
    {
        private static readonly Brush Hmi        = Frozen(0xC6, 0x28, 0x28); // deep red
        private static readonly Brush Breaking   = Frozen(0xE6, 0x51, 0x00); // deep orange
        private static readonly Brush Additive   = Frozen(0xB8, 0x86, 0x0B); // dark goldenrod
        private static readonly Brush Behavioral = Frozen(0x54, 0x6E, 0x7A); // slate
        private static readonly Brush Cosmetic   = Frozen(0x75, 0x75, 0x75); // gray

        public static Brush For(ChangeSeverity s)
        {
            switch (s)
            {
                case ChangeSeverity.HmiBreaking: return Hmi;
                case ChangeSeverity.Breaking:    return Breaking;
                case ChangeSeverity.Additive:    return Additive;
                case ChangeSeverity.Behavioral:  return Behavioral;
                case ChangeSeverity.Cosmetic:    return Cosmetic;
                default:                         return Brushes.Transparent;
            }
        }

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();   // frozen = shareable across the UI thread, no leak
            return brush;
        }
    }
}
