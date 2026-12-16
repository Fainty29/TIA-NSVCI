using System;
using System.Linq;
using System.Windows;

namespace TiaNsvci
{
    public enum AppTheme
    {
        Dark,
        Light
    }

    // Switches the application theme at runtime by swapping the merged
    // resource dictionary. Both theme files define the SAME resource keys,
    // so all DynamicResource references update automatically.
    public static class ThemeManager
    {
        public static AppTheme Current { get; private set; } = AppTheme.Dark;

        // Apply a theme by replacing the theme dictionary in App.Resources.
        public static void Apply(AppTheme theme)
        {
            Current = theme;

            string source = (theme == AppTheme.Dark)
                ? "DarkTheme.xaml"
                : "LightTheme.xaml";

            // Use the full pack URI so the dictionary is found at RUNTIME,
            // not just in the designer. A bare relative path often fails to
            // resolve when the app actually runs. The theme files live in the
            // "Theme" subfolder.
            string packUri =
                "pack://application:,,,/TiaNsvci;component/Theme/" + source;

            var dicts = Application.Current.Resources.MergedDictionaries;

            // Remove any previously loaded theme dictionary.
            var existing = dicts.FirstOrDefault(d =>
                d.Source != null &&
                (d.Source.OriginalString.EndsWith("DarkTheme.xaml")
                 || d.Source.OriginalString.EndsWith("LightTheme.xaml")));

            if (existing != null)
            {
                dicts.Remove(existing);
            }

            // Add the new theme dictionary.
            var newDict = new ResourceDictionary
            {
                Source = new Uri(packUri, UriKind.Absolute)
            };
            dicts.Add(newDict);
        }

        // Diff colors depend on the active theme - the diff window asks here.
        public static bool IsDark
        {
            get { return Current == AppTheme.Dark; }
        }
    }
}