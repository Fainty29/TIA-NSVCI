using System.Collections.Generic;
using System.Text;

namespace TiaNsvci
{
    // Builds a merged file text from a diff, applying only the SELECTED hunks
    // in a chosen direction.
    //
    // Direction "ToMaster" (Projekt -> Master):
    //   The MASTER (left) is the target. Selected hunks take the PROJECT
    //   (right/Added) lines instead of the master (left/Removed) lines.
    //
    // Direction "ToProject" (Master -> Projekt):
    //   The PROJECT (right) is the target. Selected hunks take the MASTER
    //   (left/Removed) lines instead of the project (right/Added) lines.
    //
    // Unselected hunks keep the target's own version.
    public enum MergeDirection
    {
        ToMaster,   // result should become the new master
        ToProject   // result should become the new project block
    }

    public static class HunkMerger
    {
        // Produce the merged text. 'diff' is the full line diff, 'hunks' the
        // grouped hunks (with IsSelected set), 'direction' which side is target.
        public static string Merge(List<DiffLine> diff, List<DiffHunk> hunks,
            MergeDirection direction)
        {
            var sb = new StringBuilder();

            // Map each diff-line index to the hunk it belongs to (or null).
            var indexToHunk = new Dictionary<int, DiffHunk>();
            foreach (var h in hunks)
            {
                for (int i = h.StartIndex; i <= h.EndIndex; i++)
                {
                    indexToHunk[i] = h;
                }
            }

            for (int i = 0; i < diff.Count; i++)
            {
                DiffLine line = diff[i];

                // Unchanged lines are always kept as-is.
                if (line.Kind == DiffKind.Unchanged)
                {
                    sb.AppendLine(line.Text);
                    continue;
                }

                // Changed line: behavior depends on its hunk's selection
                // and the merge direction.
                DiffHunk hunk = indexToHunk.ContainsKey(i) ? indexToHunk[i] : null;
                bool selected = hunk != null && hunk.IsSelected;

                if (direction == MergeDirection.ToMaster)
                {
                    // Target = master (left). 'Removed' lines ARE the master.
                    // Selected hunk -> take project (Added), drop master (Removed).
                    // Unselected    -> keep master (Removed), drop project (Added).
                    if (selected)
                    {
                        if (line.Kind == DiffKind.Added) sb.AppendLine(line.Text);
                        // Removed (master) is dropped -> replaced by project.
                    }
                    else
                    {
                        if (line.Kind == DiffKind.Removed) sb.AppendLine(line.Text);
                        // Added (project) is dropped -> master kept.
                    }
                }
                else // ToProject
                {
                    // Target = project (right). 'Added' lines ARE the project.
                    // Selected hunk -> take master (Removed), drop project (Added).
                    // Unselected    -> keep project (Added), drop master (Removed).
                    if (selected)
                    {
                        if (line.Kind == DiffKind.Removed) sb.AppendLine(line.Text);
                        // Added (project) dropped -> replaced by master.
                    }
                    else
                    {
                        if (line.Kind == DiffKind.Added) sb.AppendLine(line.Text);
                        // Removed (master) dropped -> project kept.
                    }
                }
            }

            return sb.ToString();
        }
    }
}