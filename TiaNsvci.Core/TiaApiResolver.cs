using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace TiaNsvci
{
    // Resolves Siemens.Engineering*.dll from the TIA Portal install.
    // The reference is "Copy Local = False", so the CLR cannot find it alone.
    // Register() must run BEFORE any Siemens type is touched (App constructor
    // in the GUI, first line of Main in the CLI). Nothing reached from here
    // may reference a Siemens type (AppSettings, TiaApiLocator, Strings do not).
    public static class TiaApiResolver
    {
        private static readonly object Gate = new object();
        private static bool _registered;

        // Folder the API is loaded from; null if no candidate held the DLL.
        // For a V21 build this is the net48 child that holds the split
        // Siemens.Engineering.* assemblies; for a V20 build, the flat folder
        // with the monolithic Siemens.Engineering.dll.
        public static string ApiFolder { get; private set; }

        // Every folder that was probed, in order.
        public static IReadOnlyList<string> TriedFolders { get; private set; }
            = new List<string>();

        // The TiaVersion setting that was in effect at Register() time.
        public static string RequestedVersion { get; private set; } = "auto";

        // Openness API the tool is compiled against ("V20"), read from the
        // assembly reference. Decides which PublicAPI folder comes first.
        public static string CompiledApi { get; private set; } = TiaApiLocator.DefaultCompiledApi;

        public static void Register()
        {
            // Locked: parallel callers must not return before the folder is
            // resolved, or they would touch Siemens types with no hook yet.
            lock (Gate)
            {
                if (_registered) return;
                _registered = true;
                RegisterCore();
            }
        }

        private static void RegisterCore()
        {
            // The hook goes in first and always: with no folder found, the
            // failure then surfaces as a clear diagnostic, not a crash.
            AppDomain.CurrentDomain.AssemblyResolve += OnResolveAssembly;

            try { RequestedVersion = AppSettings.Load().TiaVersion; }
            catch { RequestedVersion = "auto"; }

            CompiledApi = DetectCompiledApi();

            TriedFolders = TiaApiLocator.CandidateFolders(
                RequestedVersion, RegistryAutomationRoot() ?? TiaApiLocator.DefaultAutomationRoot,
                Directory.Exists, FindRunningPortalExe(), CompiledApi);

            ApiFolder = TiaApiLocator.FirstFolderWithApi(
                TriedFolders, File.Exists);
        }

        // Version of the Siemens.Engineering reference of this assembly.
        // GetReferencedAssemblies reads metadata only - no Siemens type and
        // no Siemens assembly gets loaded here.
        internal static string DetectCompiledApi()
        {
#if TIA_V21
            // The V21 build references the split assemblies, not a single
            // "Siemens.Engineering", so there is nothing to read below: pin V21.
            return "V21";
#else
            try
            {
                foreach (AssemblyName n in typeof(TiaApiResolver).Assembly.GetReferencedAssemblies())
                {
                    if (n.Name == "Siemens.Engineering")
                        return TiaApiLocator.CompiledApiFromVersion(n.Version);
                }
            }
            catch { /* metadata unreadable: fall back to the default */ }
            return TiaApiLocator.DefaultCompiledApi;
#endif
        }

        // Install root from the Siemens installer registry (read-only), used
        // when no portal is running. Null if unreadable or not installed.
        internal static string RegistryAutomationRoot()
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
                catch { /* unreadable: fall back to the default root */ }
            }
            return null;
        }

        // Path of the first running TIA Portal, or null (none running, access
        // denied, or 32/64-bit mismatch).
        internal static string FindRunningPortalExe()
        {
            try
            {
                foreach (var p in System.Diagnostics.Process
                    .GetProcessesByName("Siemens.Automation.Portal"))
                {
                    try { return p.MainModule.FileName; }
                    catch { /* try next / give up */ }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return null;
        }

        // Localized lines for connect diagnostics: setting, chosen folder and,
        // when none was found, every folder that was tried.
        public static string DescribeSelection()
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Format(Strings.Tia_Diag_VersionSetting, RequestedVersion));
            if (ApiFolder != null)
            {
                sb.AppendLine(string.Format(Strings.Tia_Diag_ApiFolder, ApiFolder));
                // Last-resort folder of another API version: say so, the
                // failure would otherwise only show up as MissingMethod later.
                if (!TiaApiLocator.IsCompiledApiFolder(ApiFolder, CompiledApi))
                    sb.AppendLine(string.Format(Strings.Tia_Diag_ApiFallback, CompiledApi));
            }
            else
            {
                sb.AppendLine(Strings.Tia_Diag_ApiFolderNone);
                sb.AppendLine(Strings.Tia_Diag_TriedFolders);
                foreach (string folder in TriedFolders)
                    sb.AppendLine("  " + folder);
            }
            return sb.ToString().TrimEnd();
        }

        private static Assembly OnResolveAssembly(object sender, ResolveEventArgs args)
        {
            string assemblyName = new AssemblyName(args.Name).Name;

            // Only resolve Siemens assemblies - let the CLR handle everything else.
            // The requested version is not compared here: ApiFolder is already
            // the build's own API version whenever the portal ships it, and
            // the last-resort fallback is flagged in DescribeSelection.
            if (!assemblyName.StartsWith("Siemens.Engineering", StringComparison.Ordinal) || ApiFolder == null)
            {
                return null;
            }

            string assemblyPath = Path.Combine(ApiFolder, assemblyName + ".dll");
            return File.Exists(assemblyPath) ? Assembly.LoadFrom(assemblyPath) : null;
        }
    }
}
