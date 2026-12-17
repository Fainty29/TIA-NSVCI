using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace TiaNsvci
{
    // Pure logic: which Siemens.Engineering folders to try, in order, for a
    // requested TIA version. No file system or process access (injected), so
    // it is unit-testable and safe to call before any Siemens type is loaded.
    public static class TiaApiLocator
    {
        public const string DefaultAutomationRoot = @"C:\Program Files\Siemens\Automation";

        // API the tool is built against when it cannot be read from the
        // assembly reference (all projects reference PublicAPI\V20).
        public const string DefaultCompiledApi = "V20";

        // compiledApi: the Openness API version the tool is compiled against
        // ("V20"). Every portal ships the older API versions next to its own
        // (V20: PublicAPI\V17..V20; registry Openness\20.0\PublicAPI\<ver>),
        // so a build always loads its own API version from the chosen portal
        // first; the portal's own, newer API is only the last resort (types
        // or signatures may differ - see audit F-09).
        public static IReadOnlyList<string> CandidateFolders(
            string tiaVersion, string automationRoot,
            Func<string, bool> dirExists, string runningPortalExePath,
            string compiledApi = DefaultCompiledApi)
        {
            if (!IsApiName(compiledApi)) compiledApi = DefaultCompiledApi;

            // A running portal is the truth about where TIA is installed (any
            // drive); the given root is only the fallback.
            string root = AutomationRootFromPath(runningPortalExePath);
            if (root == null)
                root = string.IsNullOrEmpty(automationRoot)
                    ? DefaultAutomationRoot : automationRoot;
            string v20Install = root + @"\Portal V20";
            string v21Install = root + @"\Portal V21";

            List<string> v20 = ApiFolders(v20Install, "V20", compiledApi);
            List<string> v21 = ApiFolders(v21Install, "V21", compiledApi);

            if (string.Equals(tiaVersion, "V20", StringComparison.OrdinalIgnoreCase))
                return v20;
            if (string.Equals(tiaVersion, "V21", StringComparison.OrdinalIgnoreCase))
                return v21;

            // auto (and any unknown value): follow the running portal first.
            if (Contains(runningPortalExePath, @"\Portal V21\")) return v21;
            if (Contains(runningPortalExePath, @"\Portal V20\")) return v20;

            if (dirExists != null && dirExists(v21Install))
            {
                var both = new List<string>(v21);
                both.AddRange(v20);
                return both;
            }
            return v20;
        }

        // Which installed build ("V20"/"V21") the launcher should start.
        // A pinned TiaVersion ("V20"/"V21") wins outright: the user chose it,
        // and the build must match it - a V21 build cannot load the V20
        // monolithic API, and a V20 build cannot load the V21 split assemblies.
        // So the running/installed probe (which can also misread a running
        // portal) must never override an explicit pin. "auto" (and any other
        // value) follows the portal: running first, then installed, and finally
        // prefers the V21 build when one is present.
        public static string ChooseBuildVariant(
            string pinnedVersion, string runningPortalExePath,
            string installRoot, Func<string, bool> dirExists, bool v21BuildPresent)
        {
            if (string.Equals(pinnedVersion, "V20", StringComparison.OrdinalIgnoreCase))
                return "V20";
            if (string.Equals(pinnedVersion, "V21", StringComparison.OrdinalIgnoreCase))
                return "V21";

            if (Contains(runningPortalExePath, @"\Portal V21\")) return "V21";
            if (Contains(runningPortalExePath, @"\Portal V20\")) return "V20";

            string root = AutomationRootFromPath(runningPortalExePath)
                ?? (string.IsNullOrEmpty(installRoot) ? DefaultAutomationRoot : installRoot);
            if (dirExists != null && dirExists(root + @"\Portal V21")) return "V21";
            if (dirExists != null && dirExists(root + @"\Portal V20")) return "V20";

            return v21BuildPresent ? "V21" : "V20";
        }

        // The build's own API folder first, then the portal's own API.
        private static List<string> ApiFolders(string install, string portalApi,
            string compiledApi)
        {
            var list = new List<string> { install + @"\PublicAPI\" + compiledApi };
            if (!string.Equals(compiledApi, portalApi, StringComparison.OrdinalIgnoreCase))
                list.Add(install + @"\PublicAPI\" + portalApi);
            return list;
        }

        // "V" + major of the referenced Siemens.Engineering version
        // (20.0.0.0 -> "V20"); the default if unknown.
        public static string CompiledApiFromVersion(Version version)
        {
            return version != null && version.Major > 0
                ? "V" + version.Major
                : DefaultCompiledApi;
        }

        // True if the folder is the build's own API folder (...\PublicAPI\V20
        // for a V20 build). False = a fallback to another API version. A
        // trailing "net48" (the V21 split layout) is ignored for the match.
        public static bool IsCompiledApiFolder(string folder, string compiledApi)
        {
            if (folder == null || !IsApiName(compiledApi)) return false;
            string f = folder.TrimEnd('\\');
            if (f.EndsWith(@"\" + Net48Subfolder, StringComparison.OrdinalIgnoreCase))
                f = f.Substring(0, f.Length - Net48Subfolder.Length - 1);
            return f.EndsWith(@"\PublicAPI\" + compiledApi,
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsApiName(string api)
        {
            return api != null && Regex.IsMatch(api, @"^V\d+$", RegexOptions.CultureInvariant);
        }

        public const string EngineeringDll = "Siemens.Engineering.dll";

        // Since V21 the monolithic DLL is gone: the API is split into
        // Siemens.Engineering.Base/Step7/WinCC/... and moved into a "net48"
        // child of the PublicAPI\Vxx folder. Base.dll marks a split install.
        public const string EngineeringBaseDll = "Siemens.Engineering.Base.dll";
        public const string Net48Subfolder = "net48";

        // A folder holds the Openness API if it has the monolithic
        // Siemens.Engineering.dll (<= V20) or the split Base assembly (>= V21).
        public static bool HasApi(string folder, Func<string, bool> fileExists)
        {
            return folder != null
                && (fileExists(Path.Combine(folder, EngineeringDll))
                    || fileExists(Path.Combine(folder, EngineeringBaseDll)));
        }

        // The folder uses the V21 split layout: the Base assembly is present
        // but the monolithic Siemens.Engineering.dll is not. On such a folder
        // the resolver must supply a type-forwarding shim for the latter.
        public static bool IsSplitApiFolder(string folder, Func<string, bool> fileExists)
        {
            return folder != null
                && !fileExists(Path.Combine(folder, EngineeringDll))
                && fileExists(Path.Combine(folder, EngineeringBaseDll));
        }

        // Part before "\Portal V2x" of a portal exe or install path, or null.
        public static string AutomationRootFromPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            Match m = Regex.Match(path, @"^(?<root>.+?)\\Portal V\d+(\\|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return m.Success ? m.Groups["root"].Value : null;
        }

        // First candidate that actually holds the Openness API, resolved to
        // the exact folder with the DLLs: the flat candidate (V20 monolithic)
        // or its "net48" child (V21 split). Null if none has it. fileExists is
        // injected (File.Exists in production).
        public static string FirstFolderWithApi(
            IEnumerable<string> folders, Func<string, bool> fileExists)
        {
            foreach (string folder in folders)
            {
                if (HasApi(folder, fileExists)) return folder;
                string net48 = Path.Combine(folder, Net48Subfolder);
                if (HasApi(net48, fileExists)) return net48;
            }
            return null;
        }

        private static bool Contains(string path, string fragment)
        {
            return path != null
                && path.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
