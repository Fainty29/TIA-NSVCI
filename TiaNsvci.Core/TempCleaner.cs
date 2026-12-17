using System;
using System.IO;

namespace TiaNsvci
{
    // Removes leftover temporary files/folders created by this tool in
    // earlier sessions (e.g. after a crash where the Closed event never ran).
    //
    // NOT a single-instance tool: the nsvci CLI runs next to the GUI, and a
    // second GUI may be open. Their temp folders (compare exports, the GUI's
    // kept export, merge staging) can be in use right now, so folders are
    // only removed once they are older than FolderMaxAge (audit F-12).
    // TiaNsvci_RootBackup_* is never touched: it is kept on purpose after a
    // failed restore (see BlockImporter).
    public static class TempCleaner
    {
        // Prefixes the tool uses for its temp artifacts. Each also exists with
        // the legacy TiaMasterTool_ prefix so leftovers of the old tool are removed.
        private static readonly string[] CompareFolderPrefixes = { "TiaNsvci_Compare_", "TiaMasterTool_Compare_" };
        private static readonly string[] MergeFolderPrefixes = { "TiaNsvci_Merge_", "TiaMasterTool_Merge_" };
        private static readonly string[] LogFilePrefixes = { "TiaNsvci_Log_", "TiaMasterTool_Log_" };
        private static readonly string[] ViewFilePrefixes = { "TiaNsvci_View_", "TiaMasterTool_View_" };

        // No CLI run or normal GUI session holds a temp folder this long.
        internal static readonly TimeSpan FolderMaxAge = TimeSpan.FromHours(24);

        // Call once at startup. Returns a short summary for the log.
        public static string CleanupOldTemp()
        {
            return CleanupOldTemp(Path.GetTempPath(), DateTime.UtcNow, FolderMaxAge);
        }

        internal static string CleanupOldTemp(string tempRoot, DateTime nowUtc, TimeSpan folderMaxAge)
        {
            int folders = 0;
            int files = 0;
            int kept = 0;

            // 1) Old compare export folders, 1b) old merge temp folders (hunk take-over).
            folders += DeleteOldFolders(tempRoot, CompareFolderPrefixes, nowUtc, folderMaxAge, ref kept);
            folders += DeleteOldFolders(tempRoot, MergeFolderPrefixes, nowUtc, folderMaxAge, ref kept);

            // 2) Old log files we wrote for "open in editor" (may still be open - skipped).
            files += DeleteFiles(tempRoot, LogFilePrefixes);

            // 3) Old view copies (e.g. .xlsx opened for side-by-side compare;
            //    may still be open in Excel - skipped).
            files += DeleteFiles(tempRoot, ViewFilePrefixes);

            string summary = string.Format(Strings.Temp_CleanupSummary, folders, files);
            if (kept > 0)
            {
                summary += " " + string.Format(Strings.Temp_CleanupKeptYoung, kept,
                    (int)folderMaxAge.TotalHours);
            }
            return summary;
        }

        private static int DeleteOldFolders(string tempRoot, string[] prefixes,
            DateTime nowUtc, TimeSpan maxAge, ref int kept)
        {
            int count = 0;
            foreach (string prefix in prefixes)
            {
                try
                {
                    foreach (string dir in Directory.GetDirectories(tempRoot, prefix + "*"))
                    {
                        // Newest of creation and last change: a folder that
                        // is still being written to counts as young.
                        DateTime created = Directory.GetCreationTimeUtc(dir);
                        DateTime changed = Directory.GetLastWriteTimeUtc(dir);
                        DateTime newest = created > changed ? created : changed;
                        if (nowUtc - newest < maxAge)
                        {
                            kept++;   // possibly in use by a running GUI/CLI
                            continue;
                        }

                        try
                        {
                            Directory.Delete(dir, recursive: true);
                            count++;
                        }
                        catch
                        {
                            // Folder might be locked - skip, try again next start.
                        }
                    }
                }
                catch
                {
                    // Listing temp failed - non-fatal.
                }
            }
            return count;
        }

        private static int DeleteFiles(string tempRoot, string[] prefixes)
        {
            int count = 0;
            foreach (string prefix in prefixes)
            {
                try
                {
                    foreach (string file in Directory.GetFiles(tempRoot, prefix + "*"))
                    {
                        try
                        {
                            File.Delete(file);
                            count++;
                        }
                        catch
                        {
                            // File might still be open - skip.
                        }
                    }
                }
                catch
                {
                    // Non-fatal.
                }
            }
            return count;
        }
    }
}
