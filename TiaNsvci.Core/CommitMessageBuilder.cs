using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TiaNsvci
{
    // Commit message for a "-> Master" take-over: summary line plus the
    // changed and new block names. Moved out of MainWindow (audit F-08).
    public static class CommitMessageBuilder
    {
        // Build a readable commit message from a set of taken-over files,
        // grouped by what happened. Produces e.g.:
        //   "Übernahme: 3 geändert, 1 neu"
        //   ""
        //   "Geändert: Station2, Dosing, FillingCheckArray"
        //   "Neu: SaucePump"
        // The block name is the file name without extension, so SCL/XML/SD
        // all read naturally.
        public static string Build(IEnumerable<CompareResult> takenOver)
        {
            var changed = new List<string>();
            var added = new List<string>();

            foreach (var r in takenOver)
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(
                    r.RelativePath);

                // From the master's perspective: a file only in the project
                // (OnlyInRight) becomes NEW in the master; a differing file
                // (Modified) is a change.
                if (r.Status == CompareStatus.OnlyInRight)
                {
                    added.Add(name);
                }
                else
                {
                    changed.Add(name);
                }
            }

            // De-duplicate (SD blocks have two files -> same base name twice).
            changed = changed.Distinct().OrderBy(s => s).ToList();
            added = added.Distinct().OrderBy(s => s).ToList();

            var summaryParts = new List<string>();
            if (changed.Count > 0)
                summaryParts.Add(string.Format(Strings.Main_Commit_Changed,
                    changed.Count));
            if (added.Count > 0)
                summaryParts.Add(string.Format(Strings.Main_Commit_New,
                    added.Count));

            string summary = summaryParts.Count > 0
                ? string.Join(", ", summaryParts)
                : Strings.Main_Commit_NoChanges;

            var sb = new StringBuilder();
            sb.Append(string.Format(Strings.Main_Commit_Prefix, summary));

            if (changed.Count > 0)
            {
                sb.Append(Environment.NewLine + Environment.NewLine);
                sb.Append(string.Format(Strings.Main_Commit_ChangedList,
                    string.Join(", ", changed)));
            }
            if (added.Count > 0)
            {
                sb.Append(Environment.NewLine);
                sb.Append(string.Format(Strings.Main_Commit_NewList,
                    string.Join(", ", added)));
            }

            return sb.ToString();
        }
    }
}
