using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

namespace TiaNsvci
{
    // How a master file is brought into the project.
    public enum ImportKind
    {
        PlcXml,         // tag tables, UDTs, XML blocks, SD pairs (.s7dcl)
        PlcScl,         // SCL via external source (one batch)
        PlcAlarmXlsx,   // PLC alarm text lists
        HmiTextList,
        HmiTagTable,
        HmiScreen,
        HmiPopup,
        HmiTemplate,
        HmiSlidein,
        HmiFaceplate
    }

    // One file of an import, with its route, position and guard verdict.
    public class ImportItem
    {
        public string File { get; set; }
        public string Name { get; set; }          // file stem = TIA symbol name
        public ImportKind Kind { get; set; }
        public int Step { get; set; }             // execution order (1-based)
        public bool Refused { get; set; }
        public string Reason { get; set; }        // why refused / note
        public bool CanForce { get; set; }        // refusal may be overridden
    }

    // What the caller allows. Defaults are the safe ones.
    public class ImportGuardOptions
    {
        // Import files although they were changed in TIA and not exported yet
        // (origin Project/Both). Off by default: that is the round-trip trap.
        public bool ForceOrigin { get; set; }

        // Blocks that must never come in via import (file stem, ignore case).
        public IList<string> DenyList { get; set; } = DefaultDenyList();

        public static List<string> DefaultDenyList()
        {
            // Memory reserve active: extend in TIA only.
            return new List<string> { "DB_RemTrace", "DB_RemStat" };
        }
    }

    public class ImportPlan
    {
        public List<ImportItem> Items { get; } = new List<ImportItem>();
        public List<string> Notes { get; } = new List<string>();

        public IEnumerable<ImportItem> Accepted { get { return Items.Where(i => !i.Refused); } }
        public IEnumerable<ImportItem> Refusals { get { return Items.Where(i => i.Refused); } }
    }

    public class ImportKindResult
    {
        public int Imported { get; set; }
        public int Failed { get; set; }
        public int Requested { get; set; }
    }

    public class ImportReport
    {
        public ImportPlan Plan { get; set; }
        public List<string> Log { get; } = new List<string>();
        public Dictionary<ImportKind, ImportKindResult> PerKind { get; } =
            new Dictionary<ImportKind, ImportKindResult>();
        public bool LockBusy { get; set; }

        // Stopped by the user between two files (audit F-18 Teil 2). What
        // was imported before is counted and logged as usual; NotImported
        // accepted files were not touched.
        public bool Cancelled { get; set; }
        public int NotImported { get; set; }

        // PLC part ran in a TIA transaction (audit F-18 Teil 2, Schritt 9;
        // proven in prototype P2) and was NOT committed: every PLC change of
        // this run is undone, the project is as before. RollbackError is null
        // for a user cancel, else the error that caused the rollback.
        public bool RolledBack { get; set; }
        public string RollbackError { get; set; }

        // A cancel came after the first write outside the transaction
        // (committed PLC part, alarm texts, HMI): ignored, the import ran to
        // its end.
        public bool CancelTooLate { get; set; }

        public int TotalImported { get { return PerKind.Values.Sum(k => k.Imported); } }
        public int TotalFailed { get { return PerKind.Values.Sum(k => k.Failed); } }

        internal ImportKindResult For(ImportKind kind)
        {
            ImportKindResult r;
            if (!PerKind.TryGetValue(kind, out r))
            {
                r = new ImportKindResult();
                PerKind[kind] = r;
            }
            return r;
        }

