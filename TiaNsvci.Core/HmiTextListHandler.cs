using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Hmi;
using Siemens.Engineering.Hmi.TextGraphicList;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.TextGraphicList;

namespace TiaNsvci
{
    // Exports/imports HMI text lists to/from the master folder, as a dedicated
    // on-demand sync (independent of the PLC block compare, so HMI XML never
    // gets mistaken for a PLC block).
    //
    // Two HMI worlds, two API shapes (verified against the V20 DLL):
    //   * Classic WinCC Comfort/Advanced  -> HmiTarget.TextLists
    //       export per list : TextList.Export(FileInfo, ExportOptions)
    //       import          : TextListComposition.Import(FileInfo, ImportOptions)
    //   * WinCC Unified -> HmiSoftware.HmiTextLists (and HmiSystemTextLists)
    //       export/import   : composition-level Export/Import(DirectoryInfo, name)
    //
    // Layout in the master:
    //   HMI/<HmiName>/TextLists/<ListName>.xml        (classic, one per list)
    //   HMI/<HmiName>/TextLists/_unified/<name>.*      (unified composition dump)
    public class HmiTextListHandler
    {
        public List<string> Log { get; } = new List<string>();
        public int ExportedCount { get; private set; }
        public int ImportedCount { get; private set; }
        public int FailedCount { get; private set; }

        // Set when a TIA object turned out to be disposed mid-operation (TIA was
        // closed/crashed); the caller should stop the batch and reconnect.
        public bool ConnectionLost { get; private set; }

        private const string HmiRootFolder = "HMI";
        private const string TextListsFolder = "TextLists";
        private const string UnifiedSubFolder = "_unified";
        private const string UnifiedExportBaseName = "HmiTextLists";

        // Remembers which Unified composition folders were already imported in
        // this handler instance, so selecting several Unified files for the
        // same device imports the (directory-based) composition only once.
        private readonly HashSet<string> _unifiedImported =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ---- discovery --------------------------------------------------

        // Collect every HMI software in the project, split by world. Recurses
        // the device-item tree (an HmiTarget/HmiSoftware can sit on a nested
        // item), mirroring FindFirstPlcSoftware but for HMI.
        public static void CollectHmi(Project project,
            List<HmiTarget> classic, List<HmiSoftware> unified)
        {
            if (project == null) return;
            foreach (Device device in project.Devices)
            {
                foreach (DeviceItem item in device.DeviceItems)
                {
                    CollectFromItem(item, classic, unified);
                }
            }
        }

        private static void CollectFromItem(DeviceItem item,
            List<HmiTarget> classic, List<HmiSoftware> unified)
        {
            try
            {
                SoftwareContainer container =
                    item.GetService<SoftwareContainer>();
                if (container != null)
                {
                    if (container.Software is HmiTarget ht) classic.Add(ht);
                    else if (container.Software is HmiSoftware hs) unified.Add(hs);
                }
            }
            catch
            {
                // A device item without a software container just has no HMI.
            }

            foreach (DeviceItem sub in item.DeviceItems)
            {
                CollectFromItem(sub, classic, unified);
            }
        }

        // ---- export -----------------------------------------------------

        // Optional, for long runs (audit F-18 Teil 2): checked between two
        // exported objects, never inside one Openness call. A cancel throws
        // OperationCanceledException. Defaults change nothing.
        public CancellationToken Cancellation { get; set; }
        public IProgress<OperationProgress> Progress { get; set; }

        public string ExportToFolder(Project project, string masterRoot)
        {
            var classic = new List<HmiTarget>();
            var unified = new List<HmiSoftware>();
            CollectHmi(project, classic, unified);

            if (classic.Count == 0 && unified.Count == 0)
            {
                Log.Add(Strings.TextListHmi_NoDevices);
                return Strings.TextListHmi_NoDeviceSummary;
            }

            foreach (HmiTarget hmi in classic) ExportClassic(hmi, masterRoot);
            foreach (HmiSoftware hmi in unified) ExportUnified(hmi, masterRoot);

            return string.Format(Strings.Hmi_ExportSummary, Strings.Kind_HmiTextLists,
                ExportedCount, FailedCount);
        }

        private void ExportClassic(HmiTarget hmi, string masterRoot)
        {
            string dir = TextListDir(masterRoot, hmi.Name);
            Directory.CreateDirectory(dir);

            foreach (TextList tl in hmi.TextLists)
            {
                Cancellation.ThrowIfCancellationRequested();
                try
                {
                    string xml = Path.Combine(dir,
                        BlockExporter.SanitizeName(tl.Name) + ".xml");
                    // Staged: the master file is only replaced once the export succeeded.
                    StagedFile.Write(xml, staged =>
                    {
                        tl.Export(new FileInfo(staged), ExportOptions.WithDefaults);
                        StripVolatileMetadata(staged);
                    });
                    Log.Add(string.Format(Strings.TextListHmi_LogClassicExported,
                        hmi.Name, tl.Name));
                    ExportedCount++;
                }
                catch (Exception ex)
                {
                    Log.Add(string.Format(Strings.Hmi_LogExportError, Strings.Hmi_ObjTextList,
                        hmi.Name, tl.Name, ex.Message));
                    FailedCount++;
                }
                ReportExportProgress();
            }
        }

