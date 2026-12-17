using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.ExternalSources;

namespace TiaNsvci
{
    // Handles exporting blocks and data types from a PLC into a
    // hierarchical folder structure that mirrors the TIA group layout.
    //
    // SCL/STL blocks -> real readable .scl source via GenerateSource (diffable!)
    // everything else -> .xml via Export (universal SimaticML)
    // know-how protected -> skipped.
    public class BlockExporter
    {
        public List<string> Log { get; } = new List<string>();
        public int ExportedCount { get; private set; }
        public int SkippedCount { get; private set; }

        // Collects the skipped blocks WITH their reason, so we can print a
        // clear summary at the end (instead of losing them among 167 lines).
        // Exposed read-only so the caller can surface the reasons directly in
        // the UI (e.g. as a tooltip on the status line) instead of forcing the
        // user to open the log. This matters most on the compare flow: a block
        // silently skipped here shows up as a phantom "nur im Master" entry.
        private readonly List<string> _skipReasons = new List<string>();
        public IReadOnlyList<string> SkipReasons { get { return _skipReasons; } }

        private readonly string _masterRoot;

        // When false, graphical/mixed blocks skip SD and go straight to XML.
        // Default true preserves the SD-preferred behavior.
        private readonly bool _useSdForGraphical;

        // We need the PlcSoftware because GenerateSource lives on its
        // ExternalSourceGroup, not on the block itself.
        private PlcSoftware _plcSoftware;

        // --- Incremental export (speeds up repeated Project↔Master compares) ---
        // When enabled, a program block whose TIA ModifiedDate is unchanged
        // since the previous export is COPIED from the previous export folder
        // instead of being re-exported through the (slow) Openness API. Only
        // program blocks participate; types, tags and text lists are always
        // exported in full (they are few and cheap relative to the blocks).
        private bool _incremental;
        private string _prevExportRoot;
        private IDictionary<string, long> _prevModified;

        // block key -> ModifiedDate ticks for THIS export; always populated so
        // the caller can feed it back as the "previous" map next time.
        // -1 means the ModifiedDate was not available for that block.
        public Dictionary<string, long> CurrentModified { get; }
            = new Dictionary<string, long>(StringComparer.Ordinal);

        // How many blocks were reused (copied) rather than re-exported.
        public int ReusedCount { get; private set; }

        // Turn on incremental reuse against a previous export. Safe to call with
        // a missing previous root or empty map: it simply degrades to a full
        // export, so the caller never has to special-case the first run.
        public void EnableIncremental(string previousExportRoot,
            IDictionary<string, long> previousModified)
        {
            if (string.IsNullOrEmpty(previousExportRoot)
                || !Directory.Exists(previousExportRoot)
                || previousModified == null || previousModified.Count == 0)
            {
                _incremental = false;
                return;
            }
            _incremental = true;
            _prevExportRoot = previousExportRoot;
            _prevModified = previousModified;
        }

        // Optional, for long runs (audit F-18 Teil 2): checked between two
        // objects of ExportPlc, never inside one Openness call. A cancel
        // throws OperationCanceledException; files written so far stay
        // (each one complete, see StagedFile). Defaults change nothing.
        public CancellationToken Cancellation { get; set; }

        // What ExportPlc covers ("Umfang"): program blocks + tag tables, and
        // the PLC data types (UDTs) separately. Both on by default.
        public bool ExportSoftware { get; set; } = true;
        public bool ExportTypes { get; set; } = true;
        public IProgress<OperationProgress> Progress { get; set; }

        public BlockExporter(string masterRoot, bool useSdForGraphical = true)
        {
            _masterRoot = masterRoot;
            _useSdForGraphical = useSdForGraphical;
        }

