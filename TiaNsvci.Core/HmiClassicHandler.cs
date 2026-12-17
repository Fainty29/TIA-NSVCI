using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.HmiUnified;

namespace TiaNsvci
{
    // Shared flow of the classic WinCC handlers for screens, pop-ups,
    // templates, slide-ins and tag tables (audit F-17): counters and log,
    // export per device with staged writes, and the single-file import with
    // its connection-lost handling. Openness has no common base type that
    // carries Export/Import for these objects, so each subclass keeps its
    // typed composition access (ExportDevice, ImportInto) - no reflection.
    public abstract class HmiClassicHandler
    {
        public List<string> Log { get; } = new List<string>();
        public int ExportedCount { get; private set; }
        public int ImportedCount { get; private set; }
        public int FailedCount { get; private set; }

        // Set when a TIA object turned out to be disposed mid-operation (TIA was
        // closed/crashed). The caller should stop the batch and reconnect
        // instead of hammering a dead session.
        public bool ConnectionLost { get; private set; }

        // Optional, for long runs (audit F-18 Teil 2): checked between two
        // exported objects, never inside one Openness call. A cancel throws
        // OperationCanceledException. Defaults change nothing.
        public CancellationToken Cancellation { get; set; }
        public IProgress<OperationProgress> Progress { get; set; }

        private const string HmiRootFolder = "HMI";

        // Folder below HMI/<device>/ ("Screens", "Tags", ...).
        protected abstract string KindFolder { get; }

        // Object name in log lines (Strings.Hmi_Obj...).
        protected abstract string ObjectLabel { get; }

        // Kind name in summaries (Strings.Kind_Hmi...).
        protected abstract string KindLabel { get; }

        // Log line when the project has only WinCC Unified devices.
        protected abstract string UnifiedOnlyText { get; }

        // Export every object of one device into 'dir' (its kind folder).
        protected abstract void ExportDevice(HmiTarget hmi, string dir, string hmiName);

        // Import one master file into the device. 'subFolders' are the user
        // folders below the kind folder (MasterLayout.HmiSubFolders).
        protected abstract void ImportInto(HmiTarget hmi, List<string> subFolders, FileInfo file);

        // ---- export -----------------------------------------------------

        public string ExportToFolder(Project project, string masterRoot)
        {
            var classic = new List<HmiTarget>();
            var unified = new List<HmiSoftware>();
            HmiTextListHandler.CollectHmi(project, classic, unified);

            if (classic.Count == 0)
            {
                Log.Add(unified.Count > 0
                    ? UnifiedOnlyText
                    : Strings.Hmi_NoClassicDevices);
                return string.Format(Strings.Hmi_NothingToExport, KindLabel);
            }

            foreach (HmiTarget hmi in classic)
            {
                ExportDevice(hmi, KindDir(masterRoot, hmi.Name), hmi.Name);
            }

            return string.Format(Strings.Hmi_ExportSummary, KindLabel,
                ExportedCount, FailedCount);
        }

        // Export one object to <dir>/<file name>.xml. Staged: the master file
        // is only replaced once the export succeeded. A failure is logged and
        // counted; the batch goes on.
        protected void ExportOne(string dir, string hmiName,
            Func<string> objectName, Action<FileInfo> export,
            bool sanitizeFileName = true)
        {
            Cancellation.ThrowIfCancellationRequested();
            string name = null;
            try
            {
                name = objectName();
                string xml = Path.Combine(dir,
                    (sanitizeFileName ? BlockExporter.SanitizeName(name) : name) + ".xml");
                StagedFile.Write(xml, staged =>
                {
                    export(new FileInfo(staged));
                    HmiTextListHandler.StripVolatileMetadata(staged);
                });
                Log.Add(string.Format(Strings.Hmi_LogExported, ObjectLabel, hmiName, name));
                ExportedCount++;
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.Hmi_LogExportError,
                    ObjectLabel, hmiName, name ?? objectName(), ex.Message));
                FailedCount++;
            }
            OperationProgress.Report(Progress, KindLabel, ExportedCount + FailedCount, 0);
        }

        // ---- single-file import (take-over routing) ---------------------

        // Import one file (as selected in the compare) into the device and
        // user folder its master path encodes (HMI/<device>/<Kind>/<sub...>/).
        public void ImportSingleFile(Project project, string masterFile, string masterRoot)
        {
            // Device and sub folders at their fixed positions in the master-
            // relative path; the master root itself is never parsed.
            string[] rel = MasterLayout.RelativeSegments(masterRoot, masterFile);
            string device = MasterLayout.IsHmiKind(rel, KindFolder)
                ? MasterLayout.HmiDevice(rel) : null;
            if (device == null)
            {
                Log.Add(string.Format(Strings.Hmi_PathNotRecognized, ObjectLabel, masterFile));
                FailedCount++;
                return;
            }

            var classic = new List<HmiTarget>();
            var unified = new List<HmiSoftware>();
            try { HmiTextListHandler.CollectHmi(project, classic, unified); }
            catch (EngineeringObjectDisposedException)
            {
                ConnectionLost = true;
                Log.Add(string.Format(Strings.Hmi_ConnectionLostAborted,
                    Path.GetFileName(masterFile)));
                FailedCount++;
                return;
            }

            foreach (HmiTarget hmi in classic)
            {
                // Cache the name once: if we touch hmi.Name again later (e.g. in
                // a catch block) after TIA has gone away, that access itself
                // throws EngineeringObjectDisposedException and would crash the
                // app. Reading it here, guarded, keeps every later log safe.
                string hmiName;
                try { hmiName = hmi.Name; }
                catch (EngineeringObjectDisposedException)
                {
                    ConnectionLost = true;
                    Log.Add(string.Format(Strings.Hmi_ConnectionLostAborted,
                        Path.GetFileName(masterFile)));
                    FailedCount++;
                    return;
                }

                if (!BlockExporter.SanitizeName(hmiName)
                        .Equals(device, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    ImportInto(hmi, MasterLayout.HmiSubFolders(rel), new FileInfo(masterFile));
                    Log.Add(string.Format(Strings.Hmi_LogImported, ObjectLabel,
                        hmiName, Path.GetFileName(masterFile)));
                    ImportedCount++;
                }
                catch (EngineeringObjectDisposedException)
                {
                    ConnectionLost = true;
                    Log.Add(string.Format(Strings.Hmi_ConnectionLostDuringImport,
                        Path.GetFileName(masterFile)));
                    FailedCount++;
                }
                catch (Exception ex)
                {
                    Log.Add(string.Format(Strings.Hmi_LogImportError, ObjectLabel,
                        hmiName, Path.GetFileName(masterFile), ex.Message));
                    FailedCount++;
                }
                return;
            }

            Log.Add(string.Format(Strings.Hmi_NoMatchingDevice, device,
                Path.GetFileName(masterFile)));
            FailedCount++;
        }

        // ---- helpers ----------------------------------------------------

        // The user folder whose (sanitized) name matches 'segment', case-
        // insensitive, or null. Callers create it when missing.
        protected static TFolder FindFolder<TFolder>(IEnumerable<TFolder> folders,
            Func<TFolder, string> name, string segment) where TFolder : class
        {
            foreach (TFolder f in folders)
            {
                if (BlockExporter.SanitizeName(name(f)).Equals(segment,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return f;
                }
            }
            return null;
        }

        private string KindDir(string masterRoot, string hmiName)
        {
            return Path.Combine(masterRoot, HmiRootFolder,
                BlockExporter.SanitizeName(hmiName), KindFolder);
        }
    }
}
