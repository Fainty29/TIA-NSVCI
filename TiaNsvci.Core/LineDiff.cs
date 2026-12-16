using System;
using System.Collections.Generic;

namespace TiaNsvci
{
    public enum DiffKind
    {
        Unchanged,
        Added,      // only in right (new)
        Removed     // only in left (old)
    }

    public class DiffLine
    {
        public DiffKind Kind { get; set; }
        public string Text { get; set; }
    }

    // A hunk is a contiguous block of changed lines (Added/Removed),
    // bounded by unchanged lines. Used for block-wise take-over.
    public class DiffHunk
    {
        // Index range (into the full diff line list) this hunk covers.
        public int StartIndex { get; set; }
        public int EndIndex { get; set; }   // inclusive

        // The lines of this hunk (Removed = left/master, Added = right/project).
        public List<DiffLine> Lines { get; set; } = new List<DiffLine>();

        // For the GUI / selection.
        public int HunkNumber { get; set; }
        public bool IsSelected { get; set; }

        // A short preview of the change for labels.
        public string Preview
        {
            get
            {
                foreach (var l in Lines)
                {
                    if (l.Kind != DiffKind.Unchanged)
                    {
                        string t = l.Text.Trim();
                        if (t.Length > 60) t = t.Substring(0, 60) + "...";
                        return t;
                    }
                }
                return Strings.Diff_ChangeFallback;
            }
        }
    }

    // Simple line-based diff. Uses LCS, but first trims the common prefix and
    // suffix so the expensive O(n*m) table only covers the genuinely changed
    // middle section. For source files (where edits are usually localized)
    // this keeps memory tiny even for large blocks. A hard cell limit guards
    // against pathological cases instead of throwing OutOfMemoryException.
    public static class LineDiff
    {
        // Maximum LCS table cells (rows * cols) we are willing to allocate.
        // 8 million ints ~= 32 MB. Beyond this we fall back to a coarse diff
        // rather than risk an OutOfMemoryException.
        private const long MaxLcsCells = 8_000_000L;

        public static List<DiffLine> Diff(string leftText, string rightText)
        {
            string[] left = SplitLines(leftText);
            string[] right = SplitLines(rightText);

            var result = new List<DiffLine>();

            // 1) Common prefix: identical leading lines need no LCS.
            int start = 0;
            int leftEnd = left.Length;
            int rightEnd = right.Length;

            while (start < leftEnd && start < rightEnd
                   && left[start] == right[start])
            {
                result.Add(new DiffLine
                {
                    Kind = DiffKind.Unchanged,
                    Text = left[start]
                });
                start++;
            }

            // 2) Common suffix: identical trailing lines need no LCS either.
            var suffix = new List<DiffLine>();
            while (leftEnd > start && rightEnd > start
                   && left[leftEnd - 1] == right[rightEnd - 1])
            {
                suffix.Add(new DiffLine
                {
                    Kind = DiffKind.Unchanged,
                    Text = left[leftEnd - 1]
                });
                leftEnd--;
                rightEnd--;
            }
            suffix.Reverse();

            // 3) Diff only the middle section.
            int n = leftEnd - start;
            int m = rightEnd - start;

            if ((long)(n + 1) * (m + 1) > MaxLcsCells)
            {
                // Too large for an LCS table: fall back to a coarse diff that
                // lists the middle as removed-then-added. Uses no big table.
                for (int i = start; i < leftEnd; i++)
                {
                    result.Add(new DiffLine
                    {
                        Kind = DiffKind.Removed,
                        Text = left[i]
                    });
                }
                for (int j = start; j < rightEnd; j++)
                {
                    result.Add(new DiffLine
                    {
                        Kind = DiffKind.Added,
                        Text = right[j]
                    });
                }
            }
            else
            {
                DiffMiddleLcs(left, right, start, leftEnd, rightEnd, result);
            }

            // 4) Append the common suffix.
            result.AddRange(suffix);
            return result;
        }

        // Classic LCS over the trimmed middle: left[start..leftEnd),
        // right[start..rightEnd). Appends its result onto 'result'.
        private static void DiffMiddleLcs(string[] left, string[] right,
            int start, int leftEnd, int rightEnd, List<DiffLine> result)
        {
            int n = leftEnd - start;
            int m = rightEnd - start;

            if (n == 0 && m == 0) return;

            // Build the LCS table only for the middle, using local indices.
            int[,] lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = m - 1; j >= 0; j--)
                {
                    if (left[start + i] == right[start + j])
                        lcs[i, j] = lcs[i + 1, j + 1] + 1;
                    else
                        lcs[i, j] = Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
                }
            }

            int x = 0, y = 0;
            while (x < n && y < m)
            {
                if (left[start + x] == right[start + y])
                {
                    result.Add(new DiffLine
                    {
                        Kind = DiffKind.Unchanged,
                        Text = left[start + x]
                    });
                    x++; y++;
                }
                else if (lcs[x + 1, y] >= lcs[x, y + 1])
                {
                    result.Add(new DiffLine
                    {
                        Kind = DiffKind.Removed,
                        Text = left[start + x]
                    });
                    x++;
                }
                else
                {
                    result.Add(new DiffLine
                    {
                        Kind = DiffKind.Added,
                        Text = right[start + y]
                    });
                    y++;
                }
            }
            while (x < n)
            {
                result.Add(new DiffLine
                {
                    Kind = DiffKind.Removed,
                    Text = left[start + x]
                });
                x++;
            }
            while (y < m)
            {
                result.Add(new DiffLine
                {
                    Kind = DiffKind.Added,
                    Text = right[start + y]
                });
                y++;
            }
        }

        private static string[] SplitLines(string text)
        {
            if (text == null) return new string[0];
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");
            return text.Split('\n');
        }

        // Group a diff line list into hunks: each hunk is a run of one or
        // more changed lines (Added/Removed) surrounded by unchanged lines.
        public static List<DiffHunk> GroupIntoHunks(List<DiffLine> diff)
        {
            var hunks = new List<DiffHunk>();
            DiffHunk current = null;
            int hunkNo = 0;

            for (int i = 0; i < diff.Count; i++)
            {
                if (diff[i].Kind != DiffKind.Unchanged)
                {
                    // Start a new hunk if we're not already in one.
                    if (current == null)
                    {
                        hunkNo++;
                        current = new DiffHunk
                        {
                            StartIndex = i,
                            HunkNumber = hunkNo
                        };
                    }
                    current.Lines.Add(diff[i]);
                    current.EndIndex = i;
                }
                else
                {
                    // Unchanged line closes the current hunk (if any).
                    if (current != null)
                    {
                        hunks.Add(current);
                        current = null;
                    }
                }
            }

            // Close a hunk that runs to the end.
            if (current != null)
            {
                hunks.Add(current);
            }

            return hunks;
        }
    }
}