        // Localized summary lines for the GUI result dialog (compile line is
        // added by the caller, which runs the compile).
        public List<string> SummaryLines()
        {
            var lines = new List<string>();
            int blocksImported = Get(ImportKind.PlcXml).Imported + Get(ImportKind.PlcScl).Imported;
            int blocksFailed = Get(ImportKind.PlcXml).Failed + Get(ImportKind.PlcScl).Failed;
            lines.Add(string.Format(Strings.Import_SummaryBlocks, blocksImported)
                + FailedSuffix(blocksFailed));
            AddLine(lines, ImportKind.PlcAlarmXlsx, Strings.Kind_PlcTextLists);
            AddLine(lines, ImportKind.HmiTextList, Strings.Kind_HmiTextLists);
            AddLine(lines, ImportKind.HmiTagTable, Strings.Kind_HmiTagTables);
            AddLine(lines, ImportKind.HmiScreen, Strings.Kind_HmiScreens);
            AddLine(lines, ImportKind.HmiPopup, Strings.Kind_HmiPopups);
            AddLine(lines, ImportKind.HmiTemplate, Strings.Kind_HmiTemplates);
            AddLine(lines, ImportKind.HmiSlidein, Strings.Kind_HmiSlideins);
            AddLine(lines, ImportKind.HmiFaceplate, Strings.Kind_HmiFaceplates);
            int refused = Plan != null ? Plan.Refusals.Count() : 0;
            if (refused > 0)
            {
                lines.Add(string.Format(Strings.Import_SummaryRefused, refused));
            }
            if (RolledBack)
            {
                lines.Add(RollbackLine());
            }
            else if (Cancelled)
            {
                lines.Add(string.Format(Strings.Import_LogCancelled, NotImported));
            }
            if (CancelTooLate)
            {
                lines.Add(Strings.Import_LogCancelTooLate);
            }
            return lines;
        }

        public string RollbackLine()
        {
            return RollbackError == null
                ? Strings.Import_LogRolledBackCancel
                : string.Format(Strings.Import_LogRolledBackError, RollbackError);
        }

        private ImportKindResult Get(ImportKind k)
        {
            ImportKindResult r;
            return PerKind.TryGetValue(k, out r) ? r : new ImportKindResult();
        }

        private void AddLine(List<string> lines, ImportKind kind, string label)
        {
            ImportKindResult r;
            if (!PerKind.TryGetValue(kind, out r) || r.Requested == 0) return;
            lines.Add(string.Format(Strings.Import_SummaryKind, label, r.Imported)
                + FailedSuffix(r.Failed));
        }

        private static string FailedSuffix(int failed)
        {
            return failed > 0 ? string.Format(Strings.Import_SummaryFailedSuffix, failed) : "";
        }
    }

    // Master -> project import, shared by the GUI take-over and the nsvci CLI.
    //
    // Plan() decides route, order and guards without writing anything (dry
    // run). Execute() writes the accepted items into the project. Neither
    // shows UI: decisions come in as options, results go out as objects.
    //
    // Order (rule constants -> types -> FC/FB -> global DBs):
    //   1. tag tables (constants)
    //   2. UDTs, among themselves in dependency order
    //   3. other XML/SD program blocks
    //   4. SCL batch (one editor-close for the whole set)
    //   5. global DBs (XML)
    //   6. PLC alarm texts, HMI objects
    // Guards: F-blocks (safety program), know-how protection, instance DBs
    // (TIA regenerates them; a UDT-typed DB only when it is new), deny list, change origin (TIA-side edits that
    // were not exported yet).
    public class ImportService
    {
        private readonly PlcSoftware _plc;
        private readonly Project _project;
        private readonly string _masterRoot;
        private readonly ImportGuardOptions _guards;
        private SymbolIndex _index;
        private DependencyGraph _graph;

        // State of one Execute run: optional cancel/progress and how many
        // accepted files were handled so far.
        private CancellationToken _cancel;
        private IProgress<OperationProgress> _progress;
        private int _total;
        private int _processed;

        // Atomic mode (portal given): the open exclusive-access session while
        // the PLC part runs (its "Cancel" in TIA counts like ours), and
        // whether a cancel can still be honoured (false after the first
        // write outside the transaction).
        private ExclusiveAccess _access;
        private bool _atomic;
        private bool _cancelClosed;

        public ImportService(PlcSoftware plc, Project project, string masterRoot,
            ImportGuardOptions guards = null,
            SymbolIndex index = null, DependencyGraph graph = null)
        {
            _plc = plc;
            _project = project;
            _masterRoot = masterRoot;
            _guards = guards ?? new ImportGuardOptions();
            _index = index;
            _graph = graph;
            BlockExists = name => _plc != null && FindBlock(_plc.BlockGroup, name) != null;
        }

        // ---- Routing ------------------------------------------------------

