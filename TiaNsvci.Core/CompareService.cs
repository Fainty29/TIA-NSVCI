using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Siemens.Engineering;
using Siemens.Engineering.SW;

namespace TiaNsvci
{
    public class ProjectCompareResult
    {
        public string MasterRoot { get; set; }
        public string ProjectExportRoot { get; set; }   // temp export (kept for take-over)
        public List<CompareResult> Rows { get; set; } = new List<CompareResult>();
        public BlockExporter Exporter { get; set; }
    }

    // Project <-> master compare, moved from MainWindow so the GUI and the
    // nsvci CLI classify identically. Left = master, right = project export.
    public static class CompareService
    {
        // Export the live project into a fresh temp folder and compare it
        // against the master. The temp folder is NOT deleted (callers keep
        // it for take-over / incremental reuse, then delete it).
        public static ProjectCompareResult CompareProjectVsMaster(PlcSoftware plc,
            Project project, string masterRoot, AppSettings settings,
            CompareScope scope, string incrementalFrom = null,
            Dictionary<string, long> modifiedCache = null,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null)
        {
            string tempRoot = Path.Combine(Path.GetTempPath(),
                "TiaNsvci_Compare_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            // A failed or cancelled export leaves no temp folder behind.
            BlockExporter exporter;
            try
            {
                exporter = ExportService.ExportProject(plc, project, tempRoot,
                    scope, settings.UseSdForGraphical, incrementalFrom, modifiedCache,
                    Strings.Compare_TempExportTitle, cancel, progress);
            }
            catch
            {
                TryDeleteTempDir(tempRoot);
                throw;
            }

            return new ProjectCompareResult
            {
                MasterRoot = masterRoot,
                ProjectExportRoot = tempRoot,
                Exporter = exporter,
                Rows = CompareFolders(masterRoot, tempRoot, settings.IgnorePatterns,
                    scope, masterRoot)
            };
        }

        // Folder compare + scope filter + change origin (when gitBaselineRoot
        // is a repo) + change block count. Ordered: differences first, then
        // by path - same order the GUI showed before.
        public static List<CompareResult> CompareFolders(string leftRoot,
            string rightRoot, IList<string> ignorePatterns, CompareScope scope,
            string gitBaselineRoot)
        {
            var comparer = new FolderComparer(ignorePatterns.ToList());
            List<CompareResult> results = comparer.Compare(leftRoot, rightRoot);

            GitService baselineGit = null;
            if (!string.IsNullOrEmpty(gitBaselineRoot))
            {
                var g = new GitService(gitBaselineRoot);
                if (g.IsRepository()) baselineGit = g;
            }

            // One "git cat-file --batch" for all file versions of this run.
            GitBlobReader blobs = baselineGit != null
                ? new GitBlobReader(baselineGit) : null;
            try
            {
                var rows = new List<CompareResult>();
                foreach (var r in results
                    .OrderBy(r => r.Status == CompareStatus.Identical)
                    .ThenBy(r => r.RelativePath))
                {
                    if (scope != null && !scope.IsPathInScope(r.RelativePath)) continue;
                    if (blobs != null && r.Status == CompareStatus.Modified)
                    {
                        ClassifyChangeOrigin(baselineGit, blobs, r);
                    }
                    ComputeChangeBlocks(r);
                    rows.Add(r);
                }
                return rows;
            }
            finally
            {
                if (blobs != null) blobs.Dispose();
            }
        }

        // True for a version-history entry line like "//   v0.4  12.08.2026 ...".
        public static bool IsVersionHistoryLine(string line)
        {
            string t = line.Trim();
            if (!t.StartsWith("//")) return false;
            t = t.Substring(2).TrimStart();

            if (t.Length < 4) return false;
            if (t[0] != 'v' && t[0] != 'V') return false;

            int i = 1;
            int digits = 0;
            while (i < t.Length && char.IsDigit(t[i])) { i++; digits++; }
            if (digits == 0) return false;
            if (i >= t.Length || t[i] != '.') return false;
            i++;
            if (i >= t.Length || !char.IsDigit(t[i])) return false;
            return true;
        }

        private static readonly string[] DiffableExts = { ".scl", ".xml", ".s7dcl", ".s7res" };

        // Count the change blocks (diff hunks) of a "Modified" text file.
        public static void ComputeChangeBlocks(CompareResult r)
        {
            if (r.Status != CompareStatus.Modified) return;
            if (r.LeftFullPath == null || r.RightFullPath == null) return;

            string ext = Path.GetExtension(r.RelativePath).ToLowerInvariant();
            if (Array.IndexOf(DiffableExts, ext) < 0) return;

            try
            {
                string left = FolderComparer.Normalize(FolderComparer.ReadTextFile(r.LeftFullPath));
                string right = FolderComparer.Normalize(FolderComparer.ReadTextFile(r.RightFullPath));
                r.ChangeBlocks = LineDiff.GroupIntoHunks(LineDiff.Diff(left, right)).Count;
            }
            catch
            {
                // Leave ChangeBlocks null on any read/diff failure.
            }
        }

        // Decide whether a "Modified" file changed on the Master side, the
        // Project side, or both, using the master repo's git HEAD as the
        // common baseline (3-way: HEAD vs master working copy vs project
        // export). Only text block files; others stay plain "geändert".
        public static void ClassifyChangeOrigin(GitService git, CompareResult r)
        {
            using (var blobs = new GitBlobReader(git))
            {
                ClassifyChangeOrigin(git, blobs, r);
            }
        }

        // Same, reading file versions through a shared GitBlobReader (one git
        // process for all reads instead of one per version, audit F-18).
        public static void ClassifyChangeOrigin(GitService git, GitBlobReader blobs,
            CompareResult r)
        {
            string ext = Path.GetExtension(r.RelativePath).ToLowerInvariant();
            if (ext != ".scl" && ext != ".xml" && ext != ".s7dcl" && ext != ".s7res")
            {
                return;
            }

            try
            {
                string masterN = FolderComparer.Normalize(FolderComparer.ReadTextFile(r.LeftFullPath));
                string projectN = FolderComparer.Normalize(FolderComparer.ReadTextFile(r.RightFullPath));

                // Header-only fast path: a difference made only of version
                // history lines is the auto-header hook's doing -> master side.
                var hvDiff = LineDiff.Diff(masterN, projectN);
                bool anyChange = false;
                bool onlyVersionLines = true;
                foreach (var dl in hvDiff)
                {
                    if (dl.Kind == DiffKind.Unchanged) continue;
                    anyChange = true;
                    if (!IsVersionHistoryLine(dl.Text))
                    {
                        onlyVersionLines = false;
                        break;
                    }
                }
                if (anyChange && onlyVersionLines)
                {
                    r.Origin = ChangeOrigin.Master;
                    return;
                }

                string headRaw = blobs.Read("HEAD", r.RelativePath);
                if (headRaw == null) return;   // not committed yet -> unknown

                // Baseline = common ancestor: HEAD, or the most recent commit
                // whose version equals the project export (master moved on).
                string baseN = FolderComparer.Normalize(headRaw);
                foreach (string hash in git.GetFileCommitHashes(r.RelativePath, 15))
                {
                    string c = blobs.Read(hash, r.RelativePath);
                    if (c == null) continue;
                    string cN = FolderComparer.Normalize(c);
                    if (cN == projectN)
                    {
                        baseN = cN;
                        break;
                    }
                }

                bool masterChanged = masterN != baseN;
                bool projectChanged = projectN != baseN;

                if (masterChanged && projectChanged) r.Origin = ChangeOrigin.Both;
                else if (masterChanged) r.Origin = ChangeOrigin.Master;
                else if (projectChanged) r.Origin = ChangeOrigin.Project;
            }
            catch
            {
                // Any read/normalize failure: leave as plain "geändert".
            }
        }

        public static void TryDeleteTempDir(string dir)
        {
            try
            {
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
                // Best effort; TempCleaner removes leftovers later.
            }
        }
    }
}
