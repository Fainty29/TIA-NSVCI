using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TiaNsvci
{
    /// <summary>
    /// The `nsvci mcp` server: newline-delimited JSON-RPC on stdin/stdout. The reader
    /// loop stays on the calling thread and never blocks on a tool call (each runs on
    /// the thread pool), so ping and cancel are answered while a 40 s call waits.
    /// Two traps it closes: children attach to the cached project only (project
    /// pinning, so an import cannot land in a project the user opened meanwhile), and
    /// the process does not exit while a write child still runs (its pipes would die
    /// with us and crash it mid-import).
    /// </summary>
    public sealed class McpServer
    {
        private static readonly string[] KnownVersions = { "2025-06-18", "2025-03-26", "2024-11-05" };
        private const string NoMasterMessage = "no master folder – pass `master` or set it in the GUI";
        private const string NoProjectMessage =
            "no TIA project with a master folder is known – call nsvci_status (TIA must have the project open), or pass `master` and `project`";
        private const string BothOrNeitherMessage = "pass both `master` and `project`, or neither";
        private const string ProjectMismatchMessage =
            "`project` does not match the project nsvci_status reported – pass both `master` and `project`, or call nsvci_status";
        private const string ProjectGoneHint = "the TIA project changed or was closed – call nsvci_status";
        private static readonly HashSet<string> PinnedTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "nsvci_compare", "nsvci_import", "nsvci_compile", "nsvci_export"
        };

        private readonly Func<AppSettings> _settings;
        private readonly TextWriter _stderr;
        private readonly McpJobManager _jobs;
        private readonly MasterResolver _resolver = new MasterResolver();

        private readonly object _writeLock = new object();
        private readonly object _callLock = new object();
        private readonly Dictionary<string, CancellationTokenSource> _calls = new Dictionary<string, CancellationTokenSource>();
        private readonly List<Task> _callTasks = new List<Task>();
        private readonly HashSet<string> _pinnedJobs = new HashSet<string>(StringComparer.Ordinal);
        private Obj _pendingChange;
        private TextWriter _output;

        public McpServer(IChildRunner runner, Func<AppSettings> settings, TimeSpan inlineWait)
            : this(runner, settings, inlineWait, Console.Error, TimeSpan.FromSeconds(10))
        {
        }

        internal McpServer(IChildRunner runner, Func<AppSettings> settings, TimeSpan inlineWait, TextWriter stderr, TimeSpan progressInterval)
        {
            _settings = settings;
            _stderr = stderr;
            _jobs = new McpJobManager(runner, inlineWait, () => DateTime.UtcNow, stderr, progressInterval);
            _jobs.ChildFinished += OnChildFinished;
        }

        /// <summary>Serves until input ends; returns 0 once every write child has finished.</summary>
        public int Run(TextReader input, TextWriter output)
        {
            _output = output;
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Trim().Length > 0) Dispatch(line);
            }

            // Input closed: stop waiting in every open call (read children die, write
            // children keep running), let the calls finish so none starts a child
            // after Shutdown looked, then wait for the write children.
            // Cancel outside the lock: Cancel runs continuations inline, and a call
            // that ends there removes itself from _calls under the same lock.
            CancellationTokenSource[] open;
            Task[] pending;
            lock (_callLock)
            {
                open = _calls.Values.ToArray();
                pending = _callTasks.ToArray();
            }
            foreach (var cts in open) cts.Cancel();
            Task.WaitAll(pending);
            _jobs.Shutdown().Wait();
            return 0;
        }

        // ---- dispatch -----------------------------------------------------

        private void Dispatch(string line)
        {
            Dictionary<string, object> msg;
            try { msg = JsonRead.Parse(line) as Dictionary<string, object>; }
            catch (FormatException ex)
            {
                SendError(null, -32700, "Parse error: " + ex.Message);
                return;
            }
            object id = null;
            bool isRequest = msg != null && msg.TryGetValue("id", out id);
            string method = msg != null && msg.ContainsKey("method") ? msg["method"] as string : null;
            if (method == null)
            {
                if (isRequest || msg == null) SendError(id, -32600, "Invalid request");
                return;
            }
            var prms = msg.ContainsKey("params") ? msg["params"] as Dictionary<string, object> : null;
            prms = prms ?? new Dictionary<string, object>();

            if (!isRequest)
            {
                if (method == "notifications/cancelled") CancelCall(prms);
                return;
            }
            switch (method)
            {
                case "initialize": SendResult(id, Initialize(prms)); break;
                case "ping": SendResult(id, new Obj()); break;
                case "tools/list": SendResult(id, new Obj().Add("tools", McpToolCatalog.ListTools())); break;
                case "tools/call": StartCall(id, prms); break;
                default: SendError(id, -32601, "Method not found: " + method); break;
            }
        }

        private static Obj Initialize(Dictionary<string, object> prms)
        {
            object v;
            string requested = prms.TryGetValue("protocolVersion", out v) ? v as string : null;
            string version = KnownVersions.Contains(requested) ? requested : KnownVersions[0];
            return new Obj()
                .Add("protocolVersion", version)
                .Add("capabilities", new Obj().Add("tools", new Obj()))
                .Add("serverInfo", new Obj().Add("name", "nsvci").Add("version", AppVersion.Current))
                .Add("instructions", McpInstructions.Text);
        }

        private void CancelCall(Dictionary<string, object> prms)
        {
            object requestId;
            if (!prms.TryGetValue("requestId", out requestId)) return;
            CancellationTokenSource cts;
            lock (_callLock)
            {
                if (!_calls.TryGetValue(IdKey(requestId), out cts)) return;
            }
            cts.Cancel();
        }

        // ---- tools/call ---------------------------------------------------

        private void StartCall(object id, Dictionary<string, object> prms)
        {
            string key = IdKey(id);
            var cts = new CancellationTokenSource();
            lock (_callLock)
            {
                _calls[key] = cts;
                _callTasks.RemoveAll(t => t.IsCompleted);
                _callTasks.Add(Task.Run(() => RunCall(id, key, prms, cts)));
            }
        }

        private async Task RunCall(object id, string key, Dictionary<string, object> prms, CancellationTokenSource cts)
        {
            try
            {
                ToolResult result = await HandleCall(prms, cts.Token).ConfigureAwait(false);
                // A cancelled request gets no response (MCP); on input end nobody reads it.
                if (!cts.IsCancellationRequested) SendResult(id, result.ToCallResult());
            }
            catch (ParamException ex)
            {
                SendError(id, -32602, ex.Message);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // Cancelled before a child was started: nothing to report.
            }
            catch (Exception ex)
            {
                _stderr.WriteLine("nsvci mcp: tools/call failed: " + ex);
                if (!cts.IsCancellationRequested)
                    SendResult(id, ToolResult.Errors(ex.GetType().Name + ": " + ex.Message).ToCallResult());
            }
            finally
            {
                lock (_callLock)
                {
                    CancellationTokenSource current;
                    if (_calls.TryGetValue(key, out current) && current == cts) _calls.Remove(key);
                }
            }
        }

        private async Task<ToolResult> HandleCall(Dictionary<string, object> prms, CancellationToken ct)
        {
            string tool = prms.ContainsKey("name") ? prms["name"] as string : null;
            if (string.IsNullOrEmpty(tool)) throw new ParamException("Parameter 'name' is required.");
            Dictionary<string, object> args = ArgsOf(prms);
            Action<long> onWaiting = ProgressReporter(prms);

            switch (tool)
            {
                case "nsvci_job":
                    string jobId = RequiredString(args, "jobId");
                    return AfterDelivery(await _jobs.PollAsync(jobId, PollWait(args)).ConfigureAwait(false), jobId, false);
                case "nsvci_job_cancel":
                    return _jobs.Cancel(RequiredString(args, "jobId"));
                case "nsvci_write_file":
                    string busy = _jobs.BusyJobId;
                    if (busy != null)
                        return ToolResult.Refused("job " + busy + " (" + _jobs.BusyTool + ") still running – poll it with nsvci_job", null);
                    break;
                case "nsvci_list_files":
                case "nsvci_read_file":
                    break;
                default:
                    if (!McpToolCatalog.IsChildTool(tool)) throw new ParamException("Unknown tool: " + tool);
                    break;
            }

            string explicitMaster = OptString(args, "master");
            if (!McpToolCatalog.IsChildTool(tool)) return await FileTool(tool, args, explicitMaster, ct, onWaiting).ConfigureAwait(false);
            if (!PinnedTools.Contains(tool))
                return await RunChild(tool, args, explicitMaster ?? _resolver.Master, false, ct, onWaiting).ConfigureAwait(false);

            // SAFETY: a write-capable child gets --master and --project from one
            // source - both from the call, or both from the nsvci_status cache.
            // Mixing them is how A's files end up in project B.
            string explicitProject = OptString(args, "project");
            if (explicitMaster != null && explicitProject != null)
                return await RunChild(tool, args, explicitMaster, false, ct, onWaiting).ConfigureAwait(false);
            if (explicitMaster != null) return ToolResult.Usage(BothOrNeitherMessage, null);

            if (_resolver.Master == null || _resolver.ProjectFile == null)
            {
                ToolResult status = await RunStatus(tool, ct, onWaiting).ConfigureAwait(false);
                string meaning = Value(status.Body, "meaning") as string;
                if (meaning == "running") return status;
                if (_resolver.Master == null) return meaning == "refused" ? status : ToolResult.Usage(NoMasterMessage, null);
            }
            // One snapshot per call: --master and the pin must come from the same state.
            string cachedMaster, cachedProject;
            _resolver.Snapshot(out cachedMaster, out cachedProject);
            // Fail closed: without a known project such a call starts no child.
            if (cachedMaster == null || cachedProject == null) return ToolResult.Usage(NoProjectMessage, null);
            if (explicitProject != null && cachedProject.IndexOf(explicitProject, StringComparison.OrdinalIgnoreCase) < 0)
                return ToolResult.Usage(ProjectMismatchMessage, null);
            // Pin the child to the cached project, so a project the user opened
            // meanwhile makes it fail (exit 3) instead of taking our master.
            args = new Dictionary<string, object>(args) { ["project"] = cachedProject };
            return await RunChild(tool, args, cachedMaster, true, ct, onWaiting).ConfigureAwait(false);
        }

        // Starts nsvci_status so OnChildFinished fills the cache; a still running
        // status gets a hint to call the tool again.
        private async Task<ToolResult> RunStatus(string tool, CancellationToken ct, Action<long> onWaiting)
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            ToolInvocation status = Build("nsvci_status", new Dictionary<string, object>(), null);
            ToolResult r = await _jobs.StartAsync(status, Environment.CurrentDirectory, ct, onWaiting).ConfigureAwait(false);
            if (Value(r.Body, "meaning") as string == "running")
            {
                SetKey(r.Body, "hint", "master folder unknown – started nsvci_status as job " + Value(r.Body, "jobId")
                    + "; poll it, then call " + tool + " again");
            }
            return r;
        }

        private async Task<ToolResult> RunChild(string tool, Dictionary<string, object> args, string master, bool pinned,
            CancellationToken ct, Action<long> onWaiting)
        {
            ToolInvocation inv = Build(tool, args, master);
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            ToolResult r = await _jobs.StartAsync(inv, master ?? Environment.CurrentDirectory, ct, onWaiting).ConfigureAwait(false);
            if (pinned && Value(r.Body, "meaning") as string == "running")
            {
                lock (_pinnedJobs) _pinnedJobs.Add((string)Value(r.Body, "jobId"));
            }
            return AfterDelivery(r, null, pinned);
        }

        // Post-processing of a child result: pinned exit 3 drops the cache, a master
        // change seen since the last delivered result is attached.
        // polledJobId: the job a nsvci_job call delivered (its pinning was recorded when it went running).
        private ToolResult AfterDelivery(ToolResult r, string polledJobId, bool pinned)
        {
            string meaning = Value(r.Body, "meaning") as string;
            if (meaning == "running") return r;
            if (polledJobId != null) lock (_pinnedJobs) pinned = _pinnedJobs.Remove(polledJobId);
            if (pinned && meaning == "noConnection")
            {
                _resolver.Invalidate();
                SetKey(r.Body, "hint", ProjectGoneHint);
            }
            Obj change = Interlocked.Exchange(ref _pendingChange, null);
            if (change != null) r.Body.Add("masterChanged", change);
            return r;
        }

        // Master: explicit > cached > nsvci_status > the GUI setting. The setting
        // serves file work while TIA is closed, for this call only (not cached).
        private async Task<ToolResult> FileTool(string tool, Dictionary<string, object> args, string explicitMaster,
            CancellationToken ct, Action<long> onWaiting)
        {
            string master = explicitMaster ?? _resolver.Master;
            if (master == null)
            {
                ToolResult status = await RunStatus(tool, ct, onWaiting).ConfigureAwait(false);
                string meaning = Value(status.Body, "meaning") as string;
                if (meaning == "running") return status;
                master = _resolver.Master ?? SettingsMaster();
                if (master == null)
                {
                    if (meaning == "refused") return status;
                    return ToolResult.Usage(NoMasterMessage, meaning == "noConnection" ? Value(status.Body, "hint") as string : null);
                }
            }
            switch (tool)
            {
                case "nsvci_list_files":
                    return MasterFileTools.List(master, OptString(args, "path"), OptString(args, "glob"));
                case "nsvci_read_file":
                    return MasterFileTools.Read(master, RequiredString(args, "path"));
                default:
                    return MasterFileTools.Write(master, RequiredString(args, "path"), RequiredString(args, "content"),
                        OptString(args, "expectedSha256"));
            }
        }

        private string SettingsMaster()
        {
            string path = _settings?.Invoke()?.MasterRootPath;
            return !string.IsNullOrEmpty(path) && Directory.Exists(path) ? path : null;
        }

        // Only nsvci_status without an explicit master feeds the cache: a one-off
        // master or another tool's output must not redirect later calls.
        private void OnChildFinished(ToolInvocation inv, ChildResult r)
        {
            if (inv == null || inv.Tool != "nsvci_status" || inv.CliArgs.Contains("--master")) return;
            Obj change = _resolver.Observe(r);
            if (change != null) Interlocked.Exchange(ref _pendingChange, change);
        }

        private ToolInvocation Build(string tool, Dictionary<string, object> args, string master)
        {
            AppSettings s = _settings?.Invoke();
            try { return McpToolCatalog.Build(tool, args, master, s != null ? s.McpJobTimeoutMinutes : 0); }
            catch (ArgumentException ex) { throw new ParamException(ex.Message); }
        }

        private Action<long> ProgressReporter(Dictionary<string, object> prms)
        {
            object metaRaw, token;
            var meta = prms.TryGetValue("_meta", out metaRaw) ? metaRaw as Dictionary<string, object> : null;
            if (meta == null || !meta.TryGetValue("progressToken", out token) || token == null) return null;
            return ms =>
            {
                long seconds = ms / 1000;
                Send(new Obj().Add("jsonrpc", "2.0").Add("method", "notifications/progress").Add("params", new Obj()
                    .Add("progressToken", token)
                    .Add("progress", seconds)
                    .Add("message", "still running (" + seconds.ToString(CultureInfo.InvariantCulture) + " s)")));
            };
        }

        // ---- argument helpers ---------------------------------------------

        private static Dictionary<string, object> ArgsOf(Dictionary<string, object> prms)
        {
            object raw;
            if (!prms.TryGetValue("arguments", out raw) || raw == null) return new Dictionary<string, object>();
            var args = raw as Dictionary<string, object>;
            if (args == null) throw new ParamException("Parameter 'arguments' must be an object.");
            return args;
        }

        private static string OptString(Dictionary<string, object> args, string key)
        {
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return null;
            var s = v as string;
            if (s == null) throw new ParamException("Parameter '" + key + "' must be a string.");
            return s.Length == 0 ? null : s;
        }

        private static string RequiredString(Dictionary<string, object> args, string key)
        {
            object v;
            if (args.TryGetValue(key, out v) && v is string s) return s;
            throw new ParamException("Parameter '" + key + "' is required and must be a string.");
        }

        private static TimeSpan PollWait(Dictionary<string, object> args)
        {
            object v;
            if (!args.TryGetValue("waitSeconds", out v) || v == null) return TimeSpan.FromSeconds(30);
            if (!(v is int || v is long || v is decimal || v is double))
                throw new ParamException("Parameter 'waitSeconds' must be a number.");
            double seconds = Math.Max(0, Math.Min(40, Convert.ToDouble(v, CultureInfo.InvariantCulture)));
            return TimeSpan.FromSeconds(seconds);
        }

        private static object Value(Obj body, string key)
        {
            foreach (var kv in body) if (kv.Key == key) return kv.Value;
            return null;
        }

        private static void SetKey(Obj body, string key, object value)
        {
            body.RemoveAll(kv => kv.Key == key);
            body.Add(key, value);
        }

        private static string IdKey(object id)
        {
            return Json.Write(id, false);
        }

        // ---- output -------------------------------------------------------

        private void SendResult(object id, Obj result)
        {
            Send(new Obj().Add("jsonrpc", "2.0").Add("id", id).Add("result", result));
        }

        private void SendError(object id, int code, string message)
        {
            Send(new Obj().Add("jsonrpc", "2.0").Add("id", id).Add("error", new Obj().Add("code", code).Add("message", message)));
        }

        private void Send(Obj msg)
        {
            string line = Json.Write(msg, false) + "\n";
            lock (_writeLock)
            {
                try
                {
                    _output.Write(line);
                    _output.Flush();
                }
                catch (IOException ex) { _stderr.WriteLine("nsvci mcp: cannot write to stdout: " + ex.Message); }
                catch (ObjectDisposedException ex) { _stderr.WriteLine("nsvci mcp: cannot write to stdout: " + ex.Message); }
            }
        }

        // Bad tool name or arguments → JSON-RPC -32602, not a tool result.
        private sealed class ParamException : Exception
        {
            public ParamException(string message) : base(message) { }
        }
    }
}
