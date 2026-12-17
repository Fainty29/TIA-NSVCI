using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.ExternalSources;

namespace TiaNsvci
{
    // Imports blocks FROM the master INTO the live TIA project (Schritt 2).
    // XML files  -> direct block import (overwrites existing).
    // SCL files  -> via external source, then generate blocks.
    // SD pairs   -> documents import (.s7dcl + .s7res, overwrites existing).
    // This WRITES into the real project, so the caller must back up first.
    public class BlockImporter
    {
        public List<string> Log { get; } = new List<string>();
        public int ImportedCount { get; private set; }
        public int FailedCount { get; private set; }

        private readonly PlcSoftware _plcSoftware;

        public BlockImporter(PlcSoftware plcSoftware)
        {
            _plcSoftware = plcSoftware;
        }

        // SCL files one by one, in any order. Counts and logs each file once,
        // a failure with its last error.
        public void ImportSclFiles(IList<string> sclPaths)
        {
            var failed = ImportInPasses(sclPaths, ImportScl);
            foreach (KeyValuePair<string, Exception> f in failed)
            {
                Log.Add(string.Format(Strings.Importer_LogError, Path.GetFileName(f.Key), f.Value.Message));
            }
            ImportedCount += sclPaths.Count - failed.Count;
            FailedCount += failed.Count;
        }

        // Retries the failed files as long as a pass brings at least one in:
        // a block that uses another one as type or multi-instance fails until
        // that one is there. Returns what is left, with the last error.
        internal static List<KeyValuePair<string, Exception>> ImportInPasses(
            IEnumerable<string> files, Action<string> import)
        {
            List<string> pending = files.ToList();
            while (true)
            {
                var failed = new List<KeyValuePair<string, Exception>>();
                foreach (string f in pending)
                {
                    try { import(f); }
                    catch (Exception ex) { failed.Add(new KeyValuePair<string, Exception>(f, ex)); }
                }
                if (failed.Count == 0 || failed.Count == pending.Count) return failed;
                pending = failed.Select(f => f.Key).ToList();
            }
        }

