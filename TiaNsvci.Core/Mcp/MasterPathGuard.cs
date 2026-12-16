using System;
using System.IO;

namespace TiaNsvci
{
    /// <summary>
    /// Keeps AI file access inside the master folder: resolves a relative path and refuses anything that
    /// escapes the folder or touches .git. Junctions and symlinks are not resolved - the master folder is
    /// the user's own checkout; following reparse points is out of scope.
    /// </summary>
    public static class MasterPathGuard
    {
        public static bool TryResolve(string master, string relative, out string fullPath, out string error)
        {
            fullPath = null;
            error = null;
            if (string.IsNullOrWhiteSpace(relative)) { error = "Path is empty."; return false; }
            if (string.IsNullOrWhiteSpace(master)) { error = "No master folder configured."; return false; }
            try
            {
                if (Path.IsPathRooted(relative)) { error = "Path must be relative to the master folder."; return false; }
                string root = Path.GetFullPath(master).TrimEnd('\\', '/') + "\\";
                string full = Path.GetFullPath(Path.Combine(root, relative));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { error = "Path escapes the master folder."; return false; }
                foreach (string segment in full.Substring(root.Length).Split('\\'))
                    if (string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase)) { error = "Access to .git is not allowed."; return false; }
                fullPath = full;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                error = "Invalid path: " + ex.Message;
                return false;
            }
        }
    }
}
