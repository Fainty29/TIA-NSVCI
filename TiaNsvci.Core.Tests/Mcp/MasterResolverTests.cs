using System.Linq;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class MasterResolverTests
    {
        private static ChildResult Out(string stdout, int exit = 0)
        {
            return new ChildResult { ExitCode = exit, Stdout = stdout, Stderr = "" };
        }

        private static string Get(Obj o, string key)
        {
            return (string)o.First(kv => kv.Key == key).Value;
        }

        [Fact]
        public void Explicit_master_wins_and_is_not_cached()
        {
            var r = new MasterResolver();
            Assert.Equal(@"C:\x", r.Resolve(@"C:\x"));
            Assert.Null(r.Master);
            Assert.Null(r.Resolve(null));
            Assert.Null(r.Resolve(""));
        }

        [Fact]
        public void Status_output_fills_cache()
        {
            var r = new MasterResolver();
            Assert.Null(r.Observe(Out("{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}")));
            Assert.Equal(@"C:\m", r.Master);
            Assert.Equal(@"C:\p\a.ap20", r.ProjectFile);
            Assert.Equal(@"C:\m", r.Resolve(null));
            Assert.Equal(@"C:\other", r.Resolve(@"C:\other"));
        }

        [Fact]
        public void Snapshot_returns_master_and_project_together()
        {
            var r = new MasterResolver();
            string master, project;
            r.Snapshot(out master, out project);
            Assert.Null(master);
            Assert.Null(project);

            r.Observe(Out("{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            r.Snapshot(out master, out project);
            Assert.Equal(@"C:\m", master);
            Assert.Equal(@"C:\p\a.ap20", project);

            r.Invalidate();
            r.Snapshot(out master, out project);
            Assert.Null(master);
            Assert.Null(project);
        }

        [Fact]
        public void Project_switch_reports_masterChanged()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            Obj c = r.Observe(Out("{\"master\":\"C:\\\\m2\",\"projectFile\":\"C:\\\\p\\\\b.ap20\"}"));
            Assert.NotNull(c);
            Assert.Equal("project", Get(c, "kind"));
            Assert.Equal(@"C:\p\a.ap20", Get(c, "from"));
            Assert.Equal(@"C:\p\b.ap20", Get(c, "to"));
            Assert.Equal(@"C:\m2", Get(c, "master"));
            Assert.Equal(@"C:\m2", r.Master);
        }

        [Fact]
        public void Master_change_within_same_project_reports_master_kind()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            Obj c = r.Observe(Out("{\"master\":\"C:\\\\m2\"}"));
            Assert.Equal("master", Get(c, "kind"));
            Assert.Equal(@"C:\m", Get(c, "from"));
            Assert.Equal(@"C:\m2", Get(c, "to"));
        }

        [Fact]
        public void Switch_to_project_without_master_clears_master()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            Obj c = r.Observe(Out("{\"master\":null,\"projectFile\":\"C:\\\\p\\\\b.ap20\"}"));
            Assert.Equal("project", Get(c, "kind"));
            Assert.Null(Get(c, "master"));
            Assert.Null(r.Master);
            Assert.Null(r.Resolve(null));
            Assert.Equal(@"C:\p\b.ap20", r.ProjectFile);
        }

        [Fact]
        public void Same_project_reports_nothing()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\\\\\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            Assert.Null(r.Observe(Out("{\"master\":\"c:\\\\M\",\"projectFile\":\"C:\\\\P\\\\A.ap20\"}")));
            Assert.Null(r.Observe(Out("{\"master\":\"C:\\\\m\"}", 1)));
        }

        [Fact]
        public void Null_master_does_not_clear_cache()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            Assert.Null(r.Observe(Out("{\"master\":null,\"projectFile\":\"C:\\\\p\\\\a.ap20\"}")));
            Assert.Null(r.Observe(Out("{\"master\":\"\"}")));
            Assert.Equal(@"C:\m", r.Master);
        }

        [Fact]
        public void Garbage_and_failed_outputs_are_ignored()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\"}"));
            Assert.Null(r.Observe(Out("not json")));
            Assert.Null(r.Observe(Out(null)));
            Assert.Null(r.Observe(Out("[1,2]")));
            Assert.Null(r.Observe(Out("{\"master\":\"C:\\\\z\"}", 3)));
            Assert.Null(r.Observe(Out("{\"master\":\"C:\\\\z\"}", 2)));
            Assert.Null(r.Observe(new ChildResult { ExitCode = 0, Stdout = "{\"master\":\"C:\\\\z\"}", Killed = true }));
            Assert.Null(r.Observe(null));
            Assert.Equal(@"C:\m", r.Master);
        }

        [Fact]
        public void New_project_while_only_master_cached_is_a_switch()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\"}"));
            Obj c = r.Observe(Out("{\"master\":null,\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            Assert.NotNull(c);
            Assert.Equal("project", Get(c, "kind"));
            Assert.Null(Get(c, "from"));
            Assert.Null(r.Master);
            Assert.Equal(@"C:\p\a.ap20", r.ProjectFile);
        }

        [Fact]
        public void Invalidate_clears_master_and_project()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\",\"projectFile\":\"C:\\\\p\\\\a.ap20\"}"));
            r.Invalidate();
            Assert.Null(r.Master);
            Assert.Null(r.ProjectFile);
            Assert.Null(r.Resolve(null));
        }

        [Fact]
        public void Timed_out_result_is_ignored()
        {
            var r = new MasterResolver();
            Assert.Null(r.Observe(new ChildResult { ExitCode = 0, Stdout = "{\"master\":\"C:\\\\z\"}", TimedOut = true }));
            Assert.Null(r.Master);
        }

        [Fact]
        public void Forward_slashes_compare_equal()
        {
            var r = new MasterResolver();
            r.Observe(Out("{\"master\":\"C:\\\\m\\\\x\"}"));
            Assert.Null(r.Observe(Out("{\"master\":\"C:/m/x/\"}")));
        }
    }
}
