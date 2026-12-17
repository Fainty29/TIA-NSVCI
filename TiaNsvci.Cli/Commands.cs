using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiaNsvci.Cli
{
    internal static class Commands
    {
        public const int Ok = 0, Errors = 1, Refused = 2, NoConnection = 3, Usage = 4;


        // MCP server on stdio: stdout carries JSON-RPC only, the server logs to stderr.
        private static int Mcp()
        {
            // A reader of our own instead of Console.InputEncoding: SetConsoleCP throws
            // without a console, and the reader drops a BOM some clients send first.
            var input = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false), true);
            var runner = new ProcessChildRunner(System.Reflection.Assembly.GetEntryAssembly().Location);
            var server = new McpServer(runner, AppSettings.Load, TimeSpan.FromSeconds(40));
            return server.Run(input, Console.Out);
        }

        public static int Run(string[] args)
        {
            var a = new Args(args);
            try
            {
                // Clear error instead of a FileNotFoundException crash when no
                // Openness API folder was found. Siemens types are only touched
                // in the command methods below, never here.
                if (NeedsApi(a.Command) && TiaApiResolver.ApiFolder == null)
                {
                    Out(new Obj().Add("ok", false).Add("exitCode", NoConnection)
                        .Add("error", Strings.Tia_Diag_ApiFolderNone)
                        .Add("diagnostics", TiaApiResolver.DescribeSelection()));
                    return NoConnection;
                }

                switch (a.Command)
                {
                    case "status": return Status(a);
                    case "compare": return Compare(a);
                    case "import": return Import(a);
                    case "compile": return Compile(a);
                    case "export": return Export(a);
                    case "where-used": return WhereUsed(a);
                    case "check": return Check();
                    case "mcp": return Mcp();
                    case "version":
                    case "--version":
                        Out(new Obj().Add("command", "version").Add("version", AppVersion.Current));
                        return Ok;
                    case null:
                    case "help":
                    case "--help":
                    case "-h":
                        Console.WriteLine(CliText.Get("Cli_Usage"));
                        return a.Command == null ? Usage : Ok;
                    default:
                        return Fail(Usage, string.Format(Strings.Cli_UnknownCommand, a.Command));
                }
            }
            catch (ArgumentException ex)
            {
                return Fail(Usage, ex.Message);
            }
            catch (Exception ex)
            {
                return Fail(Errors, ex.GetType().Name + ": " + ex.Message);
            }
        }

        // where-used reads only the master folder, so it works without TIA.
        private static bool NeedsApi(string command)
        {
            switch (command)
            {
                case "status": case "compare": case "import":
                case "compile": case "export":
                    return true;
                default:
                    return false;
            }
        }

        // Settings that could not be read run on defaults and the file is
        // left alone (audit F-06). Say so on stderr - stdout stays JSON only
        // (CODE_STANDARDS §3), exit codes are unchanged.
        private static AppSettings LoadSettings()
        {
            var settings = AppSettings.Load();
            if (settings.LoadWarning != null)
            {
                Console.Error.WriteLine(settings.LoadWarning);
            }
            return settings;
        }

        // --plc picks the PLC in a multi-PLC project; without it the PLC
        // stored for this project in the machine registry is used (audit F-14).
        private static TiaSession AttachSession(Args a, out string error)
        {
            return TiaSession.Attach(a.Opt("project"), a.Opt("plc"), PlcFromRegistry, out error);
        }

        private static string PlcFromRegistry(string projectFile)
        {
            if (string.IsNullOrEmpty(projectFile)) return null;
            // No legacy settings: the registry file is only read here, never
            // migrated or written.
            MachineEntry m = MachineRegistry.LoadOrMigrate(null)
                .FindByProjectFile(Path.GetFileName(projectFile));
            return m != null ? m.PlcName : null;
        }

        // ---- check ----------------------------------------------------------

        // System check without TIA: only the probe runs, no session is attached.
        private static int Check()
        {
            var results = SystemCheck.Evaluate(WindowsSystemProbe.Gather(LoadSettings(), isFirstStart: false));
            bool ok = !results.Any(r => r.Status == CheckStatus.Error);
            Out(new Obj()
                .Add("command", "check")
                .Add("ok", ok)
                .Add("checks", results.Select(r => new Obj()
                    .Add("id", r.Id).Add("status", r.Status)
                    .Add("message", r.Message).Add("fix", r.Fix)).ToList()));
            return ok ? Ok : Errors;
        }

        // ---- status ---------------------------------------------------------

        private static int Status(Args a)
        {
            var settings = LoadSettings();
            var procs = TiaSession.ListProcesses();
            var o = new Obj()
                .Add("command", "status")
                .Add("tiaProcesses", procs.Select(p => new Obj()
                    .Add("pid", p.Id).Add("project", p.ProjectPath)).ToList());

            string error;
            using (TiaSession s = AttachSession(a, out error))
            {
                if (s == null)
                {
                    o.Add("ok", false).Add("error", error)
                     .Add("diagnostics", TiaSession.BuildConnectionDiagnostics());
                    Out(o);
                    return NoConnection;
                }
                string masterSource;
                string master = ResolveMaster(a, settings, s.ProjectFile, out masterSource);
                o.Add("ok", true)
                 .Add("pid", s.ProcessId)
                 .Add("project", s.Project.Name)
                 .Add("projectFile", s.ProjectFile)
                 .Add("plc", s.Plc.Name)
                 .Add("opennessVersion", OpennessVersion())
                 .Add("master", master)
                 .Add("masterSource", masterSource);
                AddGit(o, master, s.ProjectFile);
            }
            Out(o);
            return Ok;
        }

        // ---- compare --------------------------------------------------------

        private static int Compare(Args a)
        {
            var settings = LoadSettings();
            CompareScope scope = CompareScope.Parse(a.Opt("scope"));
            string error;
            using (TiaSession s = AttachSession(a, out error))
            {
                if (s == null) return Fail(NoConnection, error);
                string masterSource;
                string master = ResolveMaster(a, settings, s.ProjectFile, out masterSource);
                if (master == null) return Fail(Usage, Strings.Cli_NoMasterFolder);

                ProjectCompareResult r = CompareService.CompareProjectVsMaster(
                    s.Plc, s.Project, master, settings, scope);
                try
                {
                    var rows = a.Flag("all") ? r.Rows
                        : r.Rows.Where(x => x.Status != CompareStatus.Identical).ToList();
                    Out(new Obj()
                        .Add("command", "compare")
                        .Add("master", master)
                        .Add("counts", new Obj()
                            .Add("modified", r.Rows.Count(x => x.Status == CompareStatus.Modified))
                            .Add("onlyInMaster", r.Rows.Count(x => x.Status == CompareStatus.OnlyInLeft))
                            .Add("onlyInProject", r.Rows.Count(x => x.Status == CompareStatus.OnlyInRight))
                            .Add("identical", r.Rows.Count(x => x.Status == CompareStatus.Identical)))
                        .Add("exportSkipped", r.Exporter.SkipReasons.ToList())
                        .Add("rows", rows.Select(x => new Obj()
                            .Add("path", x.RelativePath)
                            .Add("status", StatusName(x.Status))
                            .Add("origin", x.Origin.ToString())
                            .Add("changeBlocks", x.ChangeBlocks)).ToList()));
                }
                finally
                {
                    CompareService.TryDeleteTempDir(r.ProjectExportRoot);
                }
                return Ok;
            }
        }

        private static string StatusName(CompareStatus s)
        {
            switch (s)
            {
                case CompareStatus.OnlyInLeft: return "onlyInMaster";
                case CompareStatus.OnlyInRight: return "onlyInProject";
                case CompareStatus.Modified: return "modified";
                default: return "identical";
            }
        }

        // ---- import ---------------------------------------------------------

        private static int Import(Args a)
        {
            if (a.Positional.Count == 0) return Fail(Usage, Strings.Cli_ImportNeedsFiles);
            bool apply = a.Flag("apply");
            string actorArg = a.Opt("actor");
            string originText = a.Opt("origin");
            string sessionId = a.Opt("session-id");
            string transcript = a.Opt("transcript");
            string compileMode = (a.Opt("compile") ?? "plc").ToLowerInvariant();
            if (compileMode != "plc" && compileMode != "blocks" && compileMode != "none")
            {
                return Fail(Usage, Strings.Cli_CompileModeInvalid);
            }

            var settings = LoadSettings();
            string error;
            using (TiaSession s = AttachSession(a, out error))
            {
                if (s == null) return Fail(NoConnection, error);
                string masterSource;
                string master = ResolveMaster(a, settings, s.ProjectFile, out masterSource);
                if (master == null) return Fail(Usage, Strings.Cli_NoMasterFolder);

                var files = new List<string>();
                foreach (string f in a.Positional)
                {
                    string full = Path.GetFullPath(f);
                    if (!File.Exists(full)) return Fail(Usage, string.Format(Strings.Cli_FileNotFound, f));
                    if (!IsUnder(full, master)) return Fail(Usage, string.Format(Strings.Cli_FileNotInMaster, full));
                    files.Add(full);
                }

                var guards = new ImportGuardOptions
                {
                    ForceOrigin = a.Flag("force-origin"),
                    DenyList = settings.ImportDenyList ?? ImportGuardOptions.DefaultDenyList()
                };
                var service = new ImportService(s.Plc, s.Project, master, guards);

                List<string> originNotes;
                Dictionary<string, ChangeOrigin> origins;
                if (guards.ForceOrigin)
                {
                    origins = null;
                    originNotes = new List<string> { Strings.Cli_OriginCheckSkipped };
                }
                else
                {
                    origins = OriginCheck.ForFiles(s.Plc, master, files,
                        settings.UseSdForGraphical, out originNotes);
                }

                ImportPlan plan = service.Plan(files, origins);
                var o = new Obj()
                    .Add("command", "import")
                    .Add("apply", apply)
                    .Add("master", master)
                    .Add("plan", plan.Items.Select(i => new Obj()
                        .Add("step", i.Refused ? (object)null : i.Step)
                        .Add("file", Rel(master, i.File))
                        .Add("kind", i.Kind.ToString())
                        .Add("origin", origins != null && origins.ContainsKey(i.File) ? origins[i.File].ToString() : null)
                        .Add("refused", i.Refused)
                        .Add("canForce", i.CanForce)
                        .Add("note", i.Reason)).ToList())
                    .Add("notes", plan.Notes.Concat(originNotes).ToList());

                bool anyRefused = plan.Refusals.Any();
                if (!apply)
                {
                    Out(o);
                    return anyRefused ? Refused : Ok;
                }
                if (!plan.Accepted.Any())
                {
                    o.Add("error", Strings.Cli_NothingToImport);
                    Out(o);
                    return Refused;
                }

                ImportReport report = service.Execute(plan);
                o.Add("imported", report.TotalImported)
                 .Add("failed", report.TotalFailed)
                 .Add("log", report.Log);
                if (report.LockBusy)
                {
                    Out(o);
                    return Refused;
                }

                CompileOutcome compile = null;
                if (compileMode == "plc")
                {
                    compile = CompileService.CompilePlc(s.Plc);
                }
                else if (compileMode == "blocks")
                {
                    var names = plan.Accepted
                        .Where(i => i.Kind == ImportKind.PlcScl || i.Kind == ImportKind.PlcXml)
                        .Select(i => i.Name).ToList();
                    compile = CompileService.CompileBlocks(s.Plc, names);
                }
                if (compile != null) o.Add("compile", CompileJson(compile));

                string actorName;
                string actor = ImportAuditLog.ResolveActor(actorArg, out actorName);
                var auditEntry = new ImportAuditEntry
                {
                    Ts = DateTimeOffset.Now,
                    Actor = actor,
                    ActorName = actorName,
                    Origin = originText,
                    SessionId = sessionId,
                    Transcript = transcript,
                    Project = s.Project != null ? s.Project.Name : null,
                    Plc = s.Plc != null ? s.Plc.Name : null,
                    Files = plan.Accepted.Select(i => Rel(master, i.File)).ToList(),
                    Failed = report.TotalFailed,
                    Compile = compileMode,
                    CompileOk = compile != null ? compile.Ok : (bool?)null,
                    ToolVersion = AppVersion.Current
                };
                ImportAuditLog.FillGitState(master, auditEntry);
                ImportAuditLog.Append(master, auditEntry);

                Out(o);

                if (report.TotalFailed > 0 || (compile != null && !compile.Ok)) return Errors;
                return anyRefused ? Refused : Ok;
            }
        }

        // ---- compile --------------------------------------------------------

        private static int Compile(Args a)
        {
            string error;
            using (TiaSession s = AttachSession(a, out error))
            {
                if (s == null) return Fail(NoConnection, error);
                using (var writeLock = OpennessWriteLock.TryAcquire(TimeSpan.FromSeconds(5)))
                {
                    if (writeLock == null) return Fail(Refused, Strings.Cli_ProjectWriteLocked);
                    string blocks = a.Opt("blocks");
                    CompileOutcome c = string.IsNullOrWhiteSpace(blocks)
                        ? CompileService.CompilePlc(s.Plc)
                        : CompileService.CompileBlocks(s.Plc,
                            blocks.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
                    Out(new Obj().Add("command", "compile").Add("compile", CompileJson(c)));
                    return c.Ok ? Ok : Errors;
                }
            }
        }

        private static Obj CompileJson(CompileOutcome c)
        {
            return new Obj()
                .Add("state", c.State)
                .Add("errors", c.ErrorCount)
                .Add("warnings", c.WarningCount)
                .Add("failure", c.Failure)
                .Add("messages", c.Messages
                    .OrderBy(m => m.State == "Error" ? 0 : m.State == "Warning" ? 1 : 2)
                    .Select(m => new Obj()
                        .Add("state", m.State)
                        .Add("path", m.Path)
                        .Add("text", m.Description)).ToList());
        }

        // ---- export ---------------------------------------------------------

        private static int Export(Args a)
        {
            var settings = LoadSettings();
            CompareScope scope = CompareScope.Parse(a.Opt("scope"));
            string error;
            using (TiaSession s = AttachSession(a, out error))
            {
                if (s == null) return Fail(NoConnection, error);
                string masterSource;
                string master = ResolveMaster(a, settings, s.ProjectFile, out masterSource);
                if (master == null) return Fail(Usage, Strings.Cli_NoMasterFolder);

                bool checkOnly = a.Flag("check");
                using (var writeLock = checkOnly ? null : OpennessWriteLock.TryAcquire(TimeSpan.FromSeconds(5)))
                {
                    if (!checkOnly && writeLock == null) return Fail(Refused, Strings.Cli_ProjectWriteLocked);

                    // Round-trip guard: never overwrite master edits TIA does not have.
                    ExportGuardResult guard = ExportGuard.Check(s.Plc, s.Project, master, settings, scope);
                    var atRisk = guard.AtRisk.Select(x => new Obj()
                        .Add("path", x.RelativePath)
                        .Add("origin", x.Origin.ToString())
                        .Add("changeBlocks", x.ChangeBlocks)).ToList();
                    if (checkOnly || (guard.AtRisk.Count > 0 && !a.Flag("force-origin")))
                    {
                        // Blocks TIA could not export show up as "only in master": not at risk, but worth seeing.
                        List<string> skipped = guard.Compare.Exporter.SkipReasons.ToList();
                        guard.Discard();
                        bool refused = guard.AtRisk.Count > 0;
                        Out(new Obj()
                            .Add("command", "export")
                            .Add("ok", !refused)
                            .Add("checkOnly", checkOnly)
                            .Add("master", master)
                            .Add("error", refused
                                ? string.Format(Strings.Cli_ExportAtRisk, guard.AtRisk.Count)
                                : null)
                            .Add("atRisk", atRisk)
                            .Add("exportSkipped", skipped));
                        return refused ? Refused : Ok;
                    }

                    BlockExporter exp = ExportGuard.Export(s.Plc, s.Project, master, settings, scope,
                        guard, "nsvci export → " + master);

                    var o = new Obj()
                        .Add("command", "export")
                        .Add("master", master)
                        .Add("forcedOverAtRisk", atRisk)
                        .Add("reused", exp.ReusedCount)
                        .Add("exported", exp.ExportedCount)
                        .Add("skipped", exp.SkippedCount)
                        .Add("skipReasons", exp.SkipReasons.ToList());
                    var git = new GitService(master);
                    if (git.IsRepository())
                    {
                        // The export itself is done; a git failure here is
                        // reported, not turned into a failed export.
                        try
                        {
                            o.Add("gitChanged", git.GetPendingFiles()
                                .Select(f => f.Status + " " + f.Path).ToList());
                        }
                        catch (GitException ex)
                        {
                            o.Add("gitError", ex.Message);
                        }
                    }
                    Out(o);
                    return exp.SkippedCount > 0 ? Errors : Ok;
                }
            }
        }

        // ---- where-used (no TIA needed) ------------------------------------

        private static int WhereUsed(Args a)
        {
            if (a.Positional.Count != 1) return Fail(Usage, Strings.Cli_WhereUsedNeedsName);
            var settings = LoadSettings();
            string masterSource;
            string master = ResolveMaster(a, settings, null, out masterSource);
            if (master == null) return Fail(Usage, Strings.Cli_NoMasterFolder);

            string name = a.Positional[0];
            SymbolIndex index = SymbolIndex.Build(master);
            DependencyGraph graph = DependencyGraph.Build(index);
            SymbolInfo sym = index.Resolve(name);
            if (sym == null) return Fail(Errors, string.Format(Strings.Cli_SymbolNotFound, name));

            Func<string, Obj> describe = n =>
            {
                SymbolInfo si = index.Resolve(n);
                return new Obj().Add("name", n)
                    .Add("kind", si != null ? si.Kind.ToString() : null)
                    .Add("file", si != null ? si.RelativePath : null);
            };
            var direct = graph.DirectDependents(sym.Name).OrderBy(x => x).ToList();
            var transitive = graph.TransitiveDependents(sym.Name).Except(direct).OrderBy(x => x).ToList();
            Out(new Obj()
                .Add("command", "where-used")
                .Add("symbol", describe(sym.Name))
                .Add("uses", graph.DirectDependencies(sym.Name).OrderBy(x => x).ToList())
                .Add("directDependents", direct.Select(describe).ToList())
                .Add("indirectDependents", transitive.Select(describe).ToList()));
            return Ok;
        }

        // ---- helpers ----------------------------------------------------

        // --master, else machine registry for the attached project, else the
        // fixed master path from the settings, else the git root of the cwd.
        private static string ResolveMaster(Args a, AppSettings settings,
            string projectFile, out string source)
        {
            string opt = a.Opt("master");
            if (!string.IsNullOrEmpty(opt))
            {
                source = "--master";
                return Directory.Exists(opt) ? Path.GetFullPath(opt).TrimEnd('\\') : null;
            }
            if (projectFile != null)
            {
                var registry = MachineRegistry.LoadOrMigrate(settings);
                MachineEntry m = registry.FindByProjectFile(Path.GetFileName(projectFile));
                if (m != null && !string.IsNullOrEmpty(m.MasterRootPath) && Directory.Exists(m.MasterRootPath))
                {
                    source = "machineRegistry";
                    return m.MasterRootPath.TrimEnd('\\');
                }
            }
            if (!string.IsNullOrEmpty(settings.MasterRootPath) && Directory.Exists(settings.MasterRootPath))
            {
                source = "settings";
                return settings.MasterRootPath.TrimEnd('\\');
            }
            string dir = Directory.GetCurrentDirectory();
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir, ".git")))
                {
                    source = "gitRootOfCwd";
                    return dir;
                }
                dir = Path.GetDirectoryName(dir);
            }
            source = null;
            return null;
        }

        private static void AddGit(Obj o, string master, string projectFile)
        {
            if (master == null) return;
            var git = new GitService(master);
            if (!git.IsRepository()) return;
            // Git info is supplementary: a failure is reported in the JSON
            // ("gitError"), the command result and exit code stay as they are.
            string branch;
            try
            {
                branch = git.GetCurrentBranch();
                string head = git.GetCurrentCommitShortHash();
                o.Add("branch", branch)
                 .Add("head", head.Length > 0 ? head : null);
            }
            catch (GitException ex)
            {
                o.Add("gitError", ex.Message);
                return;
            }
            var settings = LoadSettings();
            var registry = MachineRegistry.LoadOrMigrate(settings);
            MachineEntry m = projectFile != null ? registry.FindByProjectFile(Path.GetFileName(projectFile)) : null;
            if (m != null && !string.IsNullOrEmpty(m.Branch))
            {
                o.Add("expectedBranch", m.Branch)
                 .Add("branchMatches", string.Equals(m.Branch, branch, StringComparison.OrdinalIgnoreCase));
            }
        }

        private static string OpennessVersion()
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(x => x.GetName().Name == "Siemens.Engineering");
            return asm != null ? asm.GetName().Version.ToString() : null;
        }

        internal static bool IsUnder(string file, string root)
        {
            string r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            return file.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        internal static string Rel(string root, string file)
        {
            return IsUnder(file, root) ? file.Substring(root.TrimEnd('\\').Length + 1) : file;
        }

        private static void Out(Obj o)
        {
            Console.WriteLine(Json.Write(o));
        }

        private static int Fail(int code, string message)
        {
            Out(new Obj().Add("ok", false).Add("exitCode", code).Add("error", message));
            return code;
        }
    }

    // Minimal argument parser: first token = command, --name value options,
    // --flag switches (known flags only), the rest positional.
    internal class Args
    {
        private static readonly HashSet<string> FlagNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase) { "apply", "force-origin", "all", "check" };

        public string Command { get; }
        public List<string> Positional { get; } = new List<string>();
        private readonly Dictionary<string, string> _opts =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Args(string[] args)
        {
            int i = 0;
            if (args.Length > 0) { Command = args[0].ToLowerInvariant(); i = 1; }
            for (; i < args.Length; i++)
            {
                string t = args[i];
                if (t.StartsWith("--"))
                {
                    string name = t.Substring(2);
                    if (FlagNames.Contains(name)) { _flags.Add(name); continue; }
                    if (i + 1 >= args.Length) throw new ArgumentException(string.Format(Strings.Cli_ValueMissing, t));
                    _opts[name] = args[++i];
                    continue;
                }
                Positional.Add(t);
            }
        }

        public string Opt(string name)
        {
            string v;
            return _opts.TryGetValue(name, out v) ? v : null;
        }

        public bool Flag(string name) { return _flags.Contains(name); }
    }
}