        // 'path' is master-relative (see MasterLayout).
        public static bool IsHmiFile(string path)
        {
            return HmiTextListHandler.IsHmiTextListFile(path)
                || HmiTagTableHandler.IsHmiTagTableFile(path)
                || HmiScreenHandler.IsHmiScreenFile(path)
                || HmiScreenPopupHandler.IsHmiScreenPopupFile(path)
                || HmiScreenTemplateHandler.IsHmiScreenTemplateFile(path)
                || HmiScreenSlideinHandler.IsHmiScreenSlideinFile(path)
                || HmiFaceplateHandler.IsFaceplateFile(path);
        }

        // Routes on the path relative to masterRoot (audit F-10): HMI and
        // faceplate folders count only at their fixed positions, never as a
        // segment of the master root or a PLC block group. A file outside
        // masterRoot is no HMI file; it routes by extension as before.
        public static ImportKind Route(string file, string masterRoot)
        {
            string rel = MasterLayout.RelativePath(masterRoot, file);
            if (rel != null)
            {
                if (HmiTextListHandler.IsHmiTextListFile(rel)) return ImportKind.HmiTextList;
                if (HmiTagTableHandler.IsHmiTagTableFile(rel)) return ImportKind.HmiTagTable;
                if (HmiScreenHandler.IsHmiScreenFile(rel)) return ImportKind.HmiScreen;
                if (HmiScreenPopupHandler.IsHmiScreenPopupFile(rel)) return ImportKind.HmiPopup;
                if (HmiScreenTemplateHandler.IsHmiScreenTemplateFile(rel)) return ImportKind.HmiTemplate;
                if (HmiScreenSlideinHandler.IsHmiScreenSlideinFile(rel)) return ImportKind.HmiSlidein;
                if (HmiFaceplateHandler.IsFaceplateFile(rel)) return ImportKind.HmiFaceplate;
            }
            if (file.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) return ImportKind.PlcAlarmXlsx;
            if (file.EndsWith(".scl", StringComparison.OrdinalIgnoreCase)) return ImportKind.PlcScl;
            return ImportKind.PlcXml;
        }

        // ---- Staging a merged block (DiffWindow) --------------------------

