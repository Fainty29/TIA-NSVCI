using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using TiaNsvci; // TiaApiLocator (linked, Siemens-free)

namespace TiaNsvci.Launcher
{
    // Siemens-free bootstrapper shipped at {app} as TiaNsvci.exe AND nsvci.exe.
    // nsvci.exe must be the console build (TiaNsvci.CliLauncher): a GUI-subsystem
    // parent does not pass its stdin/stdout pipes on to the child, so scripts and
    // MCP clients would get no output.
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
                Arguments = Quote(rawArgs),
            };
            // CLI: keep the caller's directory, relative file arguments depend on it.
            if (!isCli) psi.WorkingDirectory = Path.GetDirectoryName(target);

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

        // Running portal wins; else the installed portal (registry); else the
        // newest build we actually shipped. Never loads a Siemens assembly.
        private static string ChooseVariant(string baseDir)
        {
            string portal = FindRunningPortalExe();
            if (Contains(portal, @"\Portal V21\")) return "V21";
            if (Contains(portal, @"\Portal V20\")) return "V20";

            string root = TiaApiLocator.AutomationRootFromPath(portal)
                ?? RegistryAutomationRoot()
                ?? TiaApiLocator.DefaultAutomationRoot;
            if (Directory.Exists(Path.Combine(root, "Portal V21"))) return "V21";
            if (Directory.Exists(Path.Combine(root, "Portal V20"))) return "V20";

            // No TIA detected: start whatever build is present (prefer V21).
            // The started build's own system check explains a missing portal.
            return Directory.Exists(Path.Combine(baseDir, "V21")) ? "V21" : "V20";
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
