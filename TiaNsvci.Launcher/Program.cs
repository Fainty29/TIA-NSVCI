using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using TiaNsvci; // TiaApiLocator (linked, Siemens-free)

namespace TiaNsvci.Launcher
{
    // Siemens-free bootstrapper shipped at {app} as TiaNsvci.exe AND nsvci.exe.
    // It picks the V20 or V21 build (sub-folders {app}\V20, {app}\V21) from the
    // running / installed TIA Portal and re-launches the SAME exe name from
    // there, forwarding the command line. This is what lets one installer carry
    // both builds: the launcher chooses, the chosen build loads its matching
    // Openness assemblies.
    internal static class Program
    {
        private const string BuildName = "TiaNsvci.Launcher.exe";

        [STAThread]
        private static int Main(string[] rawArgs)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ownName = OwnExeName();                 // e.g. TiaNsvci.exe / nsvci.exe
            bool isCli = ownName.StartsWith("nsvci", StringComparison.OrdinalIgnoreCase);

            string variant = ChooseVariant(baseDir);       // "V21" or "V20"
            string target = ResolveTarget(baseDir, variant, ownName);
            if (target == null)
            {
                Fail(isCli, string.Format(
                    "TiaNsvci: weder {0}\\V21\\{1} noch {0}\\V20\\{1} gefunden.",
                    baseDir.TrimEnd('\\'), ownName));
                return 2;
            }

            var psi = new ProcessStartInfo(target)
            {
                UseShellExecute = false,                   // inherit stdio (CLI/MCP pipes)
                WorkingDirectory = Path.GetDirectoryName(target),
                Arguments = Quote(rawArgs),
            };

            Process child;
            try { child = Process.Start(psi); }
            catch (Exception ex)
            {
                Fail(isCli, "TiaNsvci: Start von " + target + " fehlgeschlagen:\r\n" + ex.Message);
                return 3;
            }

            // CLI (nsvci): wait and pass the exit code back so MCP/scripts see it.
            // GUI (TiaNsvci): hand off and exit so no launcher process lingers.
            if (isCli && child != null)
            {
                child.WaitForExit();
                return child.ExitCode;
            }
            return 0;
        }

        // The file name this process was launched as (the installer ships the
        // launcher renamed to TiaNsvci.exe and nsvci.exe). During dev the build
        // name maps to the GUI so F5 still works.
        private static string OwnExeName()
        {
            string name;
            try { name = Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName); }
            catch { name = BuildName; }
            if (string.IsNullOrEmpty(name)
                || name.Equals(BuildName, StringComparison.OrdinalIgnoreCase))
                return "TiaNsvci.exe";
            return name;
        }

        // A pinned TiaVersion wins; else the running portal; else the installed
        // portal (registry); else the newest build we actually shipped. Never
        // loads a Siemens assembly. The pin matters: with V20 AND V21 installed,
        // the running/installed probe alone would start the V21 build for a user
        // who works in V20 - and the V21 build cannot load the V20 API
        // ("Could not load Siemens.Engineering.Base"). The matching build's own
        // resolver then honors the same setting for the API folder.
        private static string ChooseVariant(string baseDir)
        {
            return TiaApiLocator.ChooseBuildVariant(
                PinnedTiaVersion(),
                FindRunningPortalExe(),
                RegistryAutomationRoot(),
                Directory.Exists,
                Directory.Exists(Path.Combine(baseDir, "V21")));
        }

        // The TIA version the user pinned in settings ("V20"/"V21"), or "auto"
        // when unset or unreadable. Read-only and Siemens-free: the launcher
        // runs before any Openness assembly is chosen, so it reads the one value
        // straight from the settings file (the same per-user location the builds
        // use) rather than the full AppSettings loader, which also migrates and
        // rewrites the file.
        private static string PinnedTiaVersion()
        {
            try
            {
                string dir = AppPaths.ResolveDataDir(
                    AppDomain.CurrentDomain.BaseDirectory,
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    File.Exists);
                // Keep this file name in sync with AppSettings' JSON file.
                string path = Path.Combine(dir, "TiaNsvci.settings.json");
                if (!File.Exists(path)) return "auto";

                Match m = Regex.Match(File.ReadAllText(path),
                    "\"TiaVersion\"\\s*:\\s*\"(?<v>[^\"]*)\"",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!m.Success) return "auto";
                string v = m.Groups["v"].Value;
                if (string.Equals(v, "V20", StringComparison.OrdinalIgnoreCase)) return "V20";
                if (string.Equals(v, "V21", StringComparison.OrdinalIgnoreCase)) return "V21";
                return "auto";
            }
            catch { return "auto"; }
        }

        // Chosen variant's exe, falling back to the other variant if that build
        // was not shipped (e.g. a V20-only setup on a V21 machine).
        private static string ResolveTarget(string baseDir, string variant, string ownName)
        {
            foreach (string v in new[] { variant, variant == "V21" ? "V20" : "V21" })
            {
                string exe = Path.Combine(baseDir, v, ownName);
                if (File.Exists(exe)) return exe;
            }
            return null;
        }

        private static string RegistryAutomationRoot()
        {
            foreach (string key in new[] { "TIAP21", "TIAP20" })
            {
                try
                {
                    using (RegistryKey hklm = RegistryKey.OpenBaseKey(
                        RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (RegistryKey k = hklm.OpenSubKey(
                        @"SOFTWARE\Siemens\Automation\_InstalledSW\" + key + @"\Global"))
                    {
                        string root = TiaApiLocator.AutomationRootFromPath(
                            k == null ? null : k.GetValue("Path") as string);
                        if (root != null) return root;
                    }
                }
                catch { /* unreadable: try next / fall back */ }
            }
            return null;
        }

        private static string FindRunningPortalExe()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("Siemens.Automation.Portal"))
                {
                    try { return p.MainModule.FileName; }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return null;
        }

        private static bool Contains(string s, string frag)
        {
            return s != null && s.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Re-quote args for a child command line (handles spaces/quotes).
        private static string Quote(IEnumerable<string> args)
        {
            var sb = new StringBuilder();
            foreach (string a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
                {
                    sb.Append(a);
                    continue;
                }
                sb.Append('"');
                int backslashes = 0;
                foreach (char c in a)
                {
                    if (c == '\\') { backslashes++; continue; }
                    if (c == '"') { sb.Append('\\', backslashes * 2 + 1).Append('"'); backslashes = 0; continue; }
                    if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                    sb.Append(c);
                }
                if (backslashes > 0) sb.Append('\\', backslashes * 2);
                sb.Append('"');
            }
            return sb.ToString();
        }

        private static void Fail(bool isCli, string message)
        {
            if (isCli)
            {
                try { Console.Error.WriteLine(message); } catch { }
            }
            else
            {
                try { System.Windows.Forms.MessageBox.Show(message, "TiaNsvci"); } catch { }
            }
        }
    }
}