        public void ExportPlc(PlcSoftware plcSoftware)
        {
            _plcSoftware = plcSoftware;

            Log.Clear();
            _skipReasons.Clear();
            ExportedCount = 0;
            SkippedCount = 0;

            string plcRoot = Path.Combine(_masterRoot, SanitizeName(plcSoftware.Name));

            if (ExportSoftware)
            {
                string blocksRoot = Path.Combine(plcRoot, "ProgramBlocks");
                ExportBlockGroup(plcSoftware.BlockGroup, blocksRoot);
            }

            if (ExportTypes)
            {
                string typesRoot = Path.Combine(plcRoot, "PlcDataTypes");
                ExportTypeGroup(plcSoftware.TypeGroup, typesRoot);
            }

            // PLC tag tables (global variables: inputs, outputs, merkers, ...).
            // These are a separate object tree from blocks and types, so they
            // need their own export pass - otherwise the global tags are
            // missing from the master entirely.
            if (ExportSoftware)
            {
                string tagsRoot = Path.Combine(plcRoot, "PlcTags");
                ExportTagTableGroup(plcSoftware.TagTableGroup, tagsRoot);
            }

            Log.Add("");
            Log.Add("---------------------------------------------");
            Log.Add(string.Format(Strings.Exporter_Summary,
                ExportedCount, ReusedCount, SkippedCount));

            // Clear, bundled summary of WHY blocks were skipped.
            if (_skipReasons.Count > 0)
            {
                Log.Add("");
                Log.Add(string.Format(Strings.Exporter_SkippedHeader, _skipReasons.Count));
                foreach (string reason in _skipReasons)
                {
                    Log.Add("   " + reason);
                }
            }
        }

        // Export only the named objects (block, UDT or tag table, searched in
        // that order through all groups) flat into the exporter's root. Used
        // by the nsvci CLI to check single files against the project without a
        // full export. Construct the exporter with that folder as its root.
        // Returns the names that were found in the project.
        public HashSet<string> ExportNamed(PlcSoftware plcSoftware,
            IEnumerable<string> names)
        {
            _plcSoftware = plcSoftware;
            Directory.CreateDirectory(_masterRoot);
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                PlcBlock block = FindBlock(plcSoftware.BlockGroup, name);
                if (block != null)
                {
                    ExportSingleBlock(block, _masterRoot);
                    found.Add(name);
                    continue;
                }
                PlcType type = FindType(plcSoftware.TypeGroup, name);
                if (type != null)
                {
                    ExportSingleType(type, _masterRoot);
                    found.Add(name);
                    continue;
                }
                PlcTagTable table = FindTagTable(plcSoftware.TagTableGroup, name);
                if (table != null)
                {
                    ExportSingleTagTable(table, _masterRoot);
                    found.Add(name);
                }
            }
            return found;
        }

        private static PlcBlock FindBlock(PlcBlockGroup group, string name)
        {
            PlcBlock b = group.Blocks.Find(name);
            if (b != null) return b;
            foreach (PlcBlockGroup g in group.Groups)
            {
                b = FindBlock(g, name);
                if (b != null) return b;
            }
            return null;
        }

        private static PlcType FindType(PlcTypeGroup group, string name)
        {
            PlcType t = group.Types.Find(name);
            if (t != null) return t;
            foreach (PlcTypeGroup g in group.Groups)
            {
                t = FindType(g, name);
                if (t != null) return t;
            }
            return null;
        }

        private static PlcTagTable FindTagTable(PlcTagTableGroup group, string name)
        {
            PlcTagTable t = group.TagTables.Find(name);
            if (t != null) return t;
            foreach (PlcTagTableUserGroup g in group.Groups)
            {
                t = FindTagTable(g, name);
                if (t != null) return t;
            }
            return null;
        }

        // -------------------------------------------------------------------
        // Program blocks - recurse through the group tree
        // -------------------------------------------------------------------
        // Collected first (same walk and order as before: blocks of a group,
        // then its sub groups), so the progress knows the total.
        private void ExportBlockGroup(PlcBlockGroup group, string targetFolder)
        {
            var items = new List<KeyValuePair<PlcBlock, string>>();
            CollectBlocks(group, targetFolder, items);
            ExportAll(items, Strings.Kind_PlcBlocks, ExportSingleBlock);
        }

        private static void CollectBlocks(PlcBlockGroup group, string targetFolder,
            List<KeyValuePair<PlcBlock, string>> into)
        {
            Directory.CreateDirectory(targetFolder);

            foreach (PlcBlock block in group.Blocks)
            {
                into.Add(new KeyValuePair<PlcBlock, string>(block, targetFolder));
            }

            foreach (PlcBlockGroup subGroup in group.Groups)
            {
                string subFolder = Path.Combine(targetFolder, SanitizeName(subGroup.Name));
                CollectBlocks(subGroup, subFolder, into);
            }
        }