        private void ExportUnified(HmiSoftware hmi, string masterRoot)
        {
            string dir = Path.Combine(TextListDir(masterRoot, hmi.Name),
                UnifiedSubFolder);
            Directory.CreateDirectory(dir);

            Cancellation.ThrowIfCancellationRequested();
            try
            {
                // Composition-level export writes one or more files into the
                // directory, using the given base file name.
                hmi.HmiTextLists.Export(new DirectoryInfo(dir),
                    UnifiedExportBaseName);
                Log.Add(string.Format(Strings.TextListHmi_LogUnifiedExported, hmi.Name));
                ExportedCount++;
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.TextListHmi_LogUnifiedExportError,
                    hmi.Name, ex.Message));
                FailedCount++;
            }
            ReportExportProgress();
        }

        private void ReportExportProgress()
        {
            OperationProgress.Report(Progress, Strings.Kind_HmiTextLists,
                ExportedCount + FailedCount, 0);
        }

        // ---- import -----------------------------------------------------

        public string ImportFromFolder(Project project, string masterRoot)
        {
            var classic = new List<HmiTarget>();
            var unified = new List<HmiSoftware>();
            CollectHmi(project, classic, unified);

            if (classic.Count == 0 && unified.Count == 0)
            {
                Log.Add(Strings.TextListHmi_NoDevices);
                return Strings.TextListHmi_NoDeviceSummary;
            }

            foreach (HmiTarget hmi in classic) ImportClassic(hmi, masterRoot);
            foreach (HmiSoftware hmi in unified) ImportUnified(hmi, masterRoot);

            return string.Format(Strings.Hmi_ImportSummary, Strings.Kind_HmiTextLists,
                ImportedCount, FailedCount);
        }

        private void ImportClassic(HmiTarget hmi, string masterRoot)
        {
            string dir = TextListDir(masterRoot, hmi.Name);
            if (!Directory.Exists(dir))
            {
                Log.Add(string.Format(Strings.TextListHmi_NoMasterLists, hmi.Name, dir));
                return;
            }

            foreach (string xml in Directory.GetFiles(dir, "*.xml"))
            {
                try
                {
                    // Override so an existing list is updated in place instead
                    // of failing on a duplicate name.
                    hmi.TextLists.Import(new FileInfo(xml),
                        ImportOptions.Override);
                    Log.Add(string.Format(Strings.TextListHmi_LogClassicImported,
                        hmi.Name, Path.GetFileName(xml)));
                    ImportedCount++;
                }
                catch (Exception ex)
                {
                    Log.Add(string.Format(Strings.Hmi_LogImportError, Strings.Hmi_ObjTextList,
                        hmi.Name, Path.GetFileName(xml), ex.Message));
                    FailedCount++;
                }
            }
        }

        private void ImportUnified(HmiSoftware hmi, string masterRoot)
        {
            string dir = Path.Combine(TextListDir(masterRoot, hmi.Name),
                UnifiedSubFolder);
            if (!Directory.Exists(dir))
            {
                Log.Add(string.Format(Strings.TextListHmi_NoUnifiedMasterLists, hmi.Name, dir));
                return;
            }

            try
            {
                bool ok = hmi.HmiTextLists.Import(new DirectoryInfo(dir),
                    UnifiedExportBaseName);
                if (ok)
                {
                    Log.Add(string.Format(Strings.TextListHmi_LogUnifiedImported, hmi.Name));
                    ImportedCount++;
                }
                else
                {
                    Log.Add(string.Format(Strings.TextListHmi_LogUnifiedImportReportedFailure,
                        hmi.Name));
                    FailedCount++;
                }
            }
            catch (Exception ex)
            {
                Log.Add(string.Format(Strings.TextListHmi_LogUnifiedImportError,
                    hmi.Name, ex.Message));
                FailedCount++;
            }
        }

        // ---- single-file import (take-over routing) ---------------------

        // True if the master-relative path is one of our exported HMI TEXT
        // LIST files: HMI/<device>/TextLists/... at fixed positions
        // (MasterLayout). Used by the compare take-over to route these to the
        // text-list API. A rooted path gives false.
        public static bool IsHmiTextListFile(string path)
        {
            return MasterLayout.IsHmiKind(MasterLayout.RelativeSegments(null, path), TextListsFolder);
        }

        // Import a single HMI text list file (as selected in the compare),
        // routing by the device name embedded in its path
        // (HMI/<device>/TextLists/...). Classic lists import per file; a Unified
        // file triggers the directory-based composition import once per device.
        public void ImportSingleFile(Project project, string masterFile, string masterRoot)
        {
            // Device at its fixed position in the master-relative path; the
            // master root itself is never parsed.
            string[] rel = MasterLayout.RelativeSegments(masterRoot, masterFile);
            string device = MasterLayout.IsHmiKind(rel, TextListsFolder)
                ? MasterLayout.HmiDevice(rel) : null;
            if (device == null)
            {
                Log.Add(string.Format(Strings.TextListHmi_PathNotRecognized, masterFile));
                FailedCount++;
                return;
            }

            // HMI/<device>/TextLists/_unified/<file>
            bool unified = rel.Length >= 5 && rel[3].Equals(UnifiedSubFolder,
                StringComparison.OrdinalIgnoreCase);

            var classic = new List<HmiTarget>();
            var uni = new List<HmiSoftware>();
            try { CollectHmi(project, classic, uni); }
            catch (EngineeringObjectDisposedException)
            {
                ConnectionLost = true;
                Log.Add(string.Format(Strings.Hmi_ConnectionLostAborted,
                    Path.GetFileName(masterFile)));
                FailedCount++;
                return;
            }

            if (!unified)
            {
                foreach (HmiTarget hmi in classic)
                {
                    // Cache the name once (see HmiClassicHandler): touching
                    // hmi.Name again in a catch after TIA went away would throw.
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
                        hmi.TextLists.Import(new FileInfo(masterFile),
                            ImportOptions.Override);
                        Log.Add(string.Format(Strings.Hmi_LogImported, Strings.Hmi_ObjTextList,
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
                        Log.Add(string.Format(Strings.Hmi_LogImportError, Strings.Hmi_ObjTextList,
                            hmiName, Path.GetFileName(masterFile), ex.Message));
                        FailedCount++;
                    }
                    return;
                }
                Log.Add(string.Format(Strings.Hmi_NoMatchingDevice, device,
                    Path.GetFileName(masterFile)));
                FailedCount++;
            }
            else
            {
                string dir = Path.GetDirectoryName(masterFile);
                if (_unifiedImported.Contains(dir)) return; // already done
                foreach (HmiSoftware hmi in uni)
                {
                    // Cache the name once (see HmiClassicHandler): touching
                    // hmi.Name again in a catch after TIA went away would throw.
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
                    _unifiedImported.Add(dir);
                    try
                    {
                        bool ok = hmi.HmiTextLists.Import(new DirectoryInfo(dir),
                            UnifiedExportBaseName);
                        if (ok) { Log.Add(string.Format(
                            Strings.TextListHmi_LogUnifiedImported, hmiName)); ImportedCount++; }
                        else { Log.Add(string.Format(
                            Strings.TextListHmi_LogUnifiedImportReportedFailure, hmiName)); FailedCount++; }
                    }
                    catch (EngineeringObjectDisposedException)
                    {
                        ConnectionLost = true;
                        Log.Add(Strings.TextListHmi_ConnectionLostUnified);
                        FailedCount++;
                    }
                    catch (Exception ex)
                    {
                        Log.Add(string.Format(Strings.TextListHmi_LogUnifiedImportError,
                            hmiName, ex.Message));
                        FailedCount++;
                    }
                    return;
                }
                Log.Add(string.Format(Strings.TextListHmi_NoMatchingUnifiedDevice, device));
                FailedCount++;
            }
        }

        // ---- helpers ----------------------------------------------------

        private static string TextListDir(string masterRoot, string hmiName)
        {
            return Path.Combine(masterRoot, HmiRootFolder,
                BlockExporter.SanitizeName(hmiName), TextListsFolder);
        }

        // SimaticML export stamps a <Created> timestamp into <DocumentInfo>
        // that changes on every export, which would make git show every list
        // as "changed" even when the content is identical. Drop that line so
        // re-exports of an unchanged list are byte-identical (the IDs and the
        // rest of the document are deterministic). Import ignores its absence.
        // Best-effort: on any IO/parse trouble the file is simply left as-is.
        internal static void StripVolatileMetadata(string xmlPath)
        {
            try
            {
                string[] lines = File.ReadAllLines(xmlPath);
                var kept = new List<string>(lines.Length);
                foreach (string line in lines)
                {
                    string t = line.Trim();
                    if (t.StartsWith("<Created>", StringComparison.Ordinal)
                        && t.EndsWith("</Created>", StringComparison.Ordinal))
                    {
                        continue; // drop the volatile timestamp line
                    }
                    kept.Add(line);
                }
                // Keep UTF-8 (no BOM), matching the exporter's output.
                File.WriteAllLines(xmlPath, kept,
                    new System.Text.UTF8Encoding(false));
            }
            catch
            {
                // Leave the file untouched if post-processing fails.
            }
        }
    }
}