        // Import a single file (decided by extension) into the project.
        // masterFilePath is the file in the master folder to bring in.
        public void ImportFile(string masterFilePath)
        {
            string ext = Path.GetExtension(masterFilePath).ToLowerInvariant();

            try
            {
                if (ext == ".xml")
                {
                    ImportXml(masterFilePath);
                }
                else if (ext == ".scl")
                {
                    ImportScl(masterFilePath);
                }
                else if (ext == ".s7dcl")
                {
                    // SD pair: the .s7dcl is the entry point; TIA reads its
                    // sibling .s7res from the same folder.
                    ImportSd(masterFilePath);
                }
                else if (ext == ".s7res")
                {
                    // The resource half of an SD pair is never imported on its
                    // own - it is brought in via the matching .s7dcl. Skip
                    // quietly so it is not double-counted or treated as an
                    // unknown format.
                    Log.Add(string.Format(Strings.Importer_LogSkipSdResource, Path.GetFileName(masterFilePath)));
                    return;
                }
                else
                {
                    Log.Add(string.Format(Strings.Importer_LogSkipUnknown, Path.GetFileName(masterFilePath)));
                    return;
                }

                ImportedCount++;
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Importer_LogError, Path.GetFileName(masterFilePath), ex.Message));
                FailedCount++;
            }
        }

        // XML -> import into the correct object tree. The exporter sorts XML
        // into folders: PlcTags (tag tables), PlcDataTypes (UDTs), everything
        // else are program blocks (ProgramBlocks). We detect the kind from the
        // path so each XML lands in the right composition (tag tables and UDTs
        // cannot be imported into BlockGroup.Blocks).
        //
        // The exporter also mirrors the TIA group hierarchy as subfolders, so
        // the file's path carries the user group the object lives in - and we
        // must import into THAT group, not the root. UDT/tag-table/block names
        // are unique PLC-wide, so importing a changed object that really lives
        // in a subgroup into the ROOT composition makes Openness try to CREATE
        // it and fail with "a program element with this fully qualified name
        // already exists in the CPU" instead of overriding it in place.
        private void ImportXml(string xmlPath)
        {
            string normalized = xmlPath.Replace('\\', '/');
            var file = new FileInfo(xmlPath);

            if (PathContainsFolder(normalized, "PlcTags"))
            {
                ResolveTagTableComposition(
                        SubGroupSegments(normalized, "PlcTags"))
                    .Import(file, ImportOptions.Override);
                Log.Add(string.Format(Strings.Importer_LogTagsImported, Path.GetFileName(xmlPath)));
            }
            else if (PathContainsFolder(normalized, "PlcDataTypes"))
            {
                ResolveTypeComposition(
                        SubGroupSegments(normalized, "PlcDataTypes"))
                    .Import(file, ImportOptions.Override);
                Log.Add(string.Format(Strings.Importer_LogUdtImported, Path.GetFileName(xmlPath)));
            }
            else
            {
                ResolveBlockComposition(
                        SubGroupSegments(normalized, "ProgramBlocks"))
                    .Import(file, MayOverride(xmlPath) ? ImportOptions.Override : ImportOptions.None);
                Log.Add(string.Format(Strings.Importer_LogXmlImported, Path.GetFileName(xmlPath)));
            }
        }

        // A DB exported as InstanceDB (here: UDT-typed, see ImportService) is
        // only ever created. With None, TIA itself rejects the import if the
        // DB exists after all, e.g. created after the plan was made.
        internal static bool MayOverride(string xmlPath)
        {
            return File.ReadAllText(xmlPath, Encoding.UTF8)
                .IndexOf("SW.Blocks.InstanceDB", StringComparison.Ordinal) < 0;
        }

        // True if the given (forward-slash) path has a folder segment that
        // equals 'folder'. Avoids false matches on partial names.
        private static bool PathContainsFolder(string normalizedPath,
            string folder)
        {
            foreach (string seg in normalizedPath.Split('/'))
            {
                if (seg.Equals(folder, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        // The folder segments BETWEEN the kind's root folder (e.g.
        // "PlcDataTypes") and the file name - i.e. the user group path the
        // object lives in. Empty => the object sits directly in the root group,
        // which is also the safe fallback when the root folder is not on the
        // path at all (older layouts, single-file imports from a temp dir).
        private static List<string> SubGroupSegments(string normalizedPath,
            string rootFolder)
        {
            string[] segs = normalizedPath.Split('/');

            int rootIdx = -1;
            for (int i = 0; i < segs.Length; i++)
            {
                if (segs[i].Equals(rootFolder,
                    StringComparison.OrdinalIgnoreCase))
                {
                    rootIdx = i;
                    break;
                }
            }

            var groupPath = new List<string>();
            if (rootIdx < 0) return groupPath;

            // Everything between the root folder and the file name is a group.
            for (int i = rootIdx + 1; i < segs.Length - 1; i++)
            {
                if (!string.IsNullOrEmpty(segs[i])) groupPath.Add(segs[i]);
            }
            return groupPath;
        }

        // Find-or-create the nested user group described by 'segments' and
        // return the composition to import into. An existing group is matched
        // by comparing the SAME SanitizeName the exporter used to build the
        // folder name, so we reuse the real group instead of creating a
        // duplicate next to it. The three kinds (types/tags/blocks) are
        // separate Openness object trees with no shared base type, so - like
        // the exporter's three Export*Group passes - they get one helper each.
        private PlcTypeComposition ResolveTypeComposition(
            List<string> segments)
        {
            PlcTypeUserGroupComposition groups = _plcSoftware.TypeGroup.Groups;
            PlcTypeComposition types = _plcSoftware.TypeGroup.Types;
            foreach (string seg in segments)
            {
                PlcTypeUserGroup grp = null;
                foreach (PlcTypeUserGroup g in groups)
                {
                    if (BlockExporter.SanitizeName(g.Name).Equals(seg,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        grp = g;
                        break;
                    }
                }
                if (grp == null) grp = groups.Create(seg);
                groups = grp.Groups;
                types = grp.Types;
            }
            return types;
        }

        private PlcTagTableComposition ResolveTagTableComposition(
            List<string> segments)
        {
            PlcTagTableUserGroupComposition groups =
                _plcSoftware.TagTableGroup.Groups;
            PlcTagTableComposition tables =
                _plcSoftware.TagTableGroup.TagTables;
            foreach (string seg in segments)
            {
                PlcTagTableUserGroup grp = null;
                foreach (PlcTagTableUserGroup g in groups)
                {
                    if (BlockExporter.SanitizeName(g.Name).Equals(seg,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        grp = g;
                        break;
                    }
                }
                if (grp == null) grp = groups.Create(seg);
                groups = grp.Groups;
                tables = grp.TagTables;
            }
            return tables;
        }

        private PlcBlockComposition ResolveBlockComposition(
            List<string> segments)
        {
            PlcBlockUserGroup grp = ResolveBlockUserGroup(segments);
            return grp == null ? _plcSoftware.BlockGroup.Blocks : grp.Blocks;
        }

        // Like ResolveBlockComposition, but returns the USER GROUP itself (not
        // its block composition), find-or-created. Returns null for the root
        // group (empty segments), because the root is a PlcBlockGroup, not a
        // PlcBlockUserGroup. Needed for the group-targeted overload of
        // GenerateBlocksFromSource (see GenerateInto).
        private PlcBlockUserGroup ResolveBlockUserGroup(List<string> segments)
        {
            if (segments == null || segments.Count == 0) return null;

            PlcBlockUserGroupComposition groups =
                _plcSoftware.BlockGroup.Groups;
            PlcBlockUserGroup current = null;
            foreach (string seg in segments)
            {
                PlcBlockUserGroup grp = null;
                foreach (PlcBlockUserGroup g in groups)
                {
                    if (BlockExporter.SanitizeName(g.Name).Equals(seg,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        grp = g;
                        break;
                    }
                }
                if (grp == null) grp = groups.Create(seg);
                current = grp;
                groups = grp.Groups;
            }
            return current;
        }

        // Generate the blocks of an external source INTO the given target user
        // group. SCL generation historically always created blocks in the PLC
        // root; the V20 group-targeted overload places them in the right group
        // instead. A null target means the root group (the parameterless
        // overload). GenerateBlockOption.None keeps the old all-or-nothing
        // error behavior (throws + rolls back that source on error), which the
        // batch import relies on for its per-file fallback.
        private static void GenerateInto(PlcExternalSource src,
            PlcBlockUserGroup target)
        {
            if (target == null)
            {
                src.GenerateBlocksFromSource(GenerateBlockOption.None);
            }
            else
            {
                src.GenerateBlocksFromSource(target, GenerateBlockOption.None);
            }
        }

        // A root copy that was exported and deleted before generating the
        // block into its proper group. XmlPath sits alone in its own folder.
        private sealed class RootBackup
        {
            public string Name;
            public string XmlPath;
        }

        // Self-heal: if a block with this file's name already sits in the PLC
        // ROOT but belongs in a subgroup, the root copy has to go first. That
        // is exactly the mess the old root-only generation produced, and block
        // names are unique PLC-wide, so generating into the proper group while
        // the root copy exists fails with "fully qualified name already
        // exists". Name-based (the export names each .scl after its block).
        //
        // The root copy is exported to a backup BEFORE it is deleted: deleting
        // it outright lost the block whenever the following generate failed
        // (syntax error, bad encoding) - in a batch, every root copy of the
        // group. No backup -> no delete; the generate then reports the real
        // error and the block stays. Returns the backup, or null if nothing
        // was removed.
        private RootBackup BackupAndRemoveRootBlock(string sclPath,
            PlcBlockUserGroup target)
        {
            if (target == null) return null; // target IS root -> nothing to relocate

            string name = Path.GetFileNameWithoutExtension(sclPath);
            PlcBlock inRoot;
            try
            {
                inRoot = _plcSoftware.BlockGroup.Blocks.Find(name);
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Importer_LogRootCopyNotRemoved, ex.Message));
                return null;
            }
            if (inRoot == null) return null;

            string dir = Path.Combine(Path.GetTempPath(),
                "TiaNsvci_RootBackup_" + Guid.NewGuid().ToString("N"));
            var backup = new RootBackup
            {
                Name = name,
                XmlPath = Path.Combine(dir, BlockExporter.SanitizeName(name) + ".xml")
            };
            try
            {
                Directory.CreateDirectory(dir);
                inRoot.Export(new FileInfo(backup.XmlPath), ExportOptions.WithDefaults);
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Importer_LogRootCopyNotBackedUp, name, ex.Message));
                DiscardBackup(backup);
                return null;
            }

            try
            {
                inRoot.Delete();
            }
            catch (Exception ex)
            {
                // Still in place: the generate below reports the real error.
                Log.Add(string.Format(Strings.Importer_LogRootCopyNotRemoved, ex.Message));
                DiscardBackup(backup);
                return null;
            }
            Log.Add(string.Format(Strings.Importer_LogMoveFromRoot, name));
            return backup;
        }

        // Generate failed after root copies were deleted: put them back into
        // the root, i.e. the state before the import. A backup that cannot be
        // restored is KEPT on disk and its path logged for a manual re-import.
        private void RestoreRootBlocks(IEnumerable<RootBackup> backups)
        {
            foreach (RootBackup b in backups)
            {
                if (b == null) continue;
                try
                {
                    _plcSoftware.BlockGroup.Blocks.Import(
                        new FileInfo(b.XmlPath), ImportOptions.None);
                    Log.Add(string.Format(Strings.Importer_LogRootCopyRestored, b.Name));
                    DiscardBackup(b);
                }
                catch (Exception ex)
                {
                    Log.Add(string.Format(Strings.Importer_LogRootRestoreFailed,
                        b.Name, ex.Message, b.XmlPath));
                }
            }
        }

        private static void DiscardBackup(RootBackup backup)
        {
            if (backup == null) return;
            try
            {
                string dir = Path.GetDirectoryName(backup.XmlPath);
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch { /* temp leftover only; the block itself is fine */ }
        }

        // SCL -> create an external source, generate the block, clean up.
        //
        // Encoding note: TIA Openness's CreateFromFile reads the .scl using
        // the OS default ANSI codepage (Windows-1252 on German systems) when
        // the file has no BOM. Master files written by GenerateSource are
        // UTF-8 WITHOUT BOM, so umlauts silently mojibake on import:
        // "ü" (UTF-8 bytes C3 BC) is read as two Windows-1252 chars "Ã¼"
        // and stored that way in the block. Fix: hand TIA a temp copy WITH
        // a UTF-8 BOM so it detects UTF-8 reliably. The original master file
        // stays untouched.
        private void ImportScl(string sclPath)
        {
            // Use a unique temporary name for the external source.
            string srcName = "TMT_Import_"
                + Path.GetFileNameWithoutExtension(sclPath);

            string tempPath = Path.Combine(Path.GetTempPath(),
                "TMT_" + Guid.NewGuid().ToString("N") + "_"
                + Path.GetFileName(sclPath));

            try
            {
                // The master folder mirrors the TIA group tree, so the file's
                // path tells us which user group the block must land in. New
                // blocks generated from SCL used to always appear in the root;
                // generating into the resolved group fixes their placement.
                PlcBlockUserGroup target = ResolveBlockUserGroup(
                    SubGroupSegments(sclPath.Replace('\\', '/'), "ProgramBlocks"));

                // Read as UTF-8 (throws on invalid bytes so we fail loud),
                // write to temp with a UTF-8 BOM. Done before the root copy is
                // touched, so a bad file can never cost the existing block.
                string content = FolderComparer.ReadTextFile(sclPath);
                var utf8WithBom = new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: true);
                File.WriteAllText(tempPath, content, utf8WithBom);

                RootBackup backup = BackupAndRemoveRootBlock(sclPath, target);
                try
                {
                    PlcExternalSource src = _plcSoftware.ExternalSourceGroup
                        .ExternalSources.CreateFromFile(srcName, tempPath);

                    try
                    {
                        // Generating from source overwrites the matching
                        // block(s), now into the correct group.
                        GenerateInto(src, target);
                        Log.Add(string.Format(Strings.Importer_LogSclGenerated, Path.GetFileName(sclPath))
                            + (target != null ? " -> " + target.Name : ""));
                    }
                    finally
                    {
                        // Always remove the temporary external source afterwards.
                        try { src.Delete(); } catch { }
                    }
                }
                catch
                {
                    RestoreRootBlocks(new[] { backup });
                    backup = null; // restored, or kept on disk for manual restore
                    throw;
                }
                finally
                {
                    DiscardBackup(backup);
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch { }
            }
        }

        // Batch-import many SCL files through ONE external source and ONE
        // GenerateBlocksFromSource call. TIA closes the editor of every
        // overwritten block, so doing this once for the whole set (instead of
        // once per file) collapses the "close all editors" churn from N times
        // to a single time.
        //
        // SCL external sources may contain many blocks, so we simply
        // concatenate the individual .scl files into one temp source (UTF-8
        // with BOM, same encoding reasoning as ImportScl).
        //
        // Returns true if the batch generate succeeded. On ANY failure it
        // returns false WITHOUT counting anything, so the caller can fall back
        // to per-file ImportFile - that pinpoints the offending block and still
        // gets the healthy ones in.
        public bool ImportSclBatch(IList<string> sclPaths)
        {
            if (sclPaths == null || sclPaths.Count == 0) return true;
            if (sclPaths.Count == 1)
            {
                // No batching benefit for a single file - use the normal path
                // so its success is counted and logged like any other import.
                ImportFile(sclPaths[0]);
                return true;
            }

            // Group the files by their target user group (derived from each
            // file's folder path). GenerateBlocksFromSource targets ONE group
            // per call, so a batch spanning several groups needs one generate
            // per group - still far fewer editor-close cycles than per-file.
            var filesByKey = new Dictionary<string, List<string>>(
                StringComparer.OrdinalIgnoreCase);
            var segsByKey = new Dictionary<string, List<string>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (string p in sclPaths)
            {
                List<string> segs = SubGroupSegments(
                    p.Replace('\\', '/'), "ProgramBlocks");
                string key = string.Join("/", segs);
                if (!filesByKey.ContainsKey(key))
                {
                    filesByKey[key] = new List<string>();
                    segsByKey[key] = segs;
                }
                filesByKey[key].Add(p);
            }

            try
            {
                foreach (KeyValuePair<string, List<string>> kv in filesByKey)
                {
                    PlcBlockUserGroup target =
                        ResolveBlockUserGroup(segsByKey[kv.Key]);
                    var backups = new List<RootBackup>();
                    try
                    {
                        foreach (string p in kv.Value)
                        {
                            RootBackup b = BackupAndRemoveRootBlock(p, target);
                            if (b != null) backups.Add(b);
                        }
                        GenerateBatchInto(kv.Value, target); // throws on error
                    }
                    catch
                    {
                        // Only THIS group's root copies: earlier groups were
                        // generated fine. The per-file fallback relocates the
                        // restored copies again, each with its own backup.
                        RestoreRootBlocks(backups);
                        backups.Clear();
                        throw;
                    }
                    finally
                    {
                        foreach (RootBackup b in backups) DiscardBackup(b);
                    }
                }

                // Success: count and log every file in the batch.
                foreach (string p in sclPaths)
                {
                    Log.Add(string.Format(Strings.Importer_LogSclGeneratedBatch, Path.GetFileName(p)));
                    ImportedCount++;
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Importer_LogBatchFailed, ex.Message));
                return false;
            }
        }

        // Concatenate the given .scl files into one temporary external source
        // and generate them INTO the target user group (null = root), in a
        // single GenerateBlocksFromSource call. Throws on generation error
        // (GenerateBlockOption.None) so the batch caller can fall back to
        // per-file import. UTF-8-with-BOM for the same encoding reason as
        // ImportScl. Always cleans up its temp file and external source.
        private void GenerateBatchInto(IList<string> files,
            PlcBlockUserGroup target)
        {
            string srcName = "TMT_ImportBatch_" + Guid.NewGuid().ToString("N");
            string tempPath = Path.Combine(Path.GetTempPath(),
                "TMT_Batch_" + Guid.NewGuid().ToString("N") + ".scl");

            try
            {
                var sb = new StringBuilder();
                foreach (string p in files)
                {
                    sb.AppendLine(FolderComparer.ReadTextFile(p));
                    sb.AppendLine();
                }

                var utf8WithBom = new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: true);
                File.WriteAllText(tempPath, sb.ToString(), utf8WithBom);

                PlcExternalSource src = _plcSoftware.ExternalSourceGroup
                    .ExternalSources.CreateFromFile(srcName, tempPath);
                try
                {
                    GenerateInto(src, target);
                }
                finally
                {
                    try { src.Delete(); } catch { }
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch { }
            }
        }

        // SD pair (.s7dcl + .s7res) -> PlcBlockComposition.ImportFromDocuments
        // (V20 documents API). TIA reads <name>.s7dcl and <name>.s7res from
        // the folder itself. Called directly, not via reflection: a reflection
        // lookup with a wrong parameter list silently found nothing and sent
        // SD files to the external-source route, which TIA rejects for .s7dcl
        // ("file name extension 's7dcl' is not supported").
        //
        // Known limitation (Siemens bug): importing LAD SD blocks requires the
        // .s7res to contain en-US tags for all items, else the import fails.
        private void ImportSd(string declPath)
        {
            string baseName = Path.GetFileNameWithoutExtension(declPath);
            string dir = Path.GetDirectoryName(declPath);
            string resPath = Path.Combine(dir, baseName + ".s7res");

            if (!File.Exists(resPath))
            {
                // Incomplete pair - do not attempt a half import.
                throw new FileNotFoundException(
                    string.Format(Strings.Importer_ResMissing, Path.GetFileName(resPath)));
            }

            // Same group resolution as XML: in the root composition, a block
            // that lives in a subgroup is not overridden in place.
            PlcBlockComposition blocks = ResolveBlockComposition(
                SubGroupSegments(declPath.Replace('\\', '/'), "ProgramBlocks"));

            // SkipInactiveCultures: texts in languages the project has not
            // enabled are dropped, instead of failing the import or switching
            // project languages on as a side effect.
            DocumentImportResultForBlocks result = blocks.ImportFromDocuments(
                new DirectoryInfo(dir), baseName,
                ImportDocumentOptions.Override
                    | ImportDocumentOptions.SkipInactiveCultures);

            // The API can report a failure in its result instead of throwing;
            // unchecked, a failed import would be counted as imported.
            if (result.State == DocumentResultState.Failure)
            {
                throw new InvalidOperationException(
                    string.Format(Strings.Importer_SdFailed, FormatMessages(result)));
            }

            Log.Add(string.Format(Strings.Importer_LogSdImported, baseName)
                + (result.State == DocumentResultState.PartialSuccess
                    ? " " + string.Format(Strings.Importer_PartialSuffix, FormatMessages(result))
                    : ""));
        }

        // One indented line per TIA message, for the result dialog and log.
        private static string FormatMessages(DocumentImportResult result)
        {
            var sb = new StringBuilder();
            foreach (DocumentResultMessage m in result.Messages)
            {
                sb.AppendLine();
                sb.Append("   ").Append(m.Message);
            }
            return sb.ToString();
        }
    }
}