        // Write a merged block text into a fresh temp tree that mirrors the
        // master layout: <stageRoot>\<relativePath>. The merge import used to
        // write <temp>\<file name> only; without the ProgramBlocks/<group>
        // segments the importer targeted the PLC root, and HMI files were not
        // routed as HMI at all. The SD partner file (sidecarSourcePath) is
        // copied next to it so the .s7dcl/.s7res pair is complete. Returns
        // the staged file; the caller imports it via Plan/Execute with
        // stageRoot as master root and deletes stageRoot afterwards.
        public static string StageMergedFile(string relativePath, string text,
            string sidecarSourcePath, out string stageRoot)
        {
            stageRoot = null;
            string rel = (relativePath ?? "").Replace('/', '\\').TrimStart('\\');
            if (rel.Length == 0 || Path.IsPathRooted(rel))
            {
                throw new ArgumentException(string.Format(Strings.Import_MergePathInvalid, relativePath));
            }

            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(),
                "TiaNsvci_Merge_" + Guid.NewGuid().ToString("N")));
            string full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(string.Format(Strings.Import_MergePathInvalid, relativePath));
            }

            stageRoot = root;
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            FolderComparer.WriteTextFile(full, text);

            if (!string.IsNullOrEmpty(sidecarSourcePath) && File.Exists(sidecarSourcePath))
            {
                File.Copy(sidecarSourcePath, Path.Combine(Path.GetDirectoryName(full),
                    Path.GetFileName(sidecarSourcePath)), overwrite: true);
            }
            return full;
        }

        // ---- Plan (dry run) -----------------------------------------------

        // files: master-side full paths. origins: optional change origin per
        // full path from a project <-> master compare with git baseline.
        public ImportPlan Plan(IEnumerable<string> files,
            IDictionary<string, ChangeOrigin> origins = null)
        {
            var plan = new ImportPlan();
            var input = NormalizeSdPairs(files, plan.Notes);

            var items = new List<ImportItem>();
            foreach (string f in input)
            {
                var item = new ImportItem
                {
                    File = f,
                    Name = Path.GetFileNameWithoutExtension(f),
                    Kind = Route(f, _masterRoot)
                };
                ApplyGuards(item, origins);
                items.Add(item);
            }

            // Order: PLC XML by rank, then SCL, then global DBs, then the rest
            // in the fixed kind order used by the GUI before.
            var xml = items.Where(i => i.Kind == ImportKind.PlcXml).ToList();
            var globalDbs = xml.Where(i => IsGlobalDbXml(i.File)).ToList();
            var xmlFirst = OrderXml(xml.Except(globalDbs).ToList());
            var ordered = new List<ImportItem>();
            ordered.AddRange(xmlFirst);
            ordered.AddRange(items.Where(i => i.Kind == ImportKind.PlcScl)
                .OrderBy(i => i.File, StringComparer.OrdinalIgnoreCase));
            ordered.AddRange(globalDbs.OrderBy(i => i.File, StringComparer.OrdinalIgnoreCase));
            foreach (ImportKind k in new[] { ImportKind.PlcAlarmXlsx, ImportKind.HmiTextList,
                ImportKind.HmiTagTable, ImportKind.HmiScreen, ImportKind.HmiPopup,
                ImportKind.HmiTemplate, ImportKind.HmiSlidein, ImportKind.HmiFaceplate })
            {
                ordered.AddRange(items.Where(i => i.Kind == k)
                    .OrderBy(i => i.File, StringComparer.OrdinalIgnoreCase));
            }

            int step = 1;
            foreach (var i in ordered)
            {
                if (!i.Refused) i.Step = step++;
                plan.Items.Add(i);
            }
            return plan;
        }

        // A changed .s7res alone was silently skipped before (BlockImporter
        // only imports via the .s7dcl). Pull in the partner .s7dcl instead.
        private static List<string> NormalizeSdPairs(IEnumerable<string> files,
            List<string> notes)
        {
            var set = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                string target = f;
                if (f.EndsWith(".s7res", StringComparison.OrdinalIgnoreCase))
                {
                    string dcl = Path.ChangeExtension(f, ".s7dcl");
                    if (!File.Exists(dcl))
                    {
                        notes.Add(string.Format(Strings.Import_SdResourceSkipped, Path.GetFileName(f)));
                        continue;
                    }
                    target = dcl;
                }
                if (seen.Add(target)) set.Add(target);
            }
            return set;
        }

        private void ApplyGuards(ImportItem item, IDictionary<string, ChangeOrigin> origins)
        {
            // 1. Deny list (hard).
            if (_guards.DenyList != null && _guards.DenyList.Any(d =>
                d.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
            {
                Refuse(item, Strings.Import_Refuse_DenyList, false);
                return;
            }

            if (item.Kind == ImportKind.PlcXml || item.Kind == ImportKind.PlcScl)
            {
                string head = ReadHead(item.File);

                // 2. Safety program (hard). F-blocks carry F_* languages.
                if (head.IndexOf("<ProgrammingLanguage>F_", StringComparison.Ordinal) >= 0
                    || head.IndexOf("S7_PreferredLanguage := \"F_", StringComparison.Ordinal) >= 0)
                {
                    Refuse(item, Strings.Import_Refuse_SafetyBlock, false);
                    return;
                }

                // 3. Instance DBs (hard): TIA regenerates them from the FB.
                // Exception: a UDT-typed DB that is not in the project yet.
                if (head.IndexOf("SW.Blocks.InstanceDB", StringComparison.Ordinal) >= 0)
                {
                    string refusal = InstanceDbRefusal(item.Name, head);
                    if (refusal != null)
                    {
                        Refuse(item, refusal, false);
                        return;
                    }
                }

                // 4. Project side: existing block is safety or protected.
                PlcBlock existing = FindBlock(item.Name);
                if (existing != null)
                {
                    if (existing.ProgrammingLanguage.ToString().StartsWith("F_", StringComparison.Ordinal))
                    {
                        Refuse(item, string.Format(Strings.Import_Refuse_ProjectBlockSafety,
                            existing.ProgrammingLanguage), false);
                        return;
                    }
                    if (existing.IsKnowHowProtected)
                    {
                        Refuse(item, Strings.Import_Refuse_ProjectBlockProtected, false);
                        return;
                    }
                }

                if (item.Name.Equals("FB_Alarm", StringComparison.OrdinalIgnoreCase))
                {
                    item.Reason = Strings.Import_Note_FbAlarm;
                }
            }

            // 5. Change origin (soft): TIA-side edit not yet exported.
            ChangeOrigin origin;
            if (origins != null && origins.TryGetValue(item.File, out origin)
                && (origin == ChangeOrigin.Project || origin == ChangeOrigin.Both)
                && !_guards.ForceOrigin)
            {
                Refuse(item, origin == ChangeOrigin.Both
                    ? Strings.Import_Refuse_ChangedBoth
                    : Strings.Import_Refuse_ChangedProject,
                    true);
            }
        }

        // Why this SW.Blocks.InstanceDB file must not come in, null = it may.
        // TIA exports UDT-typed DBs as InstanceDB too, but creates nothing for
        // them by itself, so a new one is imported. An existing one is never
        // overwritten: that can reset retentive values. Anything that cannot
        // be determined counts as a refusal.
        private string InstanceDbRefusal(string fileName, string xml)
        {
            string type = null;
            string name = null;
            try
            {
                var blocks = XDocument.Parse(xml).Root.Elements()
                    .Where(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal)).ToList();
                if (blocks.Count == 1 && blocks[0].Name.LocalName == "SW.Blocks.InstanceDB")
                {
                    XElement attributes = blocks[0].Element("AttributeList");
                    type = (string)attributes?.Element("InstanceOfType");
                    name = (string)attributes?.Element("Name");
                }
            }
            catch (XmlException) { }

            if (string.IsNullOrWhiteSpace(type)) return Strings.Import_Refuse_InstanceDbUnknown;
            if (type != "UDT") return Strings.Import_Refuse_InstanceDb;
            if (string.IsNullOrWhiteSpace(name)) return Strings.Import_Refuse_InstanceDbUnknown;
            try
            {
                // TIA goes by the name in the XML, not by the file name.
                return BlockExists(name) || BlockExists(fileName)
                    ? Strings.Import_Refuse_UdtDbExists
                    : null;
            }
            catch
            {
                return Strings.Import_Refuse_InstanceDbUnknown;
            }
        }

        private static void Refuse(ImportItem item, string reason, bool canForce)
        {
            item.Refused = true;
            item.Reason = reason;
            item.CanForce = canForce;
        }

        // Whole file: the block-level <ProgrammingLanguage> follows the
        // interface section (in the real Safety.xml export at ~34 KB), so a
        // head-only read misses it. PLC exports are at most a few MB.
        private static string ReadHead(string file)
        {
            try
            {
                return File.ReadAllText(file, Encoding.UTF8);
            }
            catch
            {
                return "";
            }
        }

        private static bool IsGlobalDbXml(string file)
        {
            return file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                && ReadHead(file).IndexOf("SW.Blocks.GlobalDB", StringComparison.Ordinal) >= 0;
        }

        // Is the block in the project? Unlike FindBlock(name) a failing lookup
        // throws: it must not look like "not there". Replaceable for tests.
        internal Func<string, bool> BlockExists { get; set; }

        private PlcBlock FindBlock(string name)
        {
            if (_plc == null) return null;
            try
            {
                return FindBlock(_plc.BlockGroup, name);
            }
            catch
            {
                return null;
            }
        }

        private static PlcBlock FindBlock(PlcBlockGroup group, string name)
        {
            PlcBlock b = group.Blocks.Find(name);
            if (b != null) return b;
            foreach (PlcBlockUserGroup g in group.Groups)
            {
                b = FindBlock(g, name);
                if (b != null) return b;
            }
            return null;
        }

        // ---- Ordering (moved from MainWindow.OrderForImport) ---------------

        private bool EnsureGraph()
        {
            if (_index != null && _graph != null) return true;
            if (string.IsNullOrEmpty(_masterRoot) || !Directory.Exists(_masterRoot)) return false;
            try
            {
                _index = SymbolIndex.Build(_masterRoot);
                _graph = DependencyGraph.Build(_index);
                return true;
            }
            catch
            {
                _index = null;
                _graph = null;
                return false;
            }
        }

        private List<ImportItem> OrderXml(List<ImportItem> xml)
        {
            bool haveGraph = EnsureGraph();
            var udtOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (haveGraph)
            {
                var udtNames = new List<string>();
                foreach (var i in xml)
                {
                    SymbolInfo s = _index.Resolve(i.Name);
                    if (s != null && s.Kind == SymbolKind.Udt) udtNames.Add(s.Name);
                }
                List<string> ordered = _graph.TopologicalOrder(udtNames);
                for (int n = 0; n < ordered.Count; n++) udtOrder[ordered[n]] = n;
            }

            return xml
                .OrderBy(i => ImportRank(i.File, haveGraph))
                .ThenBy(i => { int idx; return udtOrder.TryGetValue(i.Name, out idx) ? idx : int.MaxValue; })
                .ThenBy(i => i.File, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // 0 = tag table (constants), 1 = UDT, 2 = everything else.
        private int ImportRank(string file, bool haveGraph)
        {
            if (haveGraph)
            {
                SymbolInfo s = _index.Resolve(Path.GetFileNameWithoutExtension(file));
                if (s != null)
                {
                    if (s.Kind == SymbolKind.TagTable) return 0;
                    if (s.Kind == SymbolKind.Udt) return 1;
                    return 2;
                }
            }
            string p = file.Replace('\\', '/');
            if (PathHasFolder(p, "PlcTags")) return 0;
            if (PathHasFolder(p, "PlcDataTypes")) return 1;
            return 2;
        }

        private static bool PathHasFolder(string normalizedPath, string folder)
        {
            foreach (string seg in normalizedPath.Split('/'))
                if (seg.Equals(folder, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // ---- Execute (writes into the project) ----------------------------

        // cancel/progress (optional, audit F-18 Teil 2): a cancel is honoured
        // only between two files (the SCL batch is one unit) - never inside an
        // Openness call. It does not throw: the report says what was imported
        // (Cancelled, NotImported), because those changes are in the project.
        //
        // portal (optional, audit F-18 Teil 2, Schritt 9): the PLC part (XML,
        // SCL sources, global DBs) runs in ExclusiveAccess + ONE transaction on
        // the project. Cancel or an unexpected error rolls ALL of it back
        // (report.RolledBack) - TIA V20 undoes import, generate-from-source and
        // the sources then (prototype P2). Per-file failures that the importer
        // catches are reported as before and do not roll back. Alarm texts and
        // HMI run after the commit, outside a transaction (their rollback is
        // not proven): once they write, a cancel is ignored (CancelTooLate).
        // Without portal (CLI, inline GUI) nothing changes.
        public ImportReport Execute(ImportPlan plan,
            CancellationToken cancel = default(CancellationToken),
            IProgress<OperationProgress> progress = null,
            TiaPortal portal = null)
        {
            _cancel = cancel;
            _progress = progress;
            _total = plan.Accepted.Count();
            _processed = 0;
            _atomic = portal != null && _project != null;
            _cancelClosed = false;

            var report = new ImportReport { Plan = plan };
            foreach (var r in plan.Refusals)
            {
                report.Log.Add(string.Format(Strings.Import_LogRefused, Path.GetFileName(r.File), r.Reason));
            }
            foreach (string n in plan.Notes) report.Log.Add(n);

            // Nothing written yet: a cancel here imports nothing.
            if (StopRequested(report))
            {
                AddCancelLine(report);
                return report;
            }

            using (var writeLock = OpennessWriteLock.TryAcquire(TimeSpan.FromSeconds(5)))
            {
                if (writeLock == null)
                {
                    report.LockBusy = true;
                    report.Log.Add(Strings.Import_LogLockBusy);
                    return report;
                }
                ExecuteLocked(plan, report, portal);
            }
            AddCancelLine(report);
            return report;
        }

        private bool StopRequested(ImportReport report)
        {
            bool requested = _cancel.IsCancellationRequested
                || (_access != null && _access.IsCancellationRequested);
            if (!requested) return false;
            if (_cancelClosed)
            {
                report.CancelTooLate = true;
                return false;
            }
            report.Cancelled = true;
            report.NotImported = _total - _processed;
            return true;
        }

        // At the end of the log, after the lines of what was imported.
        private static void AddCancelLine(ImportReport report)
        {
            if (report.RolledBack)
            {
                report.Log.Add(report.RollbackLine());
            }
            else if (report.Cancelled)
            {
                report.Log.Add(string.Format(Strings.Import_LogCancelled, report.NotImported));
            }
            if (report.CancelTooLate)
            {
                report.Log.Add(Strings.Import_LogCancelTooLate);
            }
        }

        private void Processed(string phase, int files)
        {
            _processed += files;
            OperationProgress.Report(_progress, phase, _processed, _total);
        }

        private void ExecuteLocked(ImportPlan plan, ImportReport report, TiaPortal portal)
        {
            var accepted = plan.Accepted.OrderBy(i => i.Step).ToList();
            bool hasPlc = accepted.Any(i => i.Kind == ImportKind.PlcXml || i.Kind == ImportKind.PlcScl);
            if (!_atomic || !hasPlc)
            {
                if (ExecutePlc(accepted, report)) return;
                ExecuteRest(accepted, report);
                return;
            }

            using (ExclusiveAccess access = portal.ExclusiveAccess(Strings.Import_ExclusiveText))
            {
                _access = access;
                try
                {
                    bool stop;
                    using (Transaction tx = access.Transaction(_project, Strings.Import_TransactionText))
                    {
                        try
                        {
                            stop = ExecutePlc(accepted, report);
                        }
                        catch (Exception ex)
                        {
                            // Disposing the transaction without commit undoes
                            // the PLC part; the error is reported, not lost.
                            MarkRolledBack(report, ex.Message);
                            return;
                        }
                        if (stop)
                        {
                            MarkRolledBack(report, null);
                            return;
                        }
                        tx.CommitOnDispose();
                    }
                }
                finally
                {
                    _access = null;
                }
            }
            ExecuteRest(accepted, report);
        }

        // Nothing of the PLC part stays: counts and "not imported" say so.
        private void MarkRolledBack(ImportReport report, string error)
        {
            report.RolledBack = true;
            report.RollbackError = error;
            report.Cancelled = error == null;
            report.NotImported = _total;
            var plcResult = report.For(ImportKind.PlcXml);
            plcResult.Imported = 0;
            plcResult.Failed = 0;
        }

        // Steps 1-5 (PLC blocks); true when the user cancelled.
        private bool ExecutePlc(List<ImportItem> accepted, ImportReport report)
        {
            var importer = new BlockImporter(_plc);

            // 1-3: XML/SD before SCL (SCL generation resolves against types).
            var xmlBeforeScl = accepted.Where(i => i.Kind == ImportKind.PlcXml
                && !IsGlobalDbXml(i.File)).ToList();
            var scl = accepted.Where(i => i.Kind == ImportKind.PlcScl).Select(i => i.File).ToList();
            var dbs = accepted.Where(i => i.Kind == ImportKind.PlcXml
                && IsGlobalDbXml(i.File)).ToList();

            bool stop = false;
            foreach (var i in xmlBeforeScl)
            {
                if (stop = StopRequested(report)) break;
                importer.ImportFile(i.File);
                Processed(Strings.Kind_PlcBlocks, 1);
            }

            // 4: SCL batch; on failure per file so the culprit is named, in
            // passes so a block may be listed before the FB it instantiates.
            // Batch and its fallback are one unit for cancel.
            if (!stop && scl.Count > 0 && !(stop = StopRequested(report)))
            {
                if (!importer.ImportSclBatch(scl))
                {
                    importer.ImportSclFiles(scl);
                }
                Processed(Strings.Kind_PlcBlocks, scl.Count);
            }

            // 5: global DBs.
            if (!stop)
            {
                foreach (var i in dbs)
                {
                    if (stop = StopRequested(report)) break;
                    importer.ImportFile(i.File);
                    Processed(Strings.Kind_PlcBlocks, 1);
                }
            }

            report.Log.AddRange(importer.Log);
            var plcResult = report.For(ImportKind.PlcXml);
            plcResult.Requested = xmlBeforeScl.Count + dbs.Count + scl.Count;
            plcResult.Imported = importer.ImportedCount;
            plcResult.Failed = importer.FailedCount;
            return stop;
        }

        // Step 6: alarm texts and HMI (never in a transaction). In atomic mode
        // a cancel is honoured only before the first write here.
        private void ExecuteRest(List<ImportItem> accepted, ImportReport report)
        {
            if (_atomic)
            {
                if (StopRequested(report)) return;
                _cancelClosed = true;
            }
            var xlsx = accepted.Where(i => i.Kind == ImportKind.PlcAlarmXlsx).ToList();
            if (xlsx.Count > 0)
            {
                var text = new TextListHandler(_plc);
                var r = report.For(ImportKind.PlcAlarmXlsx);
                r.Requested = xlsx.Count;
                foreach (var i in xlsx)
                {
                    if (StopRequested(report)) return;
                    // Count by TIA's result, not by "the call returned".
                    string message;
                    bool ok = text.ImportFromFile(i.File, out message);
                    report.Log.Add(message);
                    if (ok) r.Imported++; else r.Failed++;
                    Processed(Strings.Kind_PlcTextLists, 1);
                }
            }

            if (RunHmi(accepted, report, ImportKind.HmiTextList, Strings.Kind_HmiTextLists,
                () => new HmiTextListHandler(), (h, f) => h.ImportSingleFile(_project, f, _masterRoot),
                h => h.ConnectionLost, h => h.Log, h => h.ImportedCount, h => h.FailedCount)) return;
            if (RunHmi(accepted, report, ImportKind.HmiTagTable, Strings.Kind_HmiTagTables,
                () => new HmiTagTableHandler(), (h, f) => h.ImportSingleFile(_project, f, _masterRoot),
                h => h.ConnectionLost, h => h.Log, h => h.ImportedCount, h => h.FailedCount)) return;
            if (RunHmi(accepted, report, ImportKind.HmiScreen, Strings.Kind_HmiScreens,
                () => new HmiScreenHandler(), (h, f) => h.ImportSingleFile(_project, f, _masterRoot),
                h => h.ConnectionLost, h => h.Log, h => h.ImportedCount, h => h.FailedCount)) return;
            if (RunHmi(accepted, report, ImportKind.HmiPopup, Strings.Kind_HmiPopups,
                () => new HmiScreenPopupHandler(), (h, f) => h.ImportSingleFile(_project, f, _masterRoot),
                h => h.ConnectionLost, h => h.Log, h => h.ImportedCount, h => h.FailedCount)) return;
            if (RunHmi(accepted, report, ImportKind.HmiTemplate, Strings.Kind_HmiTemplates,
                () => new HmiScreenTemplateHandler(), (h, f) => h.ImportSingleFile(_project, f, _masterRoot),
                h => h.ConnectionLost, h => h.Log, h => h.ImportedCount, h => h.FailedCount)) return;
            if (RunHmi(accepted, report, ImportKind.HmiSlidein, Strings.Kind_HmiSlideins,
                () => new HmiScreenSlideinHandler(), (h, f) => h.ImportSingleFile(_project, f, _masterRoot),
                h => h.ConnectionLost, h => h.Log, h => h.ImportedCount, h => h.FailedCount)) return;

            // Faceplates: per type directory, not per file.
            var fpFiles = accepted.Where(i => i.Kind == ImportKind.HmiFaceplate)
                .Select(i => i.File).ToList();
            if (fpFiles.Count > 0)
            {
                if (StopRequested(report)) return;
                var r = report.For(ImportKind.HmiFaceplate);
                r.Requested = fpFiles.Count;
                if (_project == null)
                {
                    report.Log.Add(string.Format(Strings.Import_LogSkippedNoProject, Strings.Kind_HmiFaceplates));
                }
                else
                {
                    var fp = new HmiFaceplateHandler();
                    fp.ImportChangedFiles(_project, fpFiles, _masterRoot);
                    report.Log.AddRange(fp.Log);
                    r.Imported = fp.ImportedCount;
                    r.Failed = fp.FailedCount;
                }
                Processed(Strings.Kind_HmiFaceplates, fpFiles.Count);
            }
        }

        // Returns true when the user cancelled (stop the remaining kinds).
        private bool RunHmi<T>(List<ImportItem> accepted, ImportReport report,
            ImportKind kind, string label, Func<T> create, Action<T, string> import,
            Func<T, bool> lost, Func<T, List<string>> log,
            Func<T, int> imported, Func<T, int> failed)
        {
            var files = accepted.Where(i => i.Kind == kind).Select(i => i.File).ToList();
            if (files.Count == 0) return false;
            var r = report.For(kind);
            r.Requested = files.Count;
            if (_project == null)
            {
                report.Log.Add(string.Format(Strings.Import_LogSkippedNoProject, label));
                Processed(label, files.Count);
                return false;
            }
            T h = create();
            bool stop = false;
            foreach (string f in files)
            {
                if (stop = StopRequested(report)) break;
                import(h, f);
                Processed(label, 1);
                if (lost(h)) break;
            }
            report.Log.AddRange(log(h));
            r.Imported = imported(h);
            r.Failed = failed(h);
            return stop;
        }
    }
}
