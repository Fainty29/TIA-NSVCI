using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    public class MasterFileToolsTests : IDisposable
    {
        private readonly string _master;

        public MasterFileToolsTests()
        {
            _master = Path.Combine(Path.GetTempPath(), "nsvci_mft_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_master);
        }

        public void Dispose()
        {
            try { Directory.Delete(_master, true); } catch (IOException) { }
        }

        private static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };

        private string PutFile(string name, string text, bool bom)
        {
            string full = Path.Combine(_master, name);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            var bytes = new UTF8Encoding(false).GetBytes(text);
            File.WriteAllBytes(full, bom ? Bom.Concat(bytes).ToArray() : bytes);
            return full;
        }

        private static Obj Output(ToolResult r)
        {
            return (Obj)r.Body.First(p => p.Key == "output").Value;
        }

        private static object Get(Obj o, string key)
        {
            return o.First(p => p.Key == key).Value;
        }

        [Fact]
        public void Read_returns_sha_and_content()
        {
            PutFile("a.scl", "ä°", true);
            var r = MasterFileTools.Read(_master, "a.scl");
            Assert.False(r.IsError);
            var o = Output(r);
            Assert.Equal("ä°", Get(o, "content"));
            Assert.Equal("utf-8-bom", Get(o, "encoding"));
            Assert.Equal("a.scl", Get(o, "path"));
            Assert.Equal(64, ((string)Get(o, "sha256")).Length);
        }

        [Fact]
        public void Write_new_file_creates_folders_and_needs_no_hash()
        {
            var r = MasterFileTools.Write(_master, "PLC/Blocks/N.scl", "a\nb", null);
            Assert.False(r.IsError);
            Assert.Equal(true, Get(Output(r), "created"));
            var bytes = File.ReadAllBytes(Path.Combine(_master, "PLC", "Blocks", "N.scl"));
            Assert.Equal(Bom.Concat(Encoding.UTF8.GetBytes("a\r\nb")).ToArray(), bytes);
        }

        [Fact]
        public void Write_existing_without_hash_is_refused()
        {
            string f = PutFile("a.scl", "x", false);
            var r = MasterFileTools.Write(_master, "a.scl", "y", null);
            Assert.Equal(2, (int)Get(r.Body, "exitCode"));
            Assert.Equal("x", File.ReadAllText(f));
        }

        [Fact]
        public void Write_existing_with_wrong_hash_is_refused()
        {
            string f = PutFile("a.scl", "x", false);
            var r = MasterFileTools.Write(_master, "a.scl", "y", new string('0', 64));
            Assert.Equal(2, (int)Get(r.Body, "exitCode"));
            Assert.Equal("x", File.ReadAllText(f));
        }

        [Fact]
        public void Write_existing_keeps_bom_and_lf()
        {
            string f = PutFile("a.scl", "x\ny\n", false);
            string sha = (string)Get(Output(MasterFileTools.Read(_master, "a.scl")), "sha256");
            var r = MasterFileTools.Write(_master, "a.scl", "p\r\nq", sha);
            Assert.False(r.IsError);
            Assert.Equal(false, Get(Output(r), "created"));
            Assert.Equal(Encoding.UTF8.GetBytes("p\nq"), File.ReadAllBytes(f));

            string f2 = PutFile("b.scl", "x\r\ny", true);
            string sha2 = (string)Get(Output(MasterFileTools.Read(_master, "b.scl")), "sha256");
            MasterFileTools.Write(_master, "b.scl", "p\nq", sha2);
            Assert.Equal(Bom.Concat(Encoding.UTF8.GetBytes("p\r\nq")).ToArray(), File.ReadAllBytes(f2));
        }

        [Fact]
        public void Write_roundtrip_bytes_exact()
        {
            string f = PutFile("ä ß.scl", "// 注释 ä ß °\r\nx := 1;\r\n", true);
            byte[] before = File.ReadAllBytes(f);
            var o = Output(MasterFileTools.Read(_master, "ä ß.scl"));
            var r = MasterFileTools.Write(_master, "ä ß.scl", (string)Get(o, "content"), (string)Get(o, "sha256"));
            Assert.False(r.IsError);
            Assert.Equal(before, File.ReadAllBytes(f));
        }

        [Fact]
        public void Read_over_1MB_is_error()
        {
            PutFile("big.scl", new string('a', 1024 * 1024 + 1), false);
            Assert.True(MasterFileTools.Read(_master, "big.scl").IsError);
        }

        [Fact]
        public void List_skips_git_and_caps_at_2000()
        {
            for (int i = 0; i < 2001; i++) File.WriteAllText(Path.Combine(_master, "f" + i + ".scl"), "");
            Directory.CreateDirectory(Path.Combine(_master, ".git"));
            File.WriteAllText(Path.Combine(_master, ".git", "x.scl"), "");
            var o = Output(MasterFileTools.List(_master, null, "*.scl"));
            Assert.Equal(true, Get(o, "truncated"));
            var files = ((System.Collections.IEnumerable)Get(o, "files")).Cast<string>().ToList();
            Assert.Equal(2000, files.Count);
            Assert.DoesNotContain(files, p => p.Contains(".git"));
        }

        [Fact]
        public void List_subfolder_uses_backslashes_and_missing_is_usage()
        {
            PutFile("PLC\\B\\a.scl", "", false);
            var o = Output(MasterFileTools.List(_master, "PLC", null));
            var files = ((System.Collections.IEnumerable)Get(o, "files")).Cast<string>().ToList();
            Assert.Equal(new[] { "PLC\\B\\a.scl" }, files);
            Assert.Equal(4, (int)Get(MasterFileTools.List(_master, "nope", null).Body, "exitCode"));
        }

        [Fact]
        public void Write_to_readonly_file_is_error_and_file_unchanged()
        {
            string f = PutFile("ro.scl", "x", false);
            string sha = (string)Get(Output(MasterFileTools.Read(_master, "ro.scl")), "sha256");
            File.SetAttributes(f, FileAttributes.ReadOnly);
            try
            {
                var r = MasterFileTools.Write(_master, "ro.scl", "y", sha);
                Assert.True(r.IsError);
                Assert.Equal("x", File.ReadAllText(f));
                Assert.Single(Directory.GetFiles(_master));
            }
            finally { File.SetAttributes(f, FileAttributes.Normal); }
        }

        [Fact]
        public void Write_outside_master_is_usage_error()
        {
            var r = MasterFileTools.Write(_master, "..\\x", "y", null);
            Assert.Equal(4, (int)Get(r.Body, "exitCode"));
        }
    }
}
