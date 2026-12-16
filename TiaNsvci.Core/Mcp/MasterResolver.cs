using System;
using System.Collections.Generic;

namespace TiaNsvci
{
    // Remembers the master folder and project file learned from child output, so every child
    // gets the same master and a TIA project switch is noticed.
    public sealed class MasterResolver
    {
        private readonly object _lock = new object();
        private string _master;
        private string _projectFile;

        public string Master { get { lock (_lock) return _master; } }
        public string ProjectFile { get { lock (_lock) return _projectFile; } }

        // Forgets master and project (a pinned child reported that the project is gone).
        public void Invalidate()
        {
            lock (_lock) { _master = null; _projectFile = null; }
        }

        // Master and project read under one lock: a call that pins a child must not pair
        // the old master with a project from a switch that happened in between.
        public void Snapshot(out string master, out string projectFile)
        {
            lock (_lock) { master = _master; projectFile = _projectFile; }
        }

        // An explicit master wins and is not cached; otherwise the cached one (may be null).
        public string Resolve(string explicitMaster)
        {
            if (!string.IsNullOrEmpty(explicitMaster)) return explicitMaster;
            lock (_lock) return _master;
        }

        // Updates the cache from a finished child. Returns {from, to, kind} when the master or
        // the project changed against a known value, else null.
        public Obj Observe(ChildResult r)
        {
            if (r == null || r.Killed || r.TimedOut || (r.ExitCode != 0 && r.ExitCode != 1)) return null;
            if (string.IsNullOrWhiteSpace(r.Stdout)) return null;

            var d = ParseObject(r.Stdout);
            if (d == null) return null;

            string master = GetString(d, "master");
            string project = GetString(d, "projectFile");
            if (master == null && project == null) return null;

            lock (_lock)
            {
                string oldMaster = _master, oldProject = _projectFile;
                bool projectChanged = project != null
                    && (oldProject != null ? !SamePath(project, oldProject) : oldMaster != null);

                if (projectChanged)
                {
                    // Project switch: the new output's master replaces the old one, even if null.
                    _master = master;
                    _projectFile = project;
                    return Change(oldProject, project, "project").Add("master", master);
                }

                bool masterChanged = master != null && oldMaster != null && !SamePath(master, oldMaster);
                if (master != null) _master = master;
                if (project != null) _projectFile = project;
                return masterChanged ? Change(oldMaster, master, "master") : null;
            }
        }

        private static Obj Change(string from, string to, string kind)
        {
            return new Obj().Add("from", from).Add("to", to).Add("kind", kind);
        }

        private static Dictionary<string, object> ParseObject(string json)
        {
            try { return JsonRead.Parse(json) as Dictionary<string, object>; }
            catch (FormatException) { return null; }
        }

        // Null for missing, null or empty values.
        private static string GetString(Dictionary<string, object> d, string key)
        {
            object v;
            string s = d.TryGetValue(key, out v) ? v as string : null;
            return string.IsNullOrEmpty(s) ? null : s;
        }

        private static string Norm(string p)
        {
            return p.Replace('/', '\\').TrimEnd('\\');
        }

        private static bool SamePath(string a, string b)
        {
            return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
        }
    }
}