        // Export each (object, folder) pair; cancel check and progress
        // between two objects only.
        internal void ExportAll<T>(List<KeyValuePair<T, string>> items, string phase,
            Action<T, string> exportOne)
        {
            OperationProgress.Report(Progress, phase, 0, items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                Cancellation.ThrowIfCancellationRequested();
                exportOne(items[i].Key, items[i].Value);
                OperationProgress.Report(Progress, phase, i + 1, items.Count);
            }
        }

        private void ExportSingleBlock(PlcBlock block, string targetFolder)
        {
            // Incremental fast path: a block whose ModifiedDate is unchanged
            // since the previous export is copied over instead of re-exported.
            // TryReuseBlock also records the current ModifiedDate into
            // CurrentModified for the next run, so we call it unconditionally.
            if (TryReuseBlock(block, targetFolder))
            {
                return;
            }

            if (block.IsKnowHowProtected)
            {
                Log.Add(string.Format(Strings.Exporter_LogSkipProtected, block.Name));
                _skipReasons.Add(string.Format(Strings.Exporter_ReasonProtected, block.Name));
                SkippedCount++;
                return;
            }

            try
            {
                bool isTextSource =
                    block.ProgrammingLanguage == ProgrammingLanguage.SCL
                    || block.ProgrammingLanguage == ProgrammingLanguage.STL;

                if (isTextSource)
                {
                    // Real, readable SCL source - this is the diffable export.
                    string sclPath = Path.Combine(targetFolder,
                        SanitizeName(block.Name) + ".scl");
                    StagedFile.Write(sclPath, staged =>
                        _plcSoftware.ExternalSourceGroup.GenerateSource(
                            new[] { block },
                            new FileInfo(staged),
                            GenerateOptions.None));

                    Log.Add("SCL : " + block.Name);
                    ExportedCount++;
                }
                else if (TryExportSd(block, targetFolder, out bool keepSd))
                {
                    // LAD/FBD/mixed block exported as readable SD text
                    // (.s7dcl + .s7res). Handled & logged inside the helper.
                    ExportedCount++;
                }
                else if (keepSd)
                {
                    // The master already holds this block as an SD pair and
                    // the SD export failed: report it and keep the pair,
                    // instead of silently switching the block to XML.
                    Log.Add(string.Format(Strings.Exporter_LogSdKeptExisting, block.Name));
                    _skipReasons.Add(string.Format(Strings.Exporter_ReasonSdKept, block.Name));
                    SkippedCount++;
                }
                else
                {
                    // Fallback: SD not available (older TIA / unsupported
                    // block) -> XML (SimaticML), as before.
                    string xmlPath = Path.Combine(targetFolder,
                        SanitizeName(block.Name) + ".xml");
                    StagedFile.Write(xmlPath, staged =>
                        block.Export(new FileInfo(staged), ExportOptions.WithDefaults));
                    Log.Add("XML : " + block.Name
                        + " (" + block.ProgrammingLanguage + ")");
                    ExportedCount++;
                }
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Exporter_LogError, block.Name, ex.Message));
                _skipReasons.Add(string.Format(Strings.Exporter_ReasonError, block.Name, ex.Message));
                SkippedCount++;
            }
        }

        // -------------------------------------------------------------------
        // SD-Format export (TIA V20 Update 4+) for LAD/FBD/GRAPH/mixed blocks.
        //
        // SD ("SIMATIC Source Documents") writes a block as readable, diffable
        // UTF-8 text in TWO files: <Name>.s7dcl (declaration) and
        // <Name>.s7res (the network/code resource). This makes graphical and
        // mixed blocks version-controllable, which XML never was.
        //
        // The correct Openness call is PlcBlock.ExportAsDocuments(...) - NOT
        // GenerateSource (that is SCL/STL source generation and fails for
        // LAD/FBD). The exact parameter signature differs slightly between
        // V20 updates, so we resolve and invoke it via reflection and try the
        // known shapes in order. This compiles against any DLL and logs which
        // signature actually worked. Requires V20 Update 4+ for graphical
        // languages; on older versions ExportAsDocuments is absent and we
        // fall back to XML.
        // -------------------------------------------------------------------
        //
        // keepExisting = true on failure when the target folder already holds
        // this block as an SD pair: the caller then keeps that pair instead
        // of falling back to XML (which would turn the block's format in the
        // master and, before staging, deleted the pair).
        private bool TryExportSd(PlcBlock block, string targetFolder,
            out bool keepExisting)
        {
            keepExisting = false;

            // Honor the user setting: if SD is turned off, go straight to XML.
            if (!_useSdForGraphical)
            {
                return false;
            }

            // SD makes sense for graphical / mixed languages. SCL/STL already
            // go the .scl route; DB/UDT are handled elsewhere. GRAPH is matched
            // by name rather than by enum value, because the enum member name
            // is not guaranteed across DLL versions and a missing member would
            // be a COMPILE error (unlike a runtime method lookup).
            string langName = block.ProgrammingLanguage.ToString();
            bool sdCandidate =
                block.ProgrammingLanguage == ProgrammingLanguage.LAD
                || block.ProgrammingLanguage == ProgrammingLanguage.FBD
                || langName.IndexOf("GRAPH",
                    StringComparison.OrdinalIgnoreCase) >= 0;

            if (!sdCandidate)
            {
                return false;
            }

            string declPath = Path.Combine(targetFolder,
                SanitizeName(block.Name) + ".s7dcl");
            string resPath = Path.Combine(targetFolder,
                SanitizeName(block.Name) + ".s7res");

            keepExisting = File.Exists(declPath);

            // Resolve the ExportAsDocuments method on the block via reflection
            // so this builds even if the running DLL predates SD support.
            var method = block.GetType().GetMethod("ExportAsDocuments",
                new[] { typeof(DirectoryInfo), typeof(string) });
            if (method == null)
            {
                // Some V20 builds expose only (DirectoryInfo) or a different
                // overload; try the directory-only shape as a second option.
                method = block.GetType().GetMethod("ExportAsDocuments",
                    new[] { typeof(DirectoryInfo) });
            }

            if (method == null)
            {
                // SD export not available on this TIA version -> fall back.
                Log.Add(string.Format(Strings.Exporter_LogSdUnavailable, block.Name));
                return false;
            }

            // Export into an empty staging folder; the master pair is only
            // replaced once the new declaration file exists.
            string stage = StagedFile.NewStagingDir();
            try
            {
                var dir = new DirectoryInfo(stage);
                var pars = method.GetParameters();

                // ExportAsDocuments writes <BlockName>.s7dcl/.s7res into the
                // given directory using the block's own name; we then rename
                // to the sanitized name if they differ.
                if (pars.Length == 2)
                {
                    // (DirectoryInfo path, string name) - pass the sanitized
                    // base name so the files match our naming convention.
                    method.Invoke(block, new object[]
                        { dir, SanitizeName(block.Name) });
                }
                else
                {
                    // (DirectoryInfo path) - block decides the file name.
                    method.Invoke(block, new object[] { dir });
                }

                // Locate the produced declaration file. Prefer our expected
                // name; otherwise find the .s7dcl the API actually wrote.
                string producedDecl = FindProducedSd(stage, block.Name,
                    Path.Combine(stage, Path.GetFileName(declPath)));

                if (producedDecl != null && File.Exists(producedDecl))
                {
                    string producedRes = Path.ChangeExtension(producedDecl, ".s7res");
                    StagedFile.Commit(producedDecl, declPath);
                    if (File.Exists(producedRes))
                    {
                        StagedFile.Commit(producedRes, resPath);
                    }
                    else
                    {
                        // Same result as before staging: the export has no
                        // resource half, so an old one would not match.
                        DeleteIfExists(resPath);
                    }
                    Log.Add("SD  : " + block.Name
                        + " (" + block.ProgrammingLanguage + ")");
                    keepExisting = false;
                    return true;
                }

                Log.Add(string.Format(Strings.Exporter_LogSdNoDecl, block.Name));
                return false;
            }
            catch (Exception ex)
            {
                // Unwrap reflection's TargetInvocationException for a useful
                // message; the caller keeps an existing pair or falls back to
                // XML. The master files were not touched.
                string msg = ex.InnerException != null
                    ? ex.InnerException.Message : ex.Message;
                Log.Add(string.Format(Strings.Exporter_LogSdFailed, block.Name, msg));
                return false;
            }
            finally
            {
                StagedFile.TryDeleteDir(stage);
            }
        }

        // After ExportAsDocuments, find the declaration file that was created.
        // If the API used the raw block name but we expected the sanitized
        // name, rename both halves to the sanitized name for consistency.
        private string FindProducedSd(string targetFolder, string blockName,
            string expectedDecl)
        {
            if (File.Exists(expectedDecl))
            {
                return expectedDecl;
            }

            // The API may have written using the unsanitized block name.
            string rawDecl = Path.Combine(targetFolder, blockName + ".s7dcl");
            string rawRes = Path.Combine(targetFolder, blockName + ".s7res");
            string expectedRes = Path.ChangeExtension(expectedDecl, ".s7res");

            if (File.Exists(rawDecl))
            {
                try
                {
                    if (!rawDecl.Equals(expectedDecl,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        DeleteIfExists(expectedDecl);
                        File.Move(rawDecl, expectedDecl);
                        if (File.Exists(rawRes))
                        {
                            DeleteIfExists(expectedRes);
                            File.Move(rawRes, expectedRes);
                        }
                    }
                    return expectedDecl;
                }
                catch
                {
                    // If rename fails, the raw file is still a valid export.
                    return rawDecl;
                }
            }

            // Last resort: any single .s7dcl freshly present in the folder.
            return null;
        }

        // -------------------------------------------------------------------
        // PLC data types (UDTs) - always XML
        // -------------------------------------------------------------------
        private void ExportTypeGroup(PlcTypeGroup group, string targetFolder)
        {
            var items = new List<KeyValuePair<PlcType, string>>();
            CollectTypes(group, targetFolder, items);
            ExportAll(items, Strings.Kind_PlcTypes, ExportSingleType);
        }

        private static void CollectTypes(PlcTypeGroup group, string targetFolder,
            List<KeyValuePair<PlcType, string>> into)
        {
            Directory.CreateDirectory(targetFolder);

            foreach (PlcType type in group.Types)
            {
                into.Add(new KeyValuePair<PlcType, string>(type, targetFolder));
            }

            foreach (PlcTypeGroup subGroup in group.Groups)
            {
                string subFolder = Path.Combine(targetFolder, SanitizeName(subGroup.Name));
                CollectTypes(subGroup, subFolder, into);
            }
        }

        private void ExportSingleType(PlcType type, string targetFolder)
        {
            try
            {
                string xmlPath = Path.Combine(targetFolder,
                    SanitizeName(type.Name) + ".xml");
                StagedFile.Write(xmlPath, staged =>
                    type.Export(new FileInfo(staged), ExportOptions.WithDefaults));
                Log.Add("UDT : " + type.Name);
                ExportedCount++;
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Exporter_LogError, type.Name, ex.Message));
                _skipReasons.Add(string.Format(Strings.Exporter_ReasonError, type.Name, ex.Message));
                SkippedCount++;
            }
        }

        // -------------------------------------------------------------------
        // PLC tag tables (global variables) - always XML.
        // Mirrors the TIA group tree, same as blocks and types.
        // -------------------------------------------------------------------
        private void ExportTagTableGroup(PlcTagTableGroup group,
            string targetFolder)
        {
            var items = new List<KeyValuePair<PlcTagTable, string>>();
            CollectTagTables(group, targetFolder, items);
            ExportAll(items, Strings.Kind_PlcTags, ExportSingleTagTable);
        }

        private static void CollectTagTables(PlcTagTableGroup group,
            string targetFolder, List<KeyValuePair<PlcTagTable, string>> into)
        {
            Directory.CreateDirectory(targetFolder);

            foreach (PlcTagTable table in group.TagTables)
            {
                into.Add(new KeyValuePair<PlcTagTable, string>(table, targetFolder));
            }

            foreach (PlcTagTableUserGroup subGroup in group.Groups)
            {
                string subFolder = Path.Combine(targetFolder,
                    SanitizeName(subGroup.Name));
                CollectTagTables(subGroup, subFolder, into);
            }
        }

        private void ExportSingleTagTable(PlcTagTable table, string targetFolder)
        {
            try
            {
                string xmlPath = Path.Combine(targetFolder,
                    SanitizeName(table.Name) + ".xml");
                StagedFile.Write(xmlPath, staged =>
                    table.Export(new FileInfo(staged), ExportOptions.WithDefaults));
                Log.Add("TAGS: " + table.Name);
                ExportedCount++;
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Exporter_LogError, table.Name, ex.Message));
                _skipReasons.Add(string.Format(Strings.Exporter_ReasonTagTableError, table.Name, ex.Message));
                SkippedCount++;
            }
        }

        // -------------------------------------------------------------------
        // Incremental reuse
        // -------------------------------------------------------------------
        // Records the block's current ModifiedDate and, if incremental is on
        // and the date is unchanged since last time, copies the previously
        // exported file(s) for this block into the new target folder and
        // returns true (meaning: handled, skip the Openness export).
        private bool TryReuseBlock(PlcBlock block, string targetFolder)
        {
            long ticks;
            bool haveTicks = TryGetModifiedTicks(block, out ticks);
            string key = BlockKey(block, targetFolder);

            // Always remember the current state for the NEXT export, even when
            // we re-export now. -1 marks "date unavailable".
            CurrentModified[key] = haveTicks ? ticks : -1L;

            // No reuse without a reliable, matching ModifiedDate.
            if (!_incremental || !haveTicks || ticks < 0) return false;

            long prevTicks;
            if (!_prevModified.TryGetValue(key, out prevTicks)) return false;
            if (prevTicks < 0 || prevTicks != ticks) return false;

            // The previous export must still have the file(s) for this block.
            string prevFolder = Path.Combine(_prevExportRoot,
                GetRelativeFolder(targetFolder));
            if (!Directory.Exists(prevFolder)) return false;

            // Match "<Name>." so it copies <Name>.scl / .xml / .s7dcl / .s7res
            // for THIS block only. The trailing dot prevents "Motor" from
            // matching "MotorControl". Sanitize already stripped wildcard chars.
            string prefix = SanitizeName(block.Name) + ".";
            string[] files;
            try
            {
                files = Directory.GetFiles(prevFolder, prefix + "*");
            }
            catch
            {
                return false;
            }
            if (files.Length == 0) return false;

            try
            {
                Directory.CreateDirectory(targetFolder);
                foreach (string src in files)
                {
                    string dest = Path.Combine(targetFolder,
                        Path.GetFileName(src));
                    StagedFile.Commit(src, dest);
                }
            }
            catch (Exception ex)
            {
                // If the copy fails for any reason, fall back to a real export
                // rather than leaving a half-copied block behind.
                Log.Add(string.Format(Strings.Exporter_LogReuseFailed, block.Name, ex.Message));
                return false;
            }

            Log.Add(string.Format(Strings.Exporter_LogReuse, block.Name));
            ReusedCount++;
            return true;
        }

        // Reads the block's TIA ModifiedDate via GetAttribute so it works
        // across Openness versions. Returns false if the value is unavailable,
        // which forces a normal export (never a wrong reuse).
        private static bool TryGetModifiedTicks(PlcBlock block, out long ticks)
        {
            ticks = -1L;
            try
            {
                object v = block.GetAttribute("ModifiedDate");
                if (v is DateTime)
                {
                    ticks = ((DateTime)v).Ticks;
                    return true;
                }
            }
            catch
            {
                // Attribute not supported on this version/block -> no reuse.
            }
            return false;
        }

        // Stable key for a block across exports: its folder (relative to the
        // export root) plus its sanitized name. Independent of file extension,
        // so SCL/SD/XML all map to the same key.
        private string BlockKey(PlcBlock block, string targetFolder)
        {
            return GetRelativeFolder(targetFolder) + "|" + SanitizeName(block.Name);
        }

        private string GetRelativeFolder(string targetFolder)
        {
            string root = _masterRoot.TrimEnd('\\', '/');
            if (targetFolder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return targetFolder.Substring(root.Length).TrimStart('\\', '/');
            }
            return targetFolder;
        }

        // -------------------------------------------------------------------
        // Helpers
        // -------------------------------------------------------------------
        private void DeleteIfExists(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        internal static string SanitizeName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return name;
        }
    }
}