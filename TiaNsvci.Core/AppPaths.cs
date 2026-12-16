using System;
using System.IO;

namespace TiaNsvci
{
    // Where per-user data (settings, machine registry, usage stats) lives:
    // %AppData%\TIA NSVCI by default, next to the EXE in portable mode
    // (portable.txt beside the EXE). Reached from TiaApiResolver before any
    // Siemens type may load: System/System.IO only.
    public static class AppPaths
    {
        public const string PortableMarker = "portable.txt";
        public const string DataFolderName = "TIA NSVCI";

        private static readonly object MigrationLock = new object();
        private static bool _migrated;
        private static string _dataDir;

        public static string ExeDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        public static bool IsPortable
        {
            get { return PortableRoot(ExeDir, File.Exists) != null; }
        }

        // The folder that holds portable.txt: the EXE dir, or its parent. The
        // parent case lets ONE portable.txt at the app root cover the V20\ and
        // V21\ sub-builds that the launcher starts (the running EXE is then in
        // a sub-folder). Null = not portable. EXE dir wins over parent.
        internal static string PortableRoot(string exeDir, Func<string, bool> fileExists)
        {
            if (string.IsNullOrEmpty(exeDir)) return null;
            if (fileExists(Path.Combine(exeDir, PortableMarker))) return exeDir;
            string parent = null;
            try { parent = Path.GetDirectoryName(exeDir.TrimEnd(Path.DirectorySeparatorChar)); }
            catch { parent = null; }
            if (!string.IsNullOrEmpty(parent)
                && fileExists(Path.Combine(parent, PortableMarker)))
                return parent;
            return null;
        }

        // Cached; creates the folder. Guarantees the one-time migration ran
        // before anybody reads or writes a per-user file in it.
        public static string DataDir
        {
            get
            {
                EnsureMigrated();
                return RawDataDir;
            }
        }

        // Resolved and created, but not migrated (EnsureMigrated needs it).
        private static string RawDataDir
        {
            get
            {
                lock (MigrationLock)
                {
                    if (_dataDir == null)
                    {
                        string dir = ResolveDataDir(ExeDir,
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            File.Exists);
                        Directory.CreateDirectory(dir);
                        _dataDir = dir;
                    }
                    return _dataDir;
                }
            }
        }

        internal static string ResolveDataDir(string exeDir, string appDataRoot,
            Func<string, bool> fileExists)
        {
            return PortableRoot(exeDir, fileExists)
                ?? Path.Combine(appDataRoot, DataFolderName);
        }

        // First start: no user data where the tool keeps it, and none next to
        // the EXE that an in-place update would take over. Must not touch
        // DataDir: that runs the migration and creates the folder, which
        // would hide the answer. Call before anything loads settings.
        public static bool DetectFirstStart()
        {
            try
            {
                string exeDir = ExeDir;
                string dataDir = ResolveDataDir(exeDir,
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    File.Exists);
                return IsFirstStart(exeDir, dataDir, IsPortable, File.Exists);
            }
            catch
            {
                return false; // unknown: do not treat a working install as new
            }
        }

        internal static bool IsFirstStart(string exeDir, string dataDir, bool isPortable,
            Func<string, bool> fileExists)
        {
            if (HasAnyUserData(dataDir, fileExists)) return false;
            return isPortable || !HasAnyUserData(exeDir, fileExists);
        }

        // Counts the new TiaNsvci.* and the old TiaMasterTool.* names: before
        // the migration ran the old names are the only trace of an update.
        private static bool HasAnyUserData(string dir, Func<string, bool> fileExists)
        {
            foreach (string prefix in new[] { "TiaNsvci.", "TiaMasterTool." })
            {
                if (fileExists(Path.Combine(dir, prefix + "settings.json"))
                    || fileExists(Path.Combine(dir, prefix + "machines.json")))
                    return true;
            }
            return false;
        }

        // In-place updaters keep their data: on first use per process, when
        // not portable, copy each user-data file next to the EXE that the
        // data dir does not have yet (never overwrites). So machines.json and
        // UsageStats.json still arrive when only the settings were there.
        // Runs once; DataDir and every user-data reader trigger it.
        internal static void EnsureMigrated()
        {
            lock (MigrationLock)
            {
                if (_migrated) return;
                // A failure resolving the dir leaves the flag unset (retry).
                string data = RawDataDir;
                try { EnsureMigrated(ExeDir, data, IsPortable); }
                catch { /* startup must not crash; defaults apply */ }
                _migrated = true;
            }
        }

        internal static void EnsureMigrated(string exeDir, string dataDir, bool isPortable)
        {
            // Old tool name -> new name, also in portable mode.
            LegacyFileMigration.MigrateIfNeeded(exeDir);
            if (isPortable) return;
            LegacyFileMigration.CopyUserData(exeDir, dataDir);
        }
    }
}
