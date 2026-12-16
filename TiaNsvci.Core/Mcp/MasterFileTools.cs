using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TiaNsvci
{
    /// <summary>
    /// File access for the MCP server inside the master folder: list, read, write. Overwriting needs the
    /// sha256 of the bytes the caller read, so a hand edit the AI has not seen is never clobbered.
    /// </summary>
    public static class MasterFileTools
    {
        private const int MaxReadBytes = 1024 * 1024;
        private const int MaxListEntries = 2000;
        private static readonly byte[] Bom = { 0xEF, 0xBB, 0xBF };
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static ToolResult List(string master, string subfolder, string glob)
        {
            if (string.IsNullOrWhiteSpace(master)) return ToolResult.Usage("No master folder configured.", null);
            string root = Path.GetFullPath(master).TrimEnd('\\', '/') + "\\";
            string start = root;
            if (!string.IsNullOrWhiteSpace(subfolder) && subfolder.Trim() != ".")
            {
                if (!MasterPathGuard.TryResolve(master, subfolder, out start, out string error))
                    return ToolResult.Usage(error, null);
                start = start.TrimEnd('\\') + "\\";
            }
            if (!Directory.Exists(start)) return ToolResult.Usage("Folder not found: " + subfolder, null);
            if (string.IsNullOrWhiteSpace(glob)) glob = "*";

            var files = new List<string>();
            try { Collect(start, glob, files); }
            catch (ArgumentException ex) { return ToolResult.Usage("Invalid glob: " + ex.Message, null); }
            catch (Exception ex) when (IsIo(ex)) { return ToolResult.Errors("Cannot list files: " + ex.Message); }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            bool truncated = files.Count > MaxListEntries;
            var rel = files.Take(MaxListEntries).Select(f => f.Substring(root.Length)).ToList();
            return ToolResult.Ok(new Obj().Add("files", rel).Add("truncated", truncated));
        }

        private static void Collect(string dir, string glob, List<string> files)
        {
            files.AddRange(Directory.EnumerateFiles(dir, glob));
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                if (string.Equals(Path.GetFileName(sub), ".git", StringComparison.OrdinalIgnoreCase)) continue;
                Collect(sub, glob, files);
            }
        }

        public static ToolResult Read(string master, string path)
        {
            if (!MasterPathGuard.TryResolve(master, path, out string full, out string error))
                return ToolResult.Usage(error, null);
            if (!File.Exists(full)) return ToolResult.Errors("File not found: " + path);
            byte[] bytes;
            try
            {
                if (new FileInfo(full).Length > MaxReadBytes) return ToolResult.Errors("File is larger than 1 MB: " + path);
                bytes = File.ReadAllBytes(full);
            }
            catch (Exception ex) when (IsIo(ex)) { return ToolResult.Errors("Cannot read file: " + ex.Message); }
            bool bom = HasBom(bytes);
            string content;
            try { content = StrictUtf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
            catch (ArgumentException) { return ToolResult.Errors("File is not valid UTF-8: " + path); }
            return ToolResult.Ok(new Obj()
                .Add("path", Relative(master, full))
                .Add("content", content)
                .Add("sha256", Sha(bytes))
                .Add("encoding", bom ? "utf-8-bom" : "utf-8"));
        }

        public static ToolResult Write(string master, string path, string content, string expectedSha256)
        {
            if (!MasterPathGuard.TryResolve(master, path, out string full, out string error))
                return ToolResult.Usage(error, null);
            content = content ?? string.Empty;
            bool exists = File.Exists(full);
            bool bom = true;
            bool crlf = true;
            long oldSize = 0;
            if (exists)
            {
                byte[] old;
                try { old = File.ReadAllBytes(full); }
                catch (Exception ex) when (IsIo(ex)) { return ToolResult.Errors("Cannot read existing file, nothing was written: " + ex.Message); }
                oldSize = old.Length;
                if (string.IsNullOrWhiteSpace(expectedSha256))
                    return ToolResult.Refused("read the file first and pass its sha256 as expectedSha256",
                        "Call nsvci_read_file, then pass the returned sha256 as expectedSha256.");
                if (!string.Equals(Sha(old), expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    return ToolResult.Refused("file changed since you read it",
                        "Read the file again, merge your change into the current content, then write with the new sha256.");
                bom = HasBom(old);
                crlf = Encoding.UTF8.GetString(old).Contains("\r\n");
            }
            else if (Directory.Exists(full))
            {
                return ToolResult.Usage("Path is a folder: " + path, null);
            }

            string normalized = content.Replace("\r\n", "\n").Replace("\r", "\n");
            if (crlf) normalized = normalized.Replace("\n", "\r\n");
            byte[] body = new UTF8Encoding(false).GetBytes(normalized);
            byte[] bytes = bom ? Bom.Concat(body).ToArray() : body;
            string dir = Path.GetDirectoryName(full);
            string temp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N") + ".nsvci.tmp");
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(temp, bytes);
                if (exists) File.Replace(temp, full, null);
                else File.Move(temp, full);
            }
            catch (Exception ex) when (IsIo(ex))
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                return ToolResult.Errors("Write failed, the file was not changed: " + ex.Message);
            }
            return ToolResult.Ok(new Obj()
                .Add("path", Relative(master, full))
                .Add("created", !exists)
                .Add("oldSize", oldSize)
                .Add("newSize", (long)bytes.Length)
                .Add("sha256", Sha(bytes)));
        }

        private static bool IsIo(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException;
        }

        private static bool HasBom(byte[] b)
        {
            return b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        }

        private static string Relative(string master, string full)
        {
            return full.Substring(Path.GetFullPath(master).TrimEnd('\\', '/').Length + 1);
        }

        private static string Sha(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
        }
    }
}
