using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.SW;

namespace TiaNsvci
{
    public class ExportGuardResult
    {
        // Master files the export would overwrite although TIA does not have
        // their content (edited on disk, never imported).
        public List<CompareResult> AtRisk { get; set; } = new List<CompareResult>();

        // The temp export behind the check. Pass it to Export() so the real
        // export reuses unchanged blocks instead of exporting twice; Export()
        // deletes it. Call Discard() when not exporting.
        public ProjectCompareResult Compare { get; set; }

        public void Discard()
        {
            if (Compare != null) CompareService.TryDeleteTempDir(Compare.ProjectExportRoot);
            Compare = null;
        }
    }

    // Round-trip guard: a project -> master export overwrites master edits
    // that were not imported into TIA yet (happened with DB_Hmi/RecipeManager
    // three times, Saucepump v0.16, DB_Stat.Station). Check() exports the
    // project to a temp folder, classifies every difference with the same
    // 3-way origin as the compare (git history vs master vs project) and
    // reports the files where the master side changed.
    public static class ExportGuard
    {
        // cancel/progress: optional (audit F-18 Teil 2); a cancel here leaves
        // the master untouched and no temp folder behind.
        public static ExportGuardResult Check(PlcSoftware plc, Project project,
            string masterRoot, AppSettings settings, CompareScope scope,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            ProjectCompareResult cmp = CompareService.CompareProjectVsMaster(
                plc, project, masterRoot, settings, scope, null, null, cancel, progress);

            var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var git = new GitService(masterRoot);
            if (git.IsRepository())
            {
                foreach (var f in git.GetPendingFiles()) pending.Add(NormPath(f.Path));
            }

            return new ExportGuardResult
            {
                Compare = cmp,
                AtRisk = cmp.Rows.Where(r => IsAtRisk(r, pending)).ToList()
            };
        }

        // Master changed (alone or together with the project) -> the export
        // would throw that change away. Origin unknown (file not committed,
        // or no text file such as the alarm .xlsx) -> at risk only if the file
        // has uncommitted edits, because then nothing else holds that content.
        // Only-in-master files are safe: the export never deletes them.
        public static bool IsAtRisk(CompareResult row, ISet<string> pendingPaths)
        {
            if (row == null || row.Status != CompareStatus.Modified) return false;
            switch (row.Origin)
            {
                case ChangeOrigin.Master:
                case ChangeOrigin.Both:
                    return true;
                case ChangeOrigin.None:
                    return pendingPaths != null && pendingPaths.Contains(NormPath(row.RelativePath));
                default:
                    return false;
            }
        }

        // The real export into the master, reusing the guard's temp export
        // for blocks whose TIA ModifiedDate did not change since the check.
        public static BlockExporter Export(PlcSoftware plc, Project project,
            string masterRoot, AppSettings settings, CompareScope scope,
            ExportGuardResult checkedBefore, string logTitle,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            // A cancel stops between two files; every file written is complete
            // (StagedFile), the master is then partly updated.
            try
            {
                ProjectCompareResult cmp = checkedBefore?.Compare;
                return ExportService.ExportProject(plc, project, masterRoot, scope,
                    settings.UseSdForGraphical,
                    cmp?.ProjectExportRoot, cmp?.Exporter?.CurrentModified, logTitle,
                    cancel, progress);
            }
            finally
            {
                checkedBefore?.Discard();
            }
        }

        public static string NormPath(string p)
        {
            return (p ?? "").Replace('\\', '/').TrimStart('/');
        }
    }
}
