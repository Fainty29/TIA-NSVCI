using System;
using System.IO;

namespace TiaNsvci
{
    // Finds git.exe. The tool is started from Explorer/installer, where PATH
    // may lack git (e.g. freshly installed, per-user install): check PATH
    // first, then the default Git for Windows locations.
    public static class GitLocator
    {
        private static readonly object Gate = new object();
        private static bool _resolved;
        private static string _current;

        // Full path of git.exe, or null when not installed. Cached; call
        // Reset() after an install to look again.
        public static string Current
        {
            get
            {
                lock (Gate)
                {
                    if (!_resolved)
                    {
                        _current = Resolve(
                            Environment.GetEnvironmentVariable("PATH"),
                            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            File.Exists);
                        _resolved = true;
                    }
                    return _current;
                }
            }
        }

        public static void Reset()
        {
            lock (Gate)
            {
                _resolved = false;
                _current = null;
            }
        }

        internal static string Resolve(string pathEnv, string programFiles,
            string localAppData, Func<string, bool> fileExists)
        {
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(';'))
                {
                    string d = dir.Trim().Trim('"');
                    if (d.Length == 0)
                        continue;
                    string candidate = Combine(d, "git.exe");
                    if (candidate != null && fileExists(candidate))
                        return candidate;
                }
            }

            string[] fallbacks =
            {
                Combine(programFiles, @"Git\cmd\git.exe"),
                Combine(localAppData, @"Programs\Git\cmd\git.exe")
            };
            foreach (string f in fallbacks)
            {
                if (f != null && fileExists(f))
                    return f;
            }
            return null;
        }

        // Path.Combine throws on invalid characters (PATH can hold junk).
        private static string Combine(string dir, string file)
        {
            if (string.IsNullOrEmpty(dir))
                return null;
            try
            {
                return Path.Combine(dir, file);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }
}
