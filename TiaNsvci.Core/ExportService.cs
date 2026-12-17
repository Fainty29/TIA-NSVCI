using System;
using System.Collections.Generic;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.SW;

namespace TiaNsvci
{
    // Project -> folder export (master or temp compare export), shared by
    // the GUI and the nsvci CLI. Logs go to ActionLog like before.
    public static class ExportService
    {
        // Identity of an incremental-export cache (audit F-13). Reused block
        // files are only valid for the same project file, the same PLC and the
        // same graphical-block format: the cache key has no file extension, so
        // after an SD on/off switch unchanged blocks would otherwise be copied
        // in the OLD format (.xml vs .s7dcl/.s7res). The PLC name alone ("PLC_1")
        // is the same in almost every project.
        public static string IncrementalCacheContext(string projectFile,
            string plcName, bool useSdForGraphical)
        {
            return (projectFile ?? "").ToUpperInvariant() + "|" + (plcName ?? "")
                + "|sd=" + (useSdForGraphical ? "1" : "0");
        }

        // Export PLC software (+ alarm text lists) and the HMI kinds in scope.
        // incrementalFrom/modifiedCache: previous temp export + its
        // ModifiedDate cache for the incremental compare (both may be null).
        // cancel/progress (optional, audit F-18 Teil 2): a cancel between two
        // objects logs what was done so far and throws
        // OperationCanceledException - the export is then incomplete and must
        // not be compared or treated as a full master.
        public static BlockExporter ExportProject(PlcSoftware plc, Project project,
            string root, CompareScope scope, bool useSdForGraphical,
            string incrementalFrom = null,
            Dictionary<string, long> modifiedCache = null,
            string logTitle = null,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var exporter = new BlockExporter(root, useSdForGraphical)
            {
                Cancellation = cancel,
                Progress = progress,
                ExportSoftware = scope.Software,
                ExportTypes = scope.PlcTypes
            };
            if (scope.Software || scope.PlcTypes)
            {
                if (incrementalFrom != null && modifiedCache != null)
                {
                    exporter.EnableIncremental(incrementalFrom, modifiedCache);
                }
                string title = logTitle ?? string.Format(Strings.Export_Title, root);
                try
                {
                    exporter.ExportPlc(plc);
                }
                catch (OperationCanceledException)
                {
                    exporter.Log.Add(Strings.Op_LogCancelled);
                    ActionLog.AddSection(title, exporter.Log);
                    throw;
                }
                ActionLog.AddSection(title, exporter.Log);
            }
            if (scope.Software)
            {
                // PLC alarm text lists (.xlsx) are part of "Software".
                cancel.ThrowIfCancellationRequested();
                var textHandler = new TextListHandler(plc);
                ActionLog.AddLine(textHandler.ExportToFolder(root));
            }
            ExportHmi(project, root, scope, cancel, progress);
            return exporter;
        }

        public static void ExportHmi(Project project, string root, CompareScope scope,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            if (scope.TextLists) ExportHmiTextLists(project, root, cancel, progress);
            if (scope.Tags) ExportHmiTags(project, root, cancel, progress);
            if (scope.Screens) ExportHmiScreens(project, root, cancel, progress);
            if (scope.Popups) ExportHmiScreenPopups(project, root, cancel, progress);
            if (scope.Templates) ExportHmiScreenTemplates(project, root, cancel, progress);
            if (scope.Slideins) ExportHmiScreenSlideins(project, root, cancel, progress);
            if (scope.Faceplates) ExportHmiFaceplates(project, root, cancel, progress);
        }

        // Best-effort per kind: HMI issues never abort the PLC export/compare.
        // No-op when the project has no (classic) HMI. A user cancel is not
        // an HMI issue and is passed on.

        public static void ExportHmiTextLists(Project project, string root,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var h = new HmiTextListHandler { Cancellation = cancel, Progress = progress };
            Run(project, Strings.ExportHmi_TextLists_Done, Strings.ExportHmi_TextLists_Skipped,
                h.Log, () => h.ExportToFolder(project, root));
        }

        public static void ExportHmiTags(Project project, string root,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var h = new HmiTagTableHandler { Cancellation = cancel, Progress = progress };
            Run(project, Strings.ExportHmi_Tags_Done, Strings.ExportHmi_Tags_Skipped,
                h.Log, () => h.ExportToFolder(project, root));
        }

        public static void ExportHmiScreens(Project project, string root,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var h = new HmiScreenHandler { Cancellation = cancel, Progress = progress };
            Run(project, Strings.ExportHmi_Screens_Done, Strings.ExportHmi_Screens_Skipped,
                h.Log, () => h.ExportToFolder(project, root));
        }

        public static void ExportHmiScreenPopups(Project project, string root,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var h = new HmiScreenPopupHandler { Cancellation = cancel, Progress = progress };
            Run(project, Strings.ExportHmi_Popups_Done, Strings.ExportHmi_Popups_Skipped,
                h.Log, () => h.ExportToFolder(project, root));
        }

        public static void ExportHmiScreenTemplates(Project project, string root,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var h = new HmiScreenTemplateHandler { Cancellation = cancel, Progress = progress };
            Run(project, Strings.ExportHmi_Templates_Done, Strings.ExportHmi_Templates_Skipped,
                h.Log, () => h.ExportToFolder(project, root));
        }

        public static void ExportHmiScreenSlideins(Project project, string root,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var h = new HmiScreenSlideinHandler { Cancellation = cancel, Progress = progress };
            Run(project, Strings.ExportHmi_Slideins_Done, Strings.ExportHmi_Slideins_Skipped,
                h.Log, () => h.ExportToFolder(project, root));
        }

        public static void ExportHmiFaceplates(Project project, string root,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            var h = new HmiFaceplateHandler { Cancellation = cancel, Progress = progress };
            Run(project, Strings.ExportHmi_Faceplates_Done, Strings.ExportHmi_Faceplates_Skipped,
                h.Log, () => h.ExportToFolder(project, root));
        }

        // 'log' is the handler's log: shown after a successful run and after a
        // cancel (what was exported so far); an HMI error only logs the reason
        // as before.
        private static void Run(Project project, string title, string skipFormat,
            List<string> log, Action export)
        {
            if (project == null) return;
            RunKind(title, skipFormat, log, export);
        }

        internal static void RunKind(string title, string skipFormat,
            List<string> log, Action export)
        {
            try
            {
                export();
                if (log.Count > 0) ActionLog.AddSection(title, log);
            }
            catch (OperationCanceledException)
            {
                log.Add(Strings.Op_LogCancelled);
                ActionLog.AddSection(title, log);
                throw;
            }
            catch (Exception ex)
            {
                ActionLog.AddLine(string.Format(skipFormat, ex.Message));
            }
        }
    }
}
