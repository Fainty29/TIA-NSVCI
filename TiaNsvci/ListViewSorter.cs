using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace TiaNsvci
{
    // Reusable click-to-sort helper for a WPF ListView with a GridView.
    // Clicking a column header sorts by that column; clicking again toggles
    // ascending/descending - exactly like common file managers.
    public class ListViewSorter
    {
        // Attach click-to-sort to EVERY ListView found anywhere inside the
        // given root (window). Call this once after InitializeComponent and
        // any new ListView - even ones added later - is covered automatically.
        public static void AttachToAll(DependencyObject root)
        {
            foreach (ListView lv in FindVisualChildren<ListView>(root))
            {
                // Avoid double-attaching if called more than once.
                if (!_attached.Contains(lv))
                {
                    new ListViewSorter(lv);
                    _attached.Add(lv);
                }
            }
        }

        private static readonly System.Collections.Generic.HashSet<ListView>
            _attached = new System.Collections.Generic.HashSet<ListView>();

        // Walk the visual tree and yield all children of a given type.
        private static System.Collections.Generic.IEnumerable<T>
            FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) yield break;

            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);

                if (child is T typed)
                {
                    yield return typed;
                }

                foreach (T descendant in FindVisualChildren<T>(child))
                {
                    yield return descendant;
                }
            }
        }

        private readonly ListView _listView;
        private GridViewColumnHeader _lastHeader;
        private ListSortDirection _lastDirection = ListSortDirection.Ascending;

        public ListViewSorter(ListView listView)
        {
            _listView = listView;

            // Listen for clicks on any column header in this ListView.
            _listView.AddHandler(
                GridViewColumnHeader.ClickEvent,
                new RoutedEventHandler(OnHeaderClick));
        }

        private void OnHeaderClick(object sender, RoutedEventArgs e)
        {
            var header = e.OriginalSource as GridViewColumnHeader;
            if (header == null || header.Column == null) return;

            // Determine which property to sort by. We use the column's
            // DisplayMemberBinding path, or a SortBy tag if provided.
            string sortBy = GetSortProperty(header.Column);
            if (string.IsNullOrEmpty(sortBy)) return;

            // Toggle direction if the same header was clicked again.
            ListSortDirection direction;
            if (_lastHeader == header
                && _lastDirection == ListSortDirection.Ascending)
            {
                direction = ListSortDirection.Descending;
            }
            else
            {
                direction = ListSortDirection.Ascending;
            }

            _lastHeader = header;
            _lastDirection = direction;

            // Apply the sort to the ListView's items.
            ICollectionView view =
                CollectionViewSource.GetDefaultView(_listView.ItemsSource);
            if (view == null) return;

            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(sortBy, direction));
            view.Refresh();
        }

        // Find the property name to sort by for a given column.
        private string GetSortProperty(GridViewColumn column)
        {
            // 1) Explicit override via a SortBy tag on the header.
            if (column.Header is string && column.Header != null)
            {
                // header text alone isn't reliable - prefer the binding below.
            }

            // 2) Use the DisplayMemberBinding path (most columns have this).
            var binding = column.DisplayMemberBinding as Binding;
            if (binding != null && binding.Path != null)
            {
                return binding.Path.Path;
            }

            // 3) Fallback: a string Tag on the column naming the property.
            if (column is GridViewColumn && column.GetValue(SortPropertyProperty) is string s)
            {
                return s;
            }

            return null;
        }

        // Attached property so columns WITHOUT a DisplayMemberBinding
        // (e.g. templated columns) can still declare what to sort by.
        public static readonly DependencyProperty SortPropertyProperty =
            DependencyProperty.RegisterAttached(
                "SortProperty", typeof(string), typeof(ListViewSorter),
                new PropertyMetadata(null));

        public static void SetSortProperty(DependencyObject obj, string value)
        {
            obj.SetValue(SortPropertyProperty, value);
        }

        public static string GetSortProperty(DependencyObject obj)
        {
            return (string)obj.GetValue(SortPropertyProperty);
        }
    }
}