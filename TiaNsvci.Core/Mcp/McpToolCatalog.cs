using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TiaNsvci
{
    /// <summary>The tools the AI sees and the mapping of a tool call onto child nsvci.exe arguments.</summary>
    public static class McpToolCatalog
    {
        private static readonly TimeSpan ShortTimeout = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(30);

        private static readonly HashSet<string> ChildTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "nsvci_status", "nsvci_check", "nsvci_compare", "nsvci_where_used",
            "nsvci_import", "nsvci_compile", "nsvci_export"
        };

        public static bool IsChildTool(string name) { return name != null && ChildTools.Contains(name); }

        // ---- mapping ----------------------------------------------------

        public static ToolInvocation Build(string tool, IDictionary<string, object> args, string master, int timeoutOverrideMinutes)
        {
            if (args == null) args = new Dictionary<string, object>();
            if (!IsChildTool(tool)) throw new ArgumentException("Unknown or non-child tool: " + tool);
            var inv = new ToolInvocation { Tool = tool, Kind = JobKind.Read };
            var cli = inv.CliArgs;
            bool hasMaster = !string.IsNullOrEmpty(master);
            if (hasMaster) RejectFlagLike("master", master);
            bool passMaster = hasMaster;
            bool passProjectPlc = true;

            switch (tool)
            {
                case "nsvci_status":
                    cli.Add("status");
                    inv.TouchesTia = true;
                    inv.HardTimeout = ShortTimeout;
                    passMaster = hasMaster && !string.IsNullOrEmpty(OptString(args, "master"));
                    break;
                case "nsvci_check":
                    cli.Add("check");
                    inv.HardTimeout = ShortTimeout;
                    passMaster = false;
                    passProjectPlc = false;
                    break;
                case "nsvci_compare":
                    cli.Add("compare");
                    inv.TouchesTia = true;
                    inv.HardTimeout = LongTimeout;
                    AddOpt(cli, "--scope", OptString(args, "scope"));
                    if (OptBool(args, "all", false)) cli.Add("--all");
                    break;
                case "nsvci_where_used":
                    cli.Add("where-used");
                    string name = OptString(args, "name");
                    if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Parameter 'name' is required.");
                    if (name.StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException("Parameter 'name' must not start with '--'.");
                    cli.Add(name);
                    inv.HardTimeout = ShortTimeout;
                    passProjectPlc = false;
                    break;
                case "nsvci_import":
                    BuildImport(args, master, inv);
                    break;
                case "nsvci_compile":
                    cli.Add("compile");
                    inv.Kind = JobKind.Write;
                    inv.TouchesTia = true;
                    var blocks = OptStringArray(args, "blocks");
                    if (blocks.Count > 0) { cli.Add("--blocks"); cli.Add(string.Join(",", blocks)); }
                    break;
                case "nsvci_export":
                    cli.Add("export");
                    inv.TouchesTia = true;
                    if (OptBool(args, "check", true)) { cli.Add("--check"); inv.HardTimeout = LongTimeout; }
                    else inv.Kind = JobKind.Write;
                    AddOpt(cli, "--scope", OptString(args, "scope"));
                    break;
            }

            if (inv.TouchesTia && passProjectPlc)
            {
                AddOpt(cli, "--project", OptString(args, "project"));
                AddOpt(cli, "--plc", OptString(args, "plc"));
            }
            if (passMaster) { cli.Add("--master"); cli.Add(master); }
            if (inv.Kind == JobKind.Read && inv.HardTimeout.HasValue && timeoutOverrideMinutes > 0)
                inv.HardTimeout = TimeSpan.FromMinutes(timeoutOverrideMinutes);
            inv.Tool = tool;
            return inv;
        }

        private static void BuildImport(IDictionary<string, object> args, string master, ToolInvocation inv)
        {
            var cli = inv.CliArgs;
            cli.Add("import");
            object raw;
            if (!args.TryGetValue("files", out raw) || raw == null) throw new ArgumentException("Parameter 'files' is required.");
            var files = raw as object[];
            if (files == null) throw new ArgumentException("Parameter 'files' must be an array of strings.");
            if (files.Length == 0) throw new ArgumentException("Parameter 'files' must not be empty.");
            if (string.IsNullOrEmpty(master)) throw new ArgumentException("No master folder is configured; cannot resolve 'files'.");
            foreach (object f in files)
            {
                string rel = f as string;
                if (string.IsNullOrWhiteSpace(rel)) throw new ArgumentException("Parameter 'files' must contain non-empty strings.");
                string full, error;
                if (!MasterPathGuard.TryResolve(master, rel, out full, out error))
                    throw new ArgumentException("Parameter 'files': " + rel + ": " + error);
                cli.Add(full);
            }
            string compile = OptString(args, "compile") ?? "blocks";
            if (compile != "plc" && compile != "blocks" && compile != "none")
                throw new ArgumentException("Parameter 'compile' must be plc, blocks or none.");
            cli.Add("--compile");
            cli.Add(compile);
            inv.TouchesTia = true;
            if (OptBool(args, "apply", false)) { cli.Add("--apply"); inv.Kind = JobKind.Write; }
            else inv.HardTimeout = LongTimeout;

            // Audit trail: who/which chat triggered the import. The MCP path is
            // always the AI, so mark the actor; origin/session/transcript are
            // what the model (and the optional SessionStart hook) supply.
            AddOpt(cli, "--origin", OptString(args, "origin"));
            AddOpt(cli, "--session-id", OptString(args, "sessionId"));
            AddOpt(cli, "--transcript", OptString(args, "transcript"));
            cli.Add("--actor");
            cli.Add("ai");
        }

        private static void AddOpt(List<string> cli, string flag, string value)
        {
            if (!string.IsNullOrEmpty(value)) { cli.Add(flag); cli.Add(value); }
        }

        private static string OptString(IDictionary<string, object> args, string key)
        {
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return null;
            var s = v as string;
            if (s == null) throw new ArgumentException("Parameter '" + key + "' must be a string.");
            RejectFlagLike(key, s);
            return s;
        }

        // The CLI parser treats a leading "--" as an option; never let a value look like one.
        private static void RejectFlagLike(string key, string value)
        {
            if (value.TrimStart().StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Parameter '" + key + "' must not start with '--'.");
        }

        private static bool OptBool(IDictionary<string, object> args, string key, bool def)
        {
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            throw new ArgumentException("Parameter '" + key + "' must be a boolean.");
        }

        private static List<string> OptStringArray(IDictionary<string, object> args, string key)
        {
            var result = new List<string>();
            object v;
            if (!args.TryGetValue(key, out v) || v == null) return result;
            var arr = v as object[];
            if (arr == null) throw new ArgumentException("Parameter '" + key + "' must be an array of strings.");
            foreach (object o in arr)
            {
                var s = o as string;
                if (string.IsNullOrWhiteSpace(s)) throw new ArgumentException("Parameter '" + key + "' must contain non-empty strings.");
                RejectFlagLike(key, s);
                result.Add(s.Trim());
            }
            return result;
        }

        // ---- listing ----------------------------------------------------

        public static IReadOnlyList<Obj> ListTools()
        {
            Obj none = Schema();
            Obj tiaCommon(Obj s) { return s.Prop("project", Str("Project name or path hint to pick the open TIA project.")).Prop("plc", Str("PLC name hint.")); }
            // compare/import/compile/export attach only to the project nsvci_status reported, unless both are given.
            Obj pinnedCommon(Obj s)
            {
                return s.Prop("master", Str("Master folder. " + BothOrNeither + "; neither = the master nsvci_status reported."))
                    .Prop("project", Str("Project name or path hint. " + BothOrNeither + "; `project` alone must match the project nsvci_status reported."))
                    .Prop("plc", Str("PLC name hint."));
            }
            Obj masterOverride(Obj s) { return s.Prop("master", Str("Optional master folder; default: the master nsvci_status reported.")); }
            return new List<Obj>
            {
                Tool("nsvci_status", "Shows the connected TIA project, PLC and resolved master folder.",
                    tiaCommon(Schema().Prop("master", Str("Optional master folder override."))), true, false, true),
                Tool("nsvci_check", "Runs the system check: Git, TIA Portal, Openness user group (read only, no TIA project needed).", none, true, false, true),
                Tool("nsvci_compare", "Compares the master folder with the TIA project and lists the differences.",
                    pinnedCommon(Schema().Prop("scope", Str("Comma list of scopes to compare.")).Prop("all", Bool("Include unchanged items."))), true, false, true),
                Tool("nsvci_where_used", "Lists what uses a symbol and what it uses, from the master folder (no TIA needed).",
                    masterOverride(Schema().Prop("name", Str("Symbol name."))).Require("name"), true, false, true),
                Tool("nsvci_import", "Imports master files into the TIA project. apply=false is a dry run – show the plan to the user before apply=true.",
                    pinnedCommon(Schema().Prop("files", new Obj().Add("type", "array").Add("items", new Obj().Add("type", "string"))
                            .Add("description", "Master-relative file paths."))
                        .Prop("apply", Bool("false (default) = dry run, true = write into TIA."))
                        .Prop("compile", new Obj().Add("type", "string").Add("enum", new[] { "plc", "blocks", "none" }).Add("default", "blocks")
                            .Add("description", "What to compile after the import."))
                        .Prop("origin", Str("Short note on who/what triggered this: project + chat topic + what changed (logged for traceability)."))
                        .Prop("sessionId", Str("Optional chat/session id from the SessionStart hook; logged so the import links back to this chat."))
                        .Prop("transcript", Str("Optional chat transcript path from the SessionStart hook; the anchor back to this chat."))
                        .Require("files", "origin")), false, true, false),
                Tool("nsvci_compile", "Compiles the PLC or the given blocks in the TIA project.",
                    pinnedCommon(Schema().Prop("blocks", new Obj().Add("type", "array").Add("items", new Obj().Add("type", "string"))
                        .Add("description", "Block names; all when omitted."))), false, false, true),
                Tool("nsvci_export", "Exports the TIA project into the master folder. check=true (default) only reports what would change.",
                    pinnedCommon(Schema().Prop("check", new Obj().Add("type", "boolean").Add("default", true)
                            .Add("description", "true = report only, false = write master files."))
                        .Prop("scope", Str("Comma list of scopes to export."))), false, true, false),
                Tool("nsvci_list_files", "Lists files in the master folder (max 2000 entries, .git skipped).",
                    masterOverride(Schema().Prop("path", Str("Master-relative folder; the root when omitted."))
                        .Prop("glob", Str("File name pattern, e.g. \"*.scl\"; default \"*\"."))), true, false, true),
                Tool("nsvci_read_file", "Reads a text file from the master folder (max 1 MB) and returns its sha256.",
                    masterOverride(Schema().Prop("path", Str("Master-relative file path."))).Require("path"), true, false, true),
                Tool("nsvci_write_file", "Writes a text file in the master folder; pass sha256 from nsvci_read_file as expectedSha256 to overwrite an existing file.",
                    masterOverride(Schema().Prop("path", Str("Master-relative file path."))).Prop("content", Str("Full new file content."))
                        .Prop("expectedSha256", Str("sha256 from nsvci_read_file; required to overwrite.")).Require("path", "content"), false, true, true),
                Tool("nsvci_job", "Fetches the state or result of a long running job and waits up to waitSeconds for it.",
                    Schema().Prop("jobId", Str("Job id returned by a tool call."))
                        .Prop("waitSeconds", new Obj().Add("type", "integer").Add("minimum", 0).Add("maximum", 40).Add("default", 30)
                            .Add("description", "Seconds to wait for completion (0-40)."))
                        .Require("jobId"), true, false, true),
                Tool("nsvci_job_cancel", "Cancels a running read job. Write jobs are never killed.",
                    Schema().Prop("jobId", Str("Job id to cancel.")).Require("jobId"), false, false, true)
            };
        }

        private const string BothOrNeither = "pass both `master` and `project`, or neither";

        private static Obj Str(string description) { return new Obj().Add("type", "string").Add("description", description); }
        private static Obj Bool(string description) { return new Obj().Add("type", "boolean").Add("description", description); }

        private static Obj Tool(string name, string description, Obj schema, bool readOnly, bool destructive, bool idempotent)
        {
            return new Obj().Add("name", name).Add("description", description).Add("inputSchema", schema.Done())
                .Add("annotations", new Obj().Add("readOnlyHint", readOnly).Add("destructiveHint", destructive)
                    .Add("idempotentHint", idempotent).Add("openWorldHint", false));
        }

        private static Obj Schema() { return new Obj().Add("type", "object"); }

        private static Obj Prop(this Obj schema, string name, Obj def)
        {
            Obj props = schema.Where(p => p.Key == "properties").Select(p => (Obj)p.Value).FirstOrDefault();
            if (props == null) { props = new Obj(); schema.Add("properties", props); }
            props.Add(name, def);
            return schema;
        }

        private static Obj Require(this Obj schema, params string[] names) { return schema.Add("required", names); }

        private static Obj Done(this Obj schema)
        {
            if (!schema.Any(p => p.Key == "properties")) schema.Add("properties", new Obj());
            return schema.Add("additionalProperties", false);
        }
    }
}
