using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaNsvci
{
    // Turns a compile result into grouped, legible log lines: errors first,
    // then warnings with identical texts collapsed to one entry per distinct
    // description (count + the owners/line numbers where it occurred).
    public static class CompileLogFormatter
    {
        public static List<string> Format(CompileOutcome compile)
        {
            var lines = new List<string>();
            if (compile == null)
            {
                return lines;
            }

            var errors = compile.Messages
                .Where(m => m.State == "Error").ToList();
            var warnings = compile.Messages
                .Where(m => m.State == "Warning").ToList();

            if (errors.Count > 0)
            {
                lines.Add(string.Format(Strings.CompileLog_Errors, errors.Count));
                foreach (var m in errors)
                {
                    lines.Add("  " + m.Path);
                    lines.Add("    " + m.Description);
                }
            }

            if (warnings.Count > 0)
            {
                if (errors.Count > 0)
                {
                    lines.Add("");
                }
                lines.Add(string.Format(Strings.CompileLog_Warnings, warnings.Count));

                // Group by description text, keeping first-seen order.
                foreach (var byDesc in GroupStable(warnings, m => m.Description))
                {
                    lines.Add("  " + byDesc.Count + "×  " + byDesc.Key);

                    // Within a description, group by owner (path minus a
                    // trailing numeric segment) and collect its line numbers.
                    foreach (var owner in GroupStable(byDesc.Items, OwnerOf))
                    {
                        var numbers = owner.Items
                            .Select(LineNumberOf)
                            .Where(n => n != null)
                            .ToList();
                        if (numbers.Count > 0)
                        {
                            lines.Add("    " + string.Format(Strings.CompileLog_OwnerLines,
                                owner.Key, string.Join(", ", numbers)));
                        }
                        else
                        {
                            lines.Add("    " + owner.Key);
                        }
                    }
                }
            }

            return lines;
        }

        // Owner = the message path with a trailing " > <digits>" segment
        // removed; if the last segment is not purely numeric, the whole path.
        private static string OwnerOf(CompileMessage m)
        {
            string[] parts = (m.Path ?? "").Split(
                new[] { " > " }, StringSplitOptions.None);
            if (parts.Length > 1 && IsNumeric(parts[parts.Length - 1]))
            {
                return string.Join(" > ", parts.Take(parts.Length - 1));
            }
            return m.Path ?? "";
        }

        // The trailing numeric segment of a path, or null when there is none.
        private static string LineNumberOf(CompileMessage m)
        {
            string[] parts = (m.Path ?? "").Split(
                new[] { " > " }, StringSplitOptions.None);
            string last = parts.Length > 0 ? parts[parts.Length - 1] : "";
            return parts.Length > 1 && IsNumeric(last) ? last.Trim() : null;
        }

        private static bool IsNumeric(string s)
        {
            int dummy;
            return int.TryParse((s ?? "").Trim(), out dummy);
        }

        private sealed class Grouped<T>
        {
            public string Key;
            public List<T> Items = new List<T>();
            public int Count { get { return Items.Count; } }
        }

        // Group by a string key while preserving first-seen key order (unlike
        // LINQ GroupBy, this is explicit and stable across runtimes).
        private static List<Grouped<T>> GroupStable<T>(
            IEnumerable<T> source, Func<T, string> keyOf)
        {
            var order = new List<Grouped<T>>();
            var index = new Dictionary<string, Grouped<T>>();
            foreach (T item in source)
            {
                string key = keyOf(item) ?? "";
                Grouped<T> g;
                if (!index.TryGetValue(key, out g))
                {
                    g = new Grouped<T> { Key = key };
                    index[key] = g;
                    order.Add(g);
                }
                g.Items.Add(item);
            }
            return order;
        }
    }
}
