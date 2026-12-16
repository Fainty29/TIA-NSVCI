using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaNsvci
{
    public enum CompareStatus
    {
        Identical,
        Modified,
        OnlyInLeft,
        OnlyInRight
    }

    // For a "Modified" file: on which side did the change originate, measured
    // against a common baseline (the master repo's git HEAD). A plain two-folder
    // diff cannot tell this - it only sees that the two current versions differ.
    // None = not classified (e.g. two-folder compare with no git baseline).
    public enum ChangeOrigin
    {
        None,
        Master,
        Project,
        Both
    }

    public class CompareResult : INotifyPropertyChanged
    {
        public string RelativePath { get; set; }
        public CompareStatus Status { get; set; }
        public string LeftFullPath { get; set; }
        public string RightFullPath { get; set; }

        // Where a "Modified" change came from (Master vs Project), if known.
        public ChangeOrigin Origin { get; set; } = ChangeOrigin.None;

        // Number of separate change blocks (diff hunks) for a "Modified" text
        // file. Null = not applicable (identical / one-sided / binary) or not
        // computed. Mirrors the "N Block(e) mit Änderungen" of the diff view.
        public int? ChangeBlocks { get; set; }

        // Column display: the block count for modified files, else empty.
        public string ChangeBlocksText
        {
            get { return ChangeBlocks.HasValue ? ChangeBlocks.Value.ToString() : ""; }
        }

        // ---- Blast-radius severity (Modified rows) ---------------------
        // How dangerous this change is for the objects that depend on it.
        // None for identical / one-sided / unclassified rows. Set during the
        // compare enrichment pass by ChangeSeverity_Engine.
        public ChangeSeverity Severity { get; set; } = ChangeSeverity.None;

        // Numeric rank for sorting (higher = more severe). Bound by the Risiko
        // column's SortProperty so a header click orders rows by danger.
        public int SeverityRank { get { return (int)Severity; } }

        public string SeverityText
        {
            get
            {
                switch (Severity)
                {
                    case ChangeSeverity.HmiBreaking: return Strings.Severity_HmiBreaking;
                    case ChangeSeverity.Breaking:    return Strings.Severity_Breaking;
                    case ChangeSeverity.Additive:    return Strings.Severity_Additive;
                    case ChangeSeverity.Behavioral:  return Strings.Severity_Behavioral;
                    case ChangeSeverity.Cosmetic:    return Strings.Severity_Cosmetic;
                    default:                         return "";
                }
            }
        }

        // Badge colour lives in the WPF app (SeverityPalette), so this class
        // stays UI-free for the nsvci CLI.

        // Checkbox state in the compare list (for selective take-over).
        // INotifyPropertyChanged so a "select all" from code updates the bound
        // row checkboxes, not just user clicks.
        private bool _isSelected;
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this,
                        new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public string StatusText
        {
            get
            {
                switch (Status)
                {
                    case CompareStatus.Identical: return Strings.Status_Identical;
                    case CompareStatus.Modified:
                        switch (Origin)
                        {
                            case ChangeOrigin.Master:  return Strings.Status_ChangedMaster;
                            case ChangeOrigin.Project: return Strings.Status_ChangedProject;
                            case ChangeOrigin.Both:    return Strings.Status_ChangedBoth;
                            default:                   return Strings.Status_Changed;
                        }
                    case CompareStatus.OnlyInLeft: return Strings.Status_OnlyInMaster;
                    case CompareStatus.OnlyInRight: return Strings.Status_OnlyInProject;
                    default: return "?";
                }
            }
        }
    }

    public class FolderComparer
    {
        // -------------------------------------------------------------------
        // Central encoding policy for ALL text block files (.scl / .xml).
        //
        // Why this exists: TIA Openness writes SCL via GenerateSource as
        // UTF-8 WITHOUT a BOM. .NET Framework's File.ReadAllText(path) only
        // detects UTF-8 reliably when a BOM is present; without one it falls
        // back to the system code page (Windows-1252 on German systems),
        // which turns the UTF-8 bytes of "ä" (0xC3 0xA4) into "Ã¤". That is
        // the mojibake seen in the diff/merge. Every read and write of a
        // text block file MUST go through these members so the whole chain
        // stays UTF-8 end to end.
        //
        // ReadEncoding: UTF-8, throws on invalid bytes so we fail loud
        //   instead of silently corrupting. Honors a BOM if present.
        // WriteEncoding: UTF-8 WITHOUT BOM, matching what Openness emits,
        //   so a re-import does not trip over an unexpected BOM.
        // -------------------------------------------------------------------
        public static readonly Encoding ReadEncoding =
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false,
                             throwOnInvalidBytes: true);

        public static readonly Encoding WriteEncoding =
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false,
                             throwOnInvalidBytes: false);

        // Read a text block file with the project's UTF-8 policy.
        // detectEncodingFromByteOrderMarks: true honors a BOM if the file
        // happens to have one, otherwise the UTF-8 encoding above applies.
        public static string ReadTextFile(string path)
        {
            using (var reader = new StreamReader(
                path, ReadEncoding, detectEncodingFromByteOrderMarks: true))
            {
                return reader.ReadToEnd();
            }
        }

        // Write a text block file with the project's UTF-8 (no BOM) policy.
        public static void WriteTextFile(string path, string content)
        {
            File.WriteAllText(path, content, WriteEncoding);
        }

        // Patterns of relative paths to ignore (e.g. ".git", "*.bak").
        // Matched case-insensitively against each relative path and its
        // path segments. Empty list = compare everything.
        private readonly List<string> _ignorePatterns;

        public FolderComparer(List<string> ignorePatterns = null)
        {
            _ignorePatterns = ignorePatterns ?? new List<string>();
        }

        public List<CompareResult> Compare(string leftRoot, string rightRoot)
        {
            var results = new List<CompareResult>();

            var leftFiles = GetRelativeFiles(leftRoot);
            var rightFiles = GetRelativeFiles(rightRoot);

            var allPaths = new HashSet<string>(
                leftFiles.Keys, StringComparer.OrdinalIgnoreCase);
            allPaths.UnionWith(rightFiles.Keys);

            foreach (string rel in allPaths.OrderBy(p => p))
            {
                // Skip anything matching an ignore pattern.
                if (IsIgnored(rel)) continue;

                bool inLeft = leftFiles.ContainsKey(rel);
                bool inRight = rightFiles.ContainsKey(rel);

                var result = new CompareResult { RelativePath = rel };

                if (inLeft && inRight)
                {
                    result.LeftFullPath = leftFiles[rel];
                    result.RightFullPath = rightFiles[rel];

                    string hashLeft = ComputeNormalizedHash(result.LeftFullPath);
                    string hashRight = ComputeNormalizedHash(result.RightFullPath);

                    result.Status = (hashLeft == hashRight)
                        ? CompareStatus.Identical
                        : CompareStatus.Modified;
                }
                else if (inLeft)
                {
                    result.LeftFullPath = leftFiles[rel];
                    result.Status = CompareStatus.OnlyInLeft;
                }
                else
                {
                    result.RightFullPath = rightFiles[rel];
                    result.Status = CompareStatus.OnlyInRight;
                }

                results.Add(result);
            }

            return results;
        }

        // Returns true if the relative path should be ignored.
        private bool IsIgnored(string relativePath)
        {
            // Split into path segments so a pattern like ".git" matches the
            // folder anywhere in the path (e.g. ".git\objects\...").
            string[] segments = relativePath.Split(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            foreach (string pattern in _ignorePatterns)
            {
                string p = pattern.Trim();
                if (p.Length == 0) continue;

                // a) Whole relative path matches the wildcard pattern.
                if (WildcardMatch(relativePath, p)) return true;

                // b) Any single segment matches (folder or file name).
                foreach (string seg in segments)
                {
                    if (WildcardMatch(seg, p)) return true;
                }
            }
            return false;
        }

        // Simple wildcard match supporting * and ?, case-insensitive.
        private bool WildcardMatch(string text, string pattern)
        {
            // Convert the wildcard pattern to a regex.
            string regex = "^" + System.Text.RegularExpressions.Regex
                .Escape(pattern)
                .Replace("\\*", ".*")
                .Replace("\\?", ".") + "$";

            return System.Text.RegularExpressions.Regex.IsMatch(
                text, regex,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private static readonly HashSet<string> ExportedExts = new HashSet<string>(
            new[] { ".scl", ".xml", ".s7dcl", ".s7res", ".xlsx", ".xls" },
            StringComparer.OrdinalIgnoreCase);

        private Dictionary<string, string> GetRelativeFiles(string root)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(root)) return map;

            foreach (string fullPath in Directory.GetFiles(root, "*.*",
                SearchOption.AllDirectories))
            {
                // Only the file types the TIA export writes. Docs, scripts,
                // images, tool folders etc. in the master repo are never
                // exported, so they would always show as "only in master".
                if (!ExportedExts.Contains(Path.GetExtension(fullPath))) continue;
                string rel = fullPath.Substring(root.Length)
                    .TrimStart(Path.DirectorySeparatorChar);
                map[rel] = fullPath;
            }
            return map;
        }

        // Hash of the NORMALIZED content - volatile parts (like the export
        // timestamp in XML) are removed first so that re-exporting the same
        // unchanged block does not look "modified".
        //
        // Excel text lists (.xlsx) are hashed over their EXTRACTED TEXT, not
        // their raw bytes. An .xlsx is a ZIP that embeds a creation timestamp
        // and other volatile metadata, so a re-export of identical content
        // produces different bytes every time - which made the compare report
        // "modified" while the diff (which also uses the extracted text)
        // showed nothing. Hashing the extracted text keeps both consistent.
        //
        // True binaries with no meaningful text view (.zapNN) stay raw.
        private string ComputeNormalizedHash(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();

            // Excel: hash the extracted text content (same view as the diff).
            if (ext == ".xlsx" || ext == ".xls")
            {
                string xlsxText;
                try
                {
                    xlsxText = XlsxTextExtractor.ToText(path);
                }
                catch
                {
                    // If extraction fails, fall back to raw bytes rather than
                    // crashing the whole comparison.
                    using (var sha = SHA256.Create())
                    using (var stream = File.OpenRead(path))
                    {
                        return BitConverter.ToString(sha.ComputeHash(stream));
                    }
                }

                xlsxText = Normalize(xlsxText);
                using (var sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(
                        Encoding.UTF8.GetBytes(xlsxText));
                    return BitConverter.ToString(hash);
                }
            }

            // True binary archives: hash raw bytes.
            if (ArchiveExtension.IsArchive(ext))
            {
                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(path))
                {
                    return BitConverter.ToString(sha.ComputeHash(stream));
                }
            }

            // Text formats: normalize first (strip timestamp, line endings).
            string content = ReadTextFile(path);
            content = Normalize(content);

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(content));
                return BitConverter.ToString(hash);
            }
        }

        // Public so the diff view can show the same normalized text.
        // Used both for hash-based "identical / modified" decision AND by the
        // diff view, so a file that hashes as identical also shows no lines
        // as changed in the diff view - the two views cannot disagree.
        public static string Normalize(string content)
        {
            // Remove the export timestamp: <Created>...</Created>
            content = Regex.Replace(content,
                @"<Created>.*?</Created>", "<Created/>",
                RegexOptions.IgnoreCase);

            // Normalize line endings so CRLF vs LF never counts as a change.
            content = content.Replace("\r\n", "\n").Replace("\r", "\n");

            // Strip leading and trailing whitespace on every line.
            // TIA reformats whitespace on every import/re-export round-trip:
            // it strips trailing spaces, adds an extra leading space to code
            // inside BEGIN, and converts tabs per the editor setting. Without
            // this normalization every touched file would show as "modified"
            // purely because of TIA's formatter. Only per-line boundaries are
            // trimmed - internal whitespace (spacing between tokens, alignment
            // inside multi-line calls) stays intact so real semantic edits
            // remain visible.
            string[] lines = content.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                lines[i] = lines[i].Trim();
            }
            content = string.Join("\n", lines);

            return content;
        }
    }
}