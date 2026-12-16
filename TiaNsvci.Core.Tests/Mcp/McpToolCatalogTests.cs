using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class McpToolCatalogTests
    {
        private const string Master = @"C:\m";

        private static Dictionary<string, object> A(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        private static object[] Arr(params object[] items) { return items; }

        [Fact]
        public void Import_defaults_to_dry_run_and_blocks()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_import", A("files", Arr(@"PLC\A.scl")), Master, 0);
            Assert.Equal(new[] { "import", @"C:\m\PLC\A.scl", "--compile", "blocks", "--actor", "ai", "--master", Master }, t.CliArgs.ToArray());
            Assert.Equal(JobKind.Read, t.Kind);
            Assert.True(t.TouchesTia);
            Assert.Equal(TimeSpan.FromMinutes(30), t.HardTimeout);
        }

        [Fact]
        public void Import_apply_is_write_without_timeout()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_import",
                A("files", Arr(@"PLC\A.scl"), "apply", true, "compile", "plc", "project", "P", "plc", "PLC_1"), Master, 0);
            Assert.Equal(new[] { "import", @"C:\m\PLC\A.scl", "--compile", "plc", "--apply", "--actor", "ai", "--project", "P", "--plc", "PLC_1", "--master", Master },
                t.CliArgs.ToArray());
            Assert.Equal(JobKind.Write, t.Kind);
            Assert.Null(t.HardTimeout);
        }

        [Fact]
        public void Import_maps_origin_session_transcript_and_marks_actor_ai()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_import",
                A("files", Arr(@"PLC\A.scl"), "origin", "Chat X", "sessionId", "s1", "transcript", "t.jsonl"), Master, 0);
            Assert.Equal(new[] { "import", @"C:\m\PLC\A.scl", "--compile", "blocks",
                "--origin", "Chat X", "--session-id", "s1", "--transcript", "t.jsonl", "--actor", "ai", "--master", Master },
                t.CliArgs.ToArray());
        }

        [Fact]
        public void Import_without_session_or_transcript_omits_those_flags()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_import", A("files", Arr(@"PLC\A.scl"), "origin", "x"), Master, 0);
            Assert.DoesNotContain("--session-id", t.CliArgs);
            Assert.DoesNotContain("--transcript", t.CliArgs);
            Assert.Contains("--actor", t.CliArgs);
        }

        [Fact]
        public void Import_schema_requires_files_and_origin_and_offers_session_transcript()
        {
            var tools = McpToolCatalog.ListTools();
            Obj import = tools.First(x => (string)x.First(p => p.Key == "name").Value == "nsvci_import");
            Obj schema = (Obj)import.First(p => p.Key == "inputSchema").Value;
            Obj props = (Obj)schema.First(p => p.Key == "properties").Value;
            var required = ((System.Collections.IEnumerable)schema.First(p => p.Key == "required").Value)
                .Cast<string>().ToArray();
            Assert.Contains("files", required);
            Assert.Contains("origin", required);
            Assert.Contains(props, p => p.Key == "origin");
            Assert.Contains(props, p => p.Key == "sessionId");
            Assert.Contains(props, p => p.Key == "transcript");
        }

        [Fact]
        public void Instructions_tell_the_model_to_set_origin()
        {
            Assert.Contains("origin", McpInstructions.Text);
            Assert.Contains("sessionId", McpInstructions.Text);
        }

        [Fact]
        public void Export_defaults_to_check()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_export", A("scope", "a,b"), Master, 0);
            Assert.Equal(new[] { "export", "--check", "--scope", "a,b", "--master", Master }, t.CliArgs.ToArray());
            Assert.Equal(JobKind.Read, t.Kind);
            Assert.Equal(TimeSpan.FromMinutes(30), t.HardTimeout);
        }

        [Fact]
        public void Export_check_false_is_write()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_export", A("check", false), Master, 0);
            Assert.DoesNotContain("--check", t.CliArgs);
            Assert.Equal(JobKind.Write, t.Kind);
            Assert.Null(t.HardTimeout);
        }

        [Fact]
        public void Compile_blocks_joined_with_comma()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_compile", A("blocks", Arr("FB_A", "FC_B")), Master, 0);
            Assert.Equal(new[] { "compile", "--blocks", "FB_A,FC_B", "--master", Master }, t.CliArgs.ToArray());
            Assert.Equal(JobKind.Write, t.Kind);
            Assert.Null(t.HardTimeout);
        }

        [Fact]
        public void Status_gets_master_only_when_the_call_passes_one()
        {
            Assert.Equal(new[] { "status", "--project", "P" },
                McpToolCatalog.Build("nsvci_status", A("project", "P"), Master, 0).CliArgs.ToArray());
            Assert.Equal(new[] { "status", "--master", Master },
                McpToolCatalog.Build("nsvci_status", A("master", @"C:\x"), Master, 0).CliArgs.ToArray());
        }

        [Fact]
        public void Check_and_where_used_get_no_project_or_plc()
        {
            Assert.Equal(new[] { "check" },
                McpToolCatalog.Build("nsvci_check", A("project", "P", "plc", "X"), Master, 0).CliArgs.ToArray());
            ToolInvocation w = McpToolCatalog.Build("nsvci_where_used", A("name", "FB_A", "project", "P"), Master, 0);
            Assert.Equal(new[] { "where-used", "FB_A", "--master", Master }, w.CliArgs.ToArray());
            Assert.False(w.TouchesTia);
        }

        [Fact]
        public void Compare_maps_scope_and_all()
        {
            ToolInvocation t = McpToolCatalog.Build("nsvci_compare", A("scope", "x", "all", true), null, 0);
            Assert.Equal(new[] { "compare", "--scope", "x", "--all" }, t.CliArgs.ToArray());
            Assert.Equal(TimeSpan.FromMinutes(30), t.HardTimeout);
        }

        private static Dictionary<string, object> ValidArgs(string tool)
        {
            switch (tool)
            {
                case "nsvci_where_used": return A("name", "FB_A");
                case "nsvci_import": return A("files", Arr(@"PLC\A.scl"));
                default: return A();
            }
        }

        [Theory]
        [InlineData("nsvci_status")]
        [InlineData("nsvci_check")]
        [InlineData("nsvci_compare")]
        [InlineData("nsvci_where_used")]
        [InlineData("nsvci_import")]
        [InlineData("nsvci_compile")]
        [InlineData("nsvci_export")]
        public void Force_origin_arguments_are_ignored(string tool)
        {
            var args = ValidArgs(tool);
            args["force-origin"] = true;
            args["forceOrigin"] = true;
            args["force_origin"] = true;
            ToolInvocation t = McpToolCatalog.Build(tool, args, Master, 0);
            Assert.DoesNotContain("--force-origin", t.CliArgs);
            Assert.Equal(McpToolCatalog.Build(tool, ValidArgs(tool), Master, 0).CliArgs, t.CliArgs);
        }

        [Theory]
        [InlineData("nsvci_status", "project")]
        [InlineData("nsvci_status", "plc")]
        [InlineData("nsvci_status", "master")]
        [InlineData("nsvci_compare", "scope")]
        [InlineData("nsvci_compare", "project")]
        [InlineData("nsvci_export", "scope")]
        [InlineData("nsvci_export", "plc")]
        [InlineData("nsvci_import", "project")]
        [InlineData("nsvci_import", "compile")]
        [InlineData("nsvci_compile", "project")]
        [InlineData("nsvci_compile", "blocks")]
        [InlineData("nsvci_where_used", "name")]
        public void Flag_like_values_throw(string tool, string key)
        {
            var args = ValidArgs(tool);
            args[key] = key == "blocks" ? (object)Arr("FB_A", "--force-origin") : "--force-origin";
            Assert.Throws<ArgumentException>(() => McpToolCatalog.Build(tool, args, Master, 0));
        }

        [Fact]
        public void Flag_like_master_throws()
        {
            Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_compare", A(), "--force-origin", 0));
        }

        [Fact]
        public void Schemas_offer_master_and_glob()
        {
            var tools = McpToolCatalog.ListTools();
            Func<string, Obj> schema = n => (Obj)tools.First(x => (string)x.First(p => p.Key == "name").Value == n)
                .First(p => p.Key == "inputSchema").Value;
            Func<string, Obj> props = n => (Obj)schema(n).First(p => p.Key == "properties").Value;
            Func<string, string, string> desc = (n, prop) => (string)((Obj)props(n).First(p => p.Key == prop).Value)
                .First(p => p.Key == "description").Value;
            foreach (string n in new[] { "nsvci_compare", "nsvci_import", "nsvci_compile", "nsvci_export", "nsvci_where_used",
                "nsvci_list_files", "nsvci_read_file", "nsvci_write_file" })
            {
                Assert.Contains(props(n), p => p.Key == "master");
                Assert.False((bool)schema(n).First(p => p.Key == "additionalProperties").Value);
            }
            Assert.Contains(props("nsvci_list_files"), p => p.Key == "glob");
            foreach (string n in new[] { "nsvci_compare", "nsvci_import", "nsvci_compile", "nsvci_export" })
            {
                Assert.Contains("pass both `master` and `project`, or neither", desc(n, "master"));
                Assert.Contains("pass both `master` and `project`, or neither", desc(n, "project"));
            }
            string check = (string)tools.First(x => (string)x.First(p => p.Key == "name").Value == "nsvci_check")
                .First(p => p.Key == "description").Value;
            Assert.Contains("system check", check);
        }

        [Fact]
        public void Import_file_outside_master_throws()
        {
            Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_import", A("files", Arr(@"..\x.scl")), Master, 0));
        }

        [Fact]
        public void Import_without_master_throws()
        {
            Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_import", A("files", Arr("A.scl")), null, 0));
        }

        [Fact]
        public void Wrong_types_throw_naming_the_parameter()
        {
            var ex = Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_import", A("files", "A.scl"), Master, 0));
            Assert.Contains("files", ex.Message);
            ex = Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_import", A("files", Arr("A.scl"), "apply", "yes"), Master, 0));
            Assert.Contains("apply", ex.Message);
            ex = Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_import", A("files", Arr("A.scl"), "compile", "all"), Master, 0));
            Assert.Contains("compile", ex.Message);
            Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_compile", A("blocks", "FB_A"), Master, 0));
        }

        [Fact]
        public void In_server_and_unknown_tools_throw_from_Build()
        {
            Assert.False(McpToolCatalog.IsChildTool("nsvci_read_file"));
            Assert.True(McpToolCatalog.IsChildTool("nsvci_compare"));
            Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nsvci_read_file", A(), Master, 0));
            Assert.Throws<ArgumentException>(() => McpToolCatalog.Build("nope", A(), Master, 0));
        }

        [Fact]
        public void Timeout_override_applies_to_read_only()
        {
            Assert.Equal(TimeSpan.FromMinutes(45), McpToolCatalog.Build("nsvci_compare", A(), Master, 45).HardTimeout);
            Assert.Equal(TimeSpan.FromMinutes(45), McpToolCatalog.Build("nsvci_status", A(), Master, 45).HardTimeout);
            Assert.Null(McpToolCatalog.Build("nsvci_compile", A(), Master, 45).HardTimeout);
            Assert.Null(McpToolCatalog.Build("nsvci_export", A("check", false), Master, 45).HardTimeout);
        }

        [Fact]
        public void ListTools_names_and_annotations()
        {
            var tools = McpToolCatalog.ListTools();
            string[] names = tools.Select(t => (string)t.First(p => p.Key == "name").Value).ToArray();
            Assert.Equal(new[] { "nsvci_status", "nsvci_check", "nsvci_compare", "nsvci_where_used", "nsvci_import", "nsvci_compile",
                "nsvci_export", "nsvci_list_files", "nsvci_read_file", "nsvci_write_file", "nsvci_job", "nsvci_job_cancel" }, names);
            Func<string, string, bool> hint = (n, h) =>
            {
                Obj t = tools.First(x => (string)x.First(p => p.Key == "name").Value == n);
                Obj ann = (Obj)t.First(p => p.Key == "annotations").Value;
                return (bool)ann.First(p => p.Key == h).Value;
            };
            foreach (string n in new[] { "nsvci_write_file", "nsvci_import", "nsvci_export" }) Assert.True(hint(n, "destructiveHint"));
            foreach (string n in new[] { "nsvci_status", "nsvci_check", "nsvci_compare", "nsvci_where_used", "nsvci_list_files", "nsvci_read_file", "nsvci_job" })
                Assert.True(hint(n, "readOnlyHint"));
            foreach (string n in names) Assert.False(hint(n, "openWorldHint"));
            string json = Json.Write(new Obj().Add("tools", tools), false);
            Assert.Contains("apply=false is a dry run \u2013 show the plan to the user before apply=true", json.Replace("\\u2013", "\u2013"));
            Assert.Contains("pass sha256 from nsvci_read_file as expectedSha256", json);
        }
    }
}
