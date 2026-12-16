using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TiaNsvci
{
    // One tracked feature (a button, tab, or window).
    public class UsageEntry
    {
        public int Count { get; set; }
        public string LastUsed { get; set; }   // "yyyy-MM-dd HH:mm"
    }

    // Root object persisted as UsageStats.json next to the EXE.
    public class UsageData
    {
        public int SchemaVersion { get; set; }
        public string FirstRecorded { get; set; }
        public Dictionary<string, UsageEntry> Entries { get; set; }
    }

    // App-wide, purely LOCAL usage statistics: which buttons, tabs and
    // windows actually get used - and which never do. Basis for deciding
    // what to improve and what to remove.
    //
    // Instead of instrumenting every handler by hand, ONE set of WPF class
    // handlers counts every Button click, TabControl switch and Window open
    // in the whole app - including windows and buttons added in the future.
    // Nothing leaves the machine; the JSON file is human-readable.
    public static class UsageTracker
    {
        private static UsageData _data;
        private static bool _hooked;

        private static string FilePath
        {
            get
            {
                return Path.Combine(AppPaths.DataDir,
                    "UsageStats.json");
            }
        }

        // Call once at startup (MainWindow ctor). Registers the global
        // class handlers.
        public static void RegisterGlobalHooks()
        {
            if (_hooked) return;
            _hooked = true;

            EnsureLoaded();

            // Every Button click anywhere in the app.
            EventManager.RegisterClassHandler(typeof(Button),
                Button.ClickEvent,
                new RoutedEventHandler(OnAnyButtonClick),
                true);

            // Every menu entry (the "Weitere"/"Verwaltung" menus). Named items
            // keep the "Button: <Name>" key they had as buttons, so the
            // statistics continue across the move into a menu.
            EventManager.RegisterClassHandler(typeof(MenuItem),
                MenuItem.ClickEvent,
                new RoutedEventHandler(OnAnyMenuItemClick),
                true);

            // Every tab switch on any TabControl.
            EventManager.RegisterClassHandler(typeof(TabControl),
                Selector.SelectionChangedEvent,
                new SelectionChangedEventHandler(OnAnyTabChanged),
                true);

            // Every window shown (MainWindow counts as an app start).
            EventManager.RegisterClassHandler(typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(OnAnyWindowLoaded),
                true);
        }

        private static void OnAnyButtonClick(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;

            string key = !string.IsNullOrEmpty(btn.Name)
                ? btn.Name
                : (btn.Content as string);
            if (string.IsNullOrEmpty(key)) return;

            Track("Button: " + key);
        }

        private static void OnAnyMenuItemClick(object sender, RoutedEventArgs e)
        {
            var mi = sender as MenuItem;
            // Click bubbles up through parent items - count the source only.
            if (mi == null || !ReferenceEquals(e.OriginalSource, mi)) return;

            string key = !string.IsNullOrEmpty(mi.Name)
                ? "Button: " + mi.Name
                : "Menü: " + (mi.Header as string);
            if (key.EndsWith(": ")) return;

            Track(key);
        }

        private static void OnAnyTabChanged(object sender,
            SelectionChangedEventArgs e)
        {
            // SelectionChanged bubbles (e.g. from a ComboBox inside a tab) -
            // only count events that originate from the TabControl itself.
            var tc = sender as TabControl;
            if (tc == null || !ReferenceEquals(e.Source, tc)) return;

            // Headers are icon+text panels since the sidebar redesign, so a
            // plain string header is rare - the TabItem's Tag carries the name.
            var item = tc.SelectedItem as TabItem;
            string header = item == null ? null
                : (item.Header as string) ?? (item.Tag as string);
            if (string.IsNullOrEmpty(header)) return;

            Track("Tab: " + header);
        }

        private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
        {
            var win = sender as Window;
            if (win == null) return;

            // Skip anonymous helper dialogs built in code (plain Window).
            if (win.GetType() == typeof(Window)) return;

            Track("Fenster: " + win.GetType().Name);
        }

        // Count one use of the given key and persist immediately (the file
        // is tiny and clicks happen at human speed - no I/O concern).
        public static void Track(string key)
        {
            try
            {
                EnsureLoaded();

                UsageEntry entry;
                if (!_data.Entries.TryGetValue(key, out entry))
                {
                    entry = new UsageEntry();
                    _data.Entries[key] = entry;
                }
                entry.Count++;
                entry.LastUsed = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

                Save();
            }
            catch
            {
                // Statistics must never break the tool.
            }
        }

        // Human-readable report: most used first, then a section listing
        // known-but-never-used buttons (candidates for removal).
        public static string BuildReport(IEnumerable<string> knownButtonNames)
        {
            EnsureLoaded();

            var sb = new StringBuilder();
            sb.AppendLine(Strings.Usage_ReportTitle);
            sb.AppendLine(string.Format(Strings.Usage_Since,
                _data.FirstRecorded ?? "-"));
            sb.AppendLine();

            sb.AppendLine(Strings.Usage_UsedHeader);
            foreach (var kv in _data.Entries
                .OrderByDescending(k => k.Value.Count))
            {
                sb.AppendLine("   " + kv.Value.Count.ToString().PadLeft(6)
                    + "×  " + kv.Key + "   "
                    + string.Format(Strings.Usage_LastUsed, kv.Value.LastUsed));
            }

            var used = new HashSet<string>(
                _data.Entries.Keys
                    .Where(k => k.StartsWith("Button: "))
                    .Select(k => k.Substring("Button: ".Length)),
                StringComparer.Ordinal);

            var never = knownButtonNames
                .Where(n => !string.IsNullOrEmpty(n) && !used.Contains(n))
                .OrderBy(n => n)
                .ToList();

            sb.AppendLine();
            sb.AppendLine(Strings.Usage_NeverHeader);
            if (never.Count == 0)
            {
                sb.AppendLine("   " + Strings.Usage_NeverNone);
            }
            foreach (string n in never)
            {
                sb.AppendLine("   " + n);
            }

            sb.AppendLine();
            sb.AppendLine(string.Format(Strings.Usage_File, FilePath));
            return sb.ToString();
        }

        private static void EnsureLoaded()
        {
            if (_data != null) return;

            try
            {
                if (File.Exists(FilePath))
                {
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var ser = new DataContractJsonSerializer(
                            typeof(UsageData),
                            new DataContractJsonSerializerSettings
                            {
                                UseSimpleDictionaryFormat = true
                            });
                        _data = (UsageData)ser.ReadObject(fs);
                    }
                }
            }
            catch
            {
                _data = null;  // unreadable -> start fresh below
            }

            if (_data == null)
            {
                _data = new UsageData();
            }
            if (_data.SchemaVersion <= 0) _data.SchemaVersion = 1;
            if (_data.Entries == null)
            {
                _data.Entries = new Dictionary<string, UsageEntry>(
                    StringComparer.Ordinal);
            }
            if (string.IsNullOrEmpty(_data.FirstRecorded))
            {
                _data.FirstRecorded =
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
        }

        private static void Save()
        {
            var ser = new DataContractJsonSerializer(typeof(UsageData),
                new DataContractJsonSerializerSettings
                {
                    UseSimpleDictionaryFormat = true
                });

            using (var fs = File.Create(FilePath))
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(
                fs, Encoding.UTF8, true, true, "  "))
            {
                ser.WriteObject(writer, _data);
                writer.Flush();
            }
        }
    }
}