using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace TiaNsvci
{
    // Simple persistent settings, stored as a small file next to the EXE.
    public class AppSettings
    {
        // Version of the settings format. Lets a future format change detect
        // old files and migrate them cleanly instead of silently misparsing.
        // 1 = legacy key=value text file, 2 = JSON.
        public int SchemaVersion { get; set; } = 2;

        public string BackupRemotePath { get; set; }

        // Fixed master folder. When set (and it exists), export and
        // Project↔Master compare use it directly instead of prompting with a
        // folder dialog every time. Empty = always ask.
        public string MasterRootPath { get; set; }

        // Fixed folder for manual project archives (.zap). When set, the
        // "Projekt archivieren" button writes there directly. Empty = ask.
        public string ArchiveRootPath { get; set; }

        // Selected UI theme: "Dark" or "Light".
        public string Theme { get; set; } = "Dark";

        // UI language: "auto" (follow Windows), "de" or "en". Applied at
        // startup, so a change takes effect after restart.
        public string Language { get; set; } = "auto";

        // TIA Openness API to load: "auto" (follow the running portal, else
        // newest installed), "V20" or "V21". Read before any Siemens type is
        // loaded, so a change takes effect after restart.
        public string TiaVersion { get; set; } = "auto";

        // When true, LAD/FBD/GRAPH (graphical & mixed) blocks are exported in
        // the SIMATIC SD document format (.s7dcl/.s7res), which is diffable.
        // When false, they fall back to XML (SimaticML). SD requires TIA V20
        // Update 4+; before that, keep this off so the export does not waste
        // time attempting SD and falling back per block.
        public bool UseSdForGraphical { get; set; } = true;

        // When true, the tool tries to attach to a running TIA Portal right at
        // startup, so the user does not need to click "Mit TIA verbinden".
        // If no TIA is running it stays quiet (no error dialog). Default off.
        public bool AutoConnectOnStartup { get; set; } = false;

        // When true AND more than one TIA Portal is running, a selection dialog
        // asks which instance to attach to. When false (or a single instance),
        // the tool attaches to the first one silently. Default on - guessing the
        // wrong instance is worse than one extra click.
        public bool ShowTiaSelectionDialog { get; set; } = true;

        // Watchdog (audit F-18 Teil 2, Schritt 10): after this many seconds
        // without an answer from TIA the status banner says so. 0 = off.
        // Nothing is aborted - Openness calls cannot be.
        public int TiaWatchdogSeconds { get; set; } = 60;

        // When true, opening the diff window scrolls straight to the first
        // change instead of starting at the top of the file. Default on -
        // that is almost always what you want when reviewing a diff.
        public bool DiffJumpToFirstChange { get; set; } = true;

        // When true, the compare list hides "identisch" rows so only the
        // actual differences remain. Persisted, default off. The comparison
        // itself is unaffected - this is purely a display filter.
        public bool HideIdenticalInCompare { get; set; } = false;

        // When true, a Project↔Master comparison runs automatically right
        // after blocks are loaded. Requires a fixed master path to be set
        // (otherwise there is nothing to compare against without prompting).
        public bool AutoCompareOnLoad { get; set; } = false;

        // When true, watch the open TIA project folder on disk and trigger an
        // automatic compare refresh shortly after the project is saved.
        // Default off: it re-exports the whole project, so the user opts in.
        public bool AutoRefreshOnSave { get; set; } = false;

        // Controls what happens after a "→ Master" take-over with respect to
        // the Git commit:
        //   false (default) = only pre-fill the commit message from the
        //                     take-over; the user reviews and clicks Commit.
        //   true            = commit automatically with the generated message.
        // Pre-fill is the safer default until a commit rhythm is established.
        public bool AutoCommitAfterTakeover { get; set; } = false;

        // Pre-ticks "Create a project archive (.zap) first" in the
        // confirmation before "Master → Project". Default off: the user opts
        // in; the confirmation still lets them change it per import.
        public bool ArchiveBeforeImport { get; set; } = false;

        // After "Übernahme → Projekt" the project is compiled. Reading out the
        // compiler message tree over Openness COM is slow (~650 ms/message), so
        // the two severities are read out independently.
        //   ReadCompileErrors   - default ON: errors are few and cost nothing
        //                         when there are none; their locations matter.
        //   ReadCompileWarnings - default OFF: warnings are the volume (and the
        //                         time). The count is always shown either way.
        public bool ReadCompileErrors { get; set; } = true;
        public bool ReadCompileWarnings { get; set; } = false;

        // When true, every successful commit made by the tool stamps
        // DB_VersionInfo (hash/branch) into the connected TIA project, so the
        // PLC shows which software it runs. Default ON. Not read from the
        // legacy txt file (that format is migration-only).
        public bool WriteVersionDbAfterCommit { get; set; } = true;

        // Hard timeout for read jobs started by `nsvci mcp`. 0 (also when the
        // key is missing - the serializer skips initializers, so 0 is the
        // natural "unset") = built-in per-tool defaults; > 0 = this many
        // minutes for every read job. There is no "no timeout" value. Write
        // jobs never time out regardless: killing an import mid-way could
        // leave a half-imported project.
        public int McpJobTimeoutMinutes { get; set; }

        // DataContractJsonSerializer skips property initializers, so an
        // existing settings file WITHOUT this key would deserialize to false
        // and silently switch the feature off. This callback runs before the
        // members are read: a stored value still wins, a missing one stays ON.
        [OnDeserializing]
        private void OnDeserializingDefaults(StreamingContext context)
        {
            // Every bool whose default is TRUE must be repeated here, else a
            // settings file without the key loads it as false.
            WriteVersionDbAfterCommit = true;
            UseSdForGraphical = true;
            ShowTiaSelectionDialog = true;
            DiffJumpToFirstChange = true;
            ReadCompileErrors = true;
        }

        // Blocks that import (GUI and nsvci CLI) refuses outright: objects that
        // may only be changed in TIA (e.g. DB_RemTrace/DB_RemStat with the
        // memory reserve active). File stem, case-insensitive. Missing in an
        // old settings file -> the default list (see Normalize).
        public List<string> ImportDenyList { get; set; }
            = ImportGuardOptions.DefaultDenyList();

        // Patterns of files/folders to ignore during comparison.
        // Defaults include:
        //   .git, .githooks         - versioning plumbing, not TIA content
        //   DB_VersionInfo.xml      - auto-managed (written after each
        //                             commit); its content changes every
        //                             time and would otherwise always show as
        //                             "modified" in the compare view
        //   assets                  - docs image/asset folder (flags, icons);
        //                             not TIA content, so it is noise in the
        //                             compare view. Matched per path segment,
        //                             so it hides the folder wherever it sits.
        public List<string> IgnorePatterns { get; set; } = DefaultIgnore();

        // Maps a TIA project file name (e.g. "Anlage_C.ap20") to the Git
        // branch it belongs to (e.g. "anlage-c"). Used to warn the user when
        // the checked-out branch does not match the open project - the safety
        // net that makes per-machine branching safe.
        public Dictionary<string, string> ProjectBranchMap { get; set; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Maps a TIA project file name to a fixed folder for its .zap
        // project archives ("Projekt archivieren"). Kept separate from
        // ProjectBranchMap so
        // the two concerns (branch identity, backup location) stay simple and
        // independently optional.
        public Dictionary<string, string> ProjectArchivePathMap { get; set; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Maps a Git BRANCH name (the machine identity in this workflow) to
        // a fixed folder for .zap archives. Takes precedence over the
        // per-project-file path above: if two project files belong to the
        // same machine branch, they share one archive location.
        public Dictionary<string, string> BranchArchivePathMap { get; set; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static List<string> DefaultIgnore()
        {
            return new List<string> { ".git", ".githooks", "DB_VersionInfo.xml", "assets" };
        }

        // Legacy key=value txt file. Kept on disk after migration (harmless,
        // and a manual fallback if anything ever goes wrong).
        private const string LegacyFileName = "TiaNsvci.settings";

        // The current JSON settings file, next to the EXE.
        private const string JsonFileName = "TiaNsvci.settings.json";

        // Copy of a settings file that could not be read (see Load).
        private const string BrokenSuffix = ".broken";

        // Folder this instance was loaded from and saves to. Not serialized
        // (private field); null = next to the EXE.
        private string _dir;

        // Set by Load when the JSON file exists but could not be read: the
        // instance then holds defaults, and the file was NOT overwritten.
        // The caller shows this (GUI dialog, CLI stderr); the Core stays UI-free.
        [IgnoreDataMember]
        public string LoadWarning { get; private set; }

        // Message of the last failed Save, null after a successful one.
        [IgnoreDataMember]
        public string LastSaveError { get; private set; }

        // Raised when Save fails, so the GUI can show it once without
        // touching each of its many Save call sites.
        public static event Action<string> SaveFailed;

        // Load settings: JSON first (current format). If no JSON exists yet,
        // fall back to the legacy key=value txt file and immediately save as
        // JSON - a one-time, automatic migration. The old txt file stays on
        // disk untouched.
        public static AppSettings Load()
        {
            AppPaths.EnsureMigrated();
            return Load(AppPaths.DataDir);
        }

        // An existing but unreadable JSON file is never overwritten here.
        // That used to happen: a read error fell through to the migration
        // path, which saved defaults over the user's file - also when the nsvci
        // CLI merely read the file while the GUI was rewriting it. Now: retry
        // briefly (file being replaced), then keep a ".broken" copy and run
        // on defaults with LoadWarning set.
        internal static AppSettings Load(string dir)
        {
            LegacyFileMigration.MigrateIfNeeded(dir);

            // 1) Current format: JSON.
            string jsonPath = Path.Combine(dir, JsonFileName);
            if (File.Exists(jsonPath))
            {
                Exception lastError = null;
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        AppSettings loaded = ReadJson(jsonPath);
                        loaded.Normalize();
                        loaded._dir = dir;
                        return loaded;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        if (attempt < 3) Thread.Sleep(100);
                    }
                }

                var fallback = new AppSettings { _dir = dir };
                fallback.Normalize();
                fallback.LoadWarning = string.Format(Strings.Settings_LoadFailed,
                    jsonPath, lastError.Message, BackupBrokenFile(jsonPath));
                return fallback;
            }

            // 2) No JSON yet: legacy txt (or defaults if neither exists),
            //    then save as JSON -> one-time migration.
            var settings = LoadLegacyTxt(Path.Combine(dir, LegacyFileName));
            settings._dir = dir;
            settings.Normalize();
            settings.Save();
            return settings;
        }

        private static AppSettings ReadJson(string path)
        {
            // DataContractJsonSerializer accepts a truncated object (missing
            // closing brace) silently and returns the members read so far -
            // exactly what a half-written file looks like. Reject it.
            byte[] bytes = File.ReadAllBytes(path);
            if (!Encoding.UTF8.GetString(bytes).TrimEnd()
                .EndsWith("}", StringComparison.Ordinal))
            {
                throw new SerializationException(bytes.Length == 0
                    ? Strings.Settings_Empty
                    : Strings.Settings_Truncated);
            }

            using (var fs = new MemoryStream(bytes))
            {
                var ser = new DataContractJsonSerializer(typeof(AppSettings),
                    new DataContractJsonSerializerSettings
                    {
                        UseSimpleDictionaryFormat = true
                    });
                var loaded = ser.ReadObject(fs) as AppSettings;
                if (loaded == null)
                {
                    throw new SerializationException(Strings.Settings_Empty);
                }
                return loaded;
            }
        }

        // Fixed name, so the several Load calls of one start (language, API
        // resolver, main window) do not pile up copies. Returns the backup
        // path, or a note why there is none.
        private static string BackupBrokenFile(string jsonPath)
        {
            string backup = jsonPath + BrokenSuffix;
            try
            {
                File.Copy(jsonPath, backup, overwrite: true);
                return backup;
            }
            catch (Exception ex)
            {
                return string.Format(Strings.Settings_NoBackup, ex.Message);
            }
        }

        private static AppSettings LoadLegacyTxt(string legacyPath)
        {
            var settings = new AppSettings();
            bool ignoreLoaded = false;

            try
            {
                if (File.Exists(legacyPath))
                {
                    foreach (string line in File.ReadAllLines(legacyPath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq < 0) continue;

                        string key = line.Substring(0, eq).Trim();
                        string val = line.Substring(eq + 1).Trim();

                        if (key == "BackupRemotePath")
                        {
                            settings.BackupRemotePath = val;
                        }
                        else if (key == "MasterRootPath")
                        {
                            settings.MasterRootPath = val;
                        }
                        else if (key == "ArchiveRootPath")
                        {
                            settings.ArchiveRootPath = val;
                        }
                        else if (key == "Theme")
                        {
                            settings.Theme = val;
                        }
                        else if (key == "UseSdForGraphical")
                        {
                            // Accept true/false/1/0 case-insensitively.
                            settings.UseSdForGraphical =
                                val.Equals("true",
                                    StringComparison.OrdinalIgnoreCase)
                                || val == "1";
                        }
                        else if (key == "AutoCommitAfterTakeover")
                        {
                            settings.AutoCommitAfterTakeover =
                                val.Equals("true",
                                    StringComparison.OrdinalIgnoreCase)
                                || val == "1";
                        }
                        else if (key == "AutoRefreshOnSave")
                        {
                            settings.AutoRefreshOnSave =
                                val.Equals("true",
                                    StringComparison.OrdinalIgnoreCase)
                                || val == "1";
                        }
                        else if (key == "AutoCompareOnLoad")
                        {
                            settings.AutoCompareOnLoad =
                                val.Equals("true",
                                    StringComparison.OrdinalIgnoreCase)
                                || val == "1";
                        }
                        else if (key == "IgnorePatterns")
                        {
                            // Stored as semicolon-separated list.
                            settings.IgnorePatterns = val
                                .Split(new[] { ';' },
                                    StringSplitOptions.RemoveEmptyEntries)
                                .Select(s => s.Trim())
                                .Where(s => s.Length > 0)
                                .ToList();
                            ignoreLoaded = true;
                        }
                        else if (key == "ProjectBranch")
                        {
                            // "proj>branch;proj>branch"
                            settings.ProjectBranchMap =
                                new Dictionary<string, string>(
                                    StringComparer.OrdinalIgnoreCase);
                            foreach (string pair in val.Split(
                                new[] { ';' },
                                StringSplitOptions.RemoveEmptyEntries))
                            {
                                int gt = pair.IndexOf('>');
                                if (gt > 0 && gt < pair.Length - 1)
                                {
                                    string proj = pair.Substring(0, gt).Trim();
                                    string br = pair.Substring(gt + 1).Trim();
                                    if (proj.Length > 0 && br.Length > 0)
                                    {
                                        settings.ProjectBranchMap[proj] = br;
                                    }
                                }
                            }
                        }
                        else if (key == "ProjectArchivePath")
                        {
                            // "proj>archivepath;proj>archivepath"
                            settings.ProjectArchivePathMap =
                                new Dictionary<string, string>(
                                    StringComparer.OrdinalIgnoreCase);
                            foreach (string pair in val.Split(
                                new[] { ';' },
                                StringSplitOptions.RemoveEmptyEntries))
                            {
                                int gt = pair.IndexOf('>');
                                if (gt > 0 && gt < pair.Length - 1)
                                {
                                    string proj = pair.Substring(0, gt).Trim();
                                    string path = pair.Substring(gt + 1).Trim();
                                    if (proj.Length > 0 && path.Length > 0)
                                    {
                                        settings.ProjectArchivePathMap[proj] =
                                            path;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // If anything goes wrong, just use defaults.
            }

            // If the file had no ignore line yet, keep the sensible default.
            if (!ignoreLoaded && settings.IgnorePatterns.Count == 0)
            {
                settings.IgnorePatterns = DefaultIgnore();
            }

            return settings;
        }

        // Writes the JSON atomically: a temp file in the same folder, then
        // File.Replace. A crash, full disk or a parallel reader (nsvci CLI)
        // never sees a half-written settings file. Returns false on failure;
        // the cause is in LastSaveError, the ActionLog and the SaveFailed
        // event - no longer swallowed.
        public bool Save()
        {
            return Save(_dir ?? AppPaths.DataDir);
        }

        internal bool Save(string dir)
        {
            string target = Path.Combine(dir, JsonFileName);
            string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Normalize();
                var ser = new DataContractJsonSerializer(typeof(AppSettings),
                    new DataContractJsonSerializerSettings
                    {
                        UseSimpleDictionaryFormat = true
                    });
                using (var fs = new FileStream(tmp, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    using (var writer = JsonReaderWriterFactory.CreateJsonWriter(
                        fs, Encoding.UTF8, false, true, "  "))
                    {
                        ser.WriteObject(writer, this);
                        writer.Flush();
                    }
                    fs.Flush(true);
                }

                ReplaceWithRetry(tmp, target);
                LastSaveError = null;
                return true;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }

                LastSaveError = string.Format(Strings.Settings_SaveFailed,
                    target, ex.Message);
                ActionLog.AddLine(LastSaveError);
                SaveFailed?.Invoke(LastSaveError);
                return false;
            }
        }

        // A reader (other process) may hold the target open for a moment;
        // retry the swap briefly before giving up.
        private static void ReplaceWithRetry(string tmp, string target)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(target))
                    {
                        File.Replace(tmp, target, null, true);
                    }
                    else
                    {
                        File.Move(tmp, target);
                    }
                    return;
                }
                catch (IOException) when (attempt < 3)
                {
                    Thread.Sleep(100);
                }
                catch (UnauthorizedAccessException) when (attempt < 3)
                {
                    Thread.Sleep(100);
                }
            }
        }

        // JSON deserialization skips property initializers (uninitialized
        // object), so collections can be null and dictionary comparers are
        // lost after ReadObject - repair everything here.
        private void Normalize()
        {
            if (SchemaVersion <= 0) SchemaVersion = 2;
            if (Theme == null) Theme = "Dark";
            Language = NormalizeLanguage(Language);
            TiaVersion = NormalizeTiaVersion(TiaVersion);
            if (IgnorePatterns == null) IgnorePatterns = DefaultIgnore();
            if (ImportDenyList == null) ImportDenyList = ImportGuardOptions.DefaultDenyList();

            ProjectBranchMap = RebuildCaseInsensitive(ProjectBranchMap);
            ProjectArchivePathMap =
                RebuildCaseInsensitive(ProjectArchivePathMap);
            BranchArchivePathMap =
                RebuildCaseInsensitive(BranchArchivePathMap);
        }

        // Case-insensitive input, canonical output: "auto" | "V20" | "V21".
        public static string NormalizeTiaVersion(string value)
        {
            if (string.Equals(value, "V20", StringComparison.OrdinalIgnoreCase)) return "V20";
            if (string.Equals(value, "V21", StringComparison.OrdinalIgnoreCase)) return "V21";
            return "auto";
        }

        // Case-insensitive input, canonical output: "auto" | "de" | "en".
        public static string NormalizeLanguage(string value)
        {
            if (string.Equals(value, "de", StringComparison.OrdinalIgnoreCase)) return "de";
            if (string.Equals(value, "en", StringComparison.OrdinalIgnoreCase)) return "en";
            return "auto";
        }

        private static Dictionary<string, string> RebuildCaseInsensitive(
            Dictionary<string, string> source)
        {
            var result = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            if (source != null)
            {
                foreach (var kv in source)
                {
                    result[kv.Key] = kv.Value;
                }
            }
            return result;
        }
    }
}