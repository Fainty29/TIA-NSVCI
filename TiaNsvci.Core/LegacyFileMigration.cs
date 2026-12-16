using System.IO;

namespace TiaNsvci
{
    // Existing users drop the renamed EXE into their old folder. Their
    // settings and machine registry still carry the old tool name; copy them
    // to the new names once. Old files stay in place (manual fallback).
    public static class LegacyFileMigration
    {
        private static readonly string[] Suffixes =
        {
            "settings.json", "settings", "machines.json"
        };

        // Copies the per-user files (and the old TiaMasterTool.* variants,
        // renamed) from sourceDir to targetDir. Never overwrites; returns
        // the number of files copied.
        public static int CopyUserData(string sourceDir, string targetDir)
        {
            int copied = 0;
            foreach (string[] pair in UserDataPairs())
            {
                try
                {
                    string source = Path.Combine(sourceDir, pair[0]);
                    string target = Path.Combine(targetDir, pair[1]);
                    if (File.Exists(source) && !File.Exists(target))
                    {
                        File.Copy(source, target, false);
                        copied++;
                    }
                }
                catch
                {
                    // Same rule as MigrateIfNeeded: never crash startup.
                }
            }
            return copied;
        }

        // Explicit import from the system check: the user picked the folder
        // of an earlier version. On first start the data dir already holds
        // the defaults this session saved, so CopyUserData alone would skip
        // them. Target files that the source replaces are kept as
        // "<name>.before-import", then the copy runs. Never throws.
        public static int ImportUserData(string sourceDir, string targetDir)
        {
            if (SameDir(sourceDir, targetDir)) return 0;
            foreach (string[] pair in UserDataPairs())
            {
                try
                {
                    string source = Path.Combine(sourceDir, pair[0]);
                    string target = Path.Combine(targetDir, pair[1]);
                    if (!File.Exists(source) || !File.Exists(target)) continue;
                    string backup = target + ".before-import";
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(target, backup);
                }
                catch
                {
                    // Leave the target alone; CopyUserData then skips it.
                }
            }
            return CopyUserData(sourceDir, targetDir);
        }

        // Dry run of ImportUserData: how many files it would copy. Lets the
        // GUI name the count in its confirmation before anything changes.
        public static int CountImportable(string sourceDir, string targetDir)
        {
            if (SameDir(sourceDir, targetDir)) return 0;
            var targets = new System.Collections.Generic.HashSet<string>(
                System.StringComparer.OrdinalIgnoreCase);
            foreach (string[] pair in UserDataPairs())
            {
                try
                {
                    if (File.Exists(Path.Combine(sourceDir, pair[0])))
                        targets.Add(pair[1]);
                }
                catch
                {
                    // Unreadable path: ImportUserData would skip it too.
                }
            }
            return targets.Count;
        }

        // Picking the data folder itself would back up and re-copy its own
        // files (or replace them with old-name leftovers): nothing to import.
        private static bool SameDir(string a, string b)
        {
            try
            {
                return string.Equals(
                    Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'),
                    System.StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        // (source name, target name); new names first, so a folder holding
        // both wins with the current file.
        private static System.Collections.Generic.List<string[]> UserDataPairs()
        {
            var pairs = new System.Collections.Generic.List<string[]>();
            foreach (string suffix in Suffixes)
            {
                pairs.Add(new[] { "TiaNsvci." + suffix, "TiaNsvci." + suffix });
                pairs.Add(new[] { "TiaMasterTool." + suffix, "TiaNsvci." + suffix });
            }
            pairs.Add(new[] { "UsageStats.json", "UsageStats.json" });
            pairs.Add(new[] { "TiaMasterTool.UsageStats.json", "UsageStats.json" });
            return pairs;
        }

        public static void MigrateIfNeeded(string dir)
        {
            foreach (string suffix in Suffixes)
            {
                try
                {
                    string source = Path.Combine(dir, "TiaMasterTool." + suffix);
                    string target = Path.Combine(dir, "TiaNsvci." + suffix);
                    if (File.Exists(source) && !File.Exists(target))
                        File.Copy(source, target, false);
                }
                catch
                {
                    // Startup must not crash on a migration problem; the
                    // tool then simply starts with defaults.
                }
            }
        }
    }
}
