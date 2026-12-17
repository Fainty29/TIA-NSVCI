using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.Hmi.Faceplate;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.Types;

namespace TiaNsvci
{
    // Exports/imports classic WinCC HMI faceplates (Bildbausteine) to/from the
    // master. Faceplates are fundamentally different from screens/popups/
    // templates and are handled accordingly (all verified against the V20 DLL):
    //
    //   * they are LIBRARY TYPES, not screen objects - they live project-wide
    //     in Project.ProjectLibrary.TypeFolder (.Types + nested .Folders), NOT
    //     per HMI device, so the master layout is a top-level tree:
    //         Faceplates/<subfolder...>/<FaceplateName>/<document set>
    //
    //   * they are VERSIONED: each FaceplateLibraryType has one or more
    //     FaceplateLibraryTypeVersion. We export the default version.
    //
    //   * they export as a DOCUMENT SET (a directory of files), not a single
    //     XML, via LibraryTypeVersion.ExportAsDocuments(dir, baseName, format,
    //     options). The round-trip back is LibraryTypeComposition
    //     .CreateFromDocuments(dir, baseName, options) - there is NO per-file
    //     Import for library types. So import works per faceplate directory,
    //     never per single file; the compare flows hand us the changed files
    //     and we de-duplicate them to their type directories here.
    //
    // Import mutates the project library with versioning semantics and could
    // not be verified against real faceplate data here - it is best-effort and
    // logs the transfer result/messages per faceplate. A .zap project
    // archive taken beforehand is the safety net.
    public class HmiFaceplateHandler
    {
        public List<string> Log { get; } = new List<string>();
        public int ExportedCount { get; private set; }
        public int ImportedCount { get; private set; }
        public int FailedCount { get; private set; }

        // Set when a TIA object turned out to be disposed mid-operation (TIA was
        // closed/crashed); the caller should stop the batch and reconnect.
        public bool ConnectionLost { get; private set; }

        private const string FaceplatesRoot = "Faceplates";

        // Optional, for long runs (audit F-18 Teil 2): checked between two
        // exported objects, never inside one Openness call. A cancel throws
        // OperationCanceledException. Defaults change nothing.
        public CancellationToken Cancellation { get; set; }
        public IProgress<OperationProgress> Progress { get; set; }

        // ---- export -----------------------------------------------------

        public string ExportToFolder(Project project, string masterRoot)
        {
            ProjectLibrary lib = project.ProjectLibrary;
            if (lib == null)
            {
                Log.Add(Strings.Faceplate_NoLibrary);
                return Strings.Faceplate_NothingToExport;
            }

            string baseDir = Path.Combine(masterRoot, FaceplatesRoot);
            ExportLevel(lib.TypeFolder.Types, lib.TypeFolder.Folders, baseDir);

            if (ExportedCount == 0 && FailedCount == 0)
            {
                Log.Add(Strings.Faceplate_NoneFound);
            }
            return string.Format(Strings.Hmi_ExportSummary, Strings.Kind_HmiFaceplates,
                ExportedCount, FailedCount);
        }

        private void ExportLevel(LibraryTypeComposition types,
            LibraryTypeUserFolderComposition folders, string dir)
        {
            foreach (LibraryType t in types)
            {
                FaceplateLibraryType fp = t as FaceplateLibraryType;
                if (fp == null) continue;   // only faceplates, skip other types
                Cancellation.ThrowIfCancellationRequested();
                ExportFaceplate(fp, dir);
                OperationProgress.Report(Progress, Strings.Kind_HmiFaceplates,
                    ExportedCount + FailedCount, 0);
            }

            foreach (LibraryTypeUserFolder f in folders)
            {
                string sub = Path.Combine(dir, BlockExporter.SanitizeName(f.Name));
                ExportLevel(f.Types, f.Folders, sub);
            }
        }

        private void ExportFaceplate(FaceplateLibraryType fp, string parentDir)
        {
            try
            {
                LibraryTypeVersion version = PickVersion(fp);
                if (version == null)
                {
                    Log.Add(string.Format(Strings.Faceplate_LogNoVersion, fp.Name));
                    FailedCount++;
                    return;
                }

                // Single-file XML export, like screens - no export format needed.
                // (ExportAsDocuments would be round-trippable via
                // CreateFromDocuments, but GetSupportedExportFormats() returns
                // nothing for these faceplates, so that path is unavailable.
                // Library types have no single-file re-import, so this is
                // export-only: good enough for versioning/compare in the master.)
                Directory.CreateDirectory(parentDir);
                string xml = Path.Combine(parentDir,
                    BlockExporter.SanitizeName(fp.Name) + ".xml");
                // Staged: the master file is only replaced once the export succeeded.
                StagedFile.Write(xml, staged =>
                {
                    version.Export(new FileInfo(staged), ExportOptions.WithDefaults);
                    HmiTextListHandler.StripVolatileMetadata(staged);
                });
                Log.Add(string.Format(Strings.Faceplate_LogExported, fp.Name, version.VersionNumber));
                ExportedCount++;
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Faceplate_LogError, fp.Name, ex.Message));
                FailedCount++;
            }
        }

        // The default version, or - if none is flagged - the highest version.
        private static LibraryTypeVersion PickVersion(FaceplateLibraryType fp)
        {
            LibraryTypeVersion best = null;
            foreach (LibraryTypeVersion v in fp.Versions)
            {
                if (v.IsDefault) return v;
                if (best == null || v.VersionNumber > best.VersionNumber)
                    best = v;
            }
            return best;
        }

        // ---- import -----------------------------------------------------

        // 'path' is master-relative: Faceplates/... as the first segment
        // (MasterLayout). A PLC group or a master root named "Faceplates"
        // no longer matches. A rooted path gives false.
        public static bool IsFaceplateFile(string path)
        {
            return MasterLayout.IsFaceplate(MasterLayout.RelativeSegments(null, path));
        }

        // Round-import of faceplates is NOT supported: faceplates are library
        // types, and TIA Openness offers no single-file re-import for them. The
        // document round-trip (ExportAsDocuments -> CreateFromDocuments) is also
        // unavailable here because GetSupportedExportFormats() returns nothing
        // (see ExportFaceplate), so the master holds single-file XML snapshots
        // that are export-only. Changes are taken back into a project manually
        // in TIA. This method is kept so the compare flows can route faceplate
        // files here and log a clear note instead of sending them to the PLC
        // block importer.
        public void ImportChangedFiles(Project project,
            IEnumerable<string> masterFiles, string masterRoot)
        {
            int n = 0;
            foreach (string f in masterFiles) n++;
            if (n == 0) return;
            Log.Add(string.Format(Strings.Faceplate_ImportUnsupported, n));
        }
    }
}
