using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaNsvci
{
    // One logged import into TIA. Serialised as a single JSONL line.
    public class ImportAuditEntry
    {
        public DateTimeOffset Ts { get; set; }
        public string Actor { get; set; }          // "ai" | "operator"
        public string ActorName { get; set; }      // "claude-code" | Windows user
        public string Origin { get; set; }         // free text set by the AI / "Bediener (GUI)"
        public string SessionId { get; set; }      // only AI with the hook
        public string Transcript { get; set; }     // only AI with the hook
        public string Project { get; set; }
        public string Plc { get; set; }
        public string MasterCommit { get; set; }   // short HEAD hash, "" when no repo/commit
        public bool MasterDirty { get; set; }      // working tree had changes outside .nsvci/
        public IList<string> Files { get; set; }   // master-relative paths (attempted)
        public int Failed { get; set; }            // how many of Files failed to import
        public string Compile { get; set; }        // "plc" | "blocks" | "none"
        public bool? CompileOk { get; set; }       // omitted when Compile == "none"
        public string ToolVersion { get; set; }
    }

    // Persistent, append-only audit trail of every real import into TIA.
    // Lives at <masterRoot>\.nsvci\import-log.jsonl (the real master git repo),
    // one JSON line per import. The only place that writes the log; both the
    // CLI/MCP path and the GUI call Append. Best effort: a logging failure is
    // noted but never breaks a successful import.
    public static class ImportAuditLog
    {
        private const string Folder = ".nsvci";
        private const string FileName = "import-log.jsonl";
        private static readonly object _gate = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string PathFor(string masterRoot)
        {
            return Path.Combine(masterRoot, Folder, FileName);
        }

        public static void Append(string masterRoot, ImportAuditEntry entry)
        {
            try
            {
                string line = Json.Write(ToObj(entry), false);
                string dir = Path.Combine(masterRoot, Folder);
                lock (_gate)
                {
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, FileName), line + "\n", Utf8NoBom);
                }
            }
            catch (Exception ex)
            {
                ActionLog.AddLine("import-log: " + ex.Message);
            }
        }

        public static IReadOnlyList<ImportAuditEntry> Read(string masterRoot)
        {
            string path = PathFor(masterRoot);
            var list = new List<ImportAuditEntry>();
            if (!File.Exists(path)) return list;

            string[] lines;
            try { lines = File.ReadAllLines(path); }
            catch (Exception ex) { ActionLog.AddLine("import-log: " + ex.Message); return list; }

            foreach (string raw in lines)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                ImportAuditEntry entry = TryParse(raw);
                if (entry != null) list.Add(entry);
            }
            list.Reverse();   // newest (last appended) first
            return list;
        }

        // Fills MasterCommit / MasterDirty from the master's git state. A log
        // change under .nsvci/ never counts as dirty, so the file stays
        // commitable without faking the dirty signal. Never throws.
        public static void FillGitState(string masterRoot, ImportAuditEntry entry)
        {
            entry.MasterCommit = "";
            entry.MasterDirty = false;
            try
            {
                var git = new GitService(masterRoot);
                if (!git.IsRepository()) return;
                entry.MasterCommit = git.GetCurrentCommitShortHash();
                entry.MasterDirty = HasNonNsvciChange(git.GetStatus());
            }
            catch (Exception ex)
            {
                ActionLog.AddLine("import-log git: " + ex.Message);
            }
        }

        // "ai" -> ("ai","claude-code"); anything else -> ("operator", Windows user).
        public static string ResolveActor(string actorArg, out string actorName)
        {
            if (string.Equals(actorArg, "ai", StringComparison.OrdinalIgnoreCase))
            {
                actorName = "claude-code";
                return "ai";
            }
            actorName = Environment.UserName;
            return "operator";
        }

        // ---- helpers ------------------------------------------------------

        private static Obj ToObj(ImportAuditEntry e)
        {
            var o = new Obj()
                .Add("ts", e.Ts.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture))
                .Add("actor", e.Actor)
                .Add("actorName", e.ActorName)
                .Add("origin", e.Origin ?? "");
            if (!string.IsNullOrEmpty(e.SessionId)) o.Add("sessionId", e.SessionId);
            if (!string.IsNullOrEmpty(e.Transcript)) o.Add("transcript", e.Transcript);
            o.Add("project", e.Project ?? "").Add("plc", e.Plc ?? "");
            if (!string.IsNullOrEmpty(e.MasterCommit)) o.Add("masterCommit", e.MasterCommit);
            o.Add("masterDirty", e.MasterDirty);
            o.Add("files", (e.Files ?? new List<string>()).ToList());
            if (e.Failed > 0) o.Add("failed", e.Failed);
            o.Add("compile", e.Compile);
            if (e.Compile != "none" && e.CompileOk.HasValue) o.Add("compileOk", e.CompileOk.Value);
            o.Add("toolVersion", e.ToolVersion);
            return o;
        }

        private static ImportAuditEntry TryParse(string line)
        {
            try
            {
                var d = JsonRead.Parse(line) as Dictionary<string, object>;
                if (d == null) return null;
                var e = new ImportAuditEntry
                {
                    Actor = Str(d, "actor"),
                    ActorName = Str(d, "actorName"),
                    Origin = Str(d, "origin"),
                    SessionId = Str(d, "sessionId"),
                    Transcript = Str(d, "transcript"),
                    Project = Str(d, "project"),
                    Plc = Str(d, "plc"),
                    MasterCommit = Str(d, "masterCommit"),
                    MasterDirty = d.TryGetValue("masterDirty", out var md) && md is bool mb && mb,
                    Compile = Str(d, "compile"),
                    ToolVersion = Str(d, "toolVersion"),
                    Files = (d.TryGetValue("files", out var f) && f is object[] arr)
                        ? arr.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToList()
                        : new List<string>()
                };
                if (d.TryGetValue("failed", out var ff) && ff is int fi) e.Failed = fi;
                if (d.TryGetValue("compileOk", out var co) && co is bool cb) e.CompileOk = cb;
                if (d.TryGetValue("ts", out var ts) && ts is string tss
                    && DateTimeOffset.TryParse(tss, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var parsed))
                    e.Ts = parsed;
                return e;
            }
            catch
            {
                return null;
            }
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            return d.TryGetValue(key, out var v) && v != null ? v.ToString() : null;
        }

        private static bool HasNonNsvciChange(string shortStatus)
        {
            if (string.IsNullOrEmpty(shortStatus)) return false;
            foreach (string rawLine in shortStatus.Replace("\r\n", "\n").Split('\n'))
            {
                string line = rawLine.TrimEnd();
                if (line.Length < 3) continue;
                // git status --short: "XY <path>"; a rename is "XY old -> new".
                string path = line.Substring(3).Trim().Trim('"');
                int arrow = path.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow >= 0) path = path.Substring(arrow + 4).Trim().Trim('"');
                path = path.Replace('\\', '/');
                if (!path.StartsWith(Folder + "/", StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }
}
