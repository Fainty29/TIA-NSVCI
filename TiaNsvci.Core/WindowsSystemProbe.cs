using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.DirectoryServices.AccountManagement;
using System.IO;
using System.Linq;
using System.Security.Principal;
using Microsoft.Win32;

namespace TiaNsvci
{
    public enum GroupAddResult { Added, Cancelled, Failed }

    // Gathers SystemFacts from the real machine for SystemCheck.Evaluate.
    // Read-only and without Openness: no Siemens types, processes only.
    public static class WindowsSystemProbe
    {
        public const string OpennessGroupName = "Siemens TIA Openness";

        // Never throws; every probe falls back to a neutral value.
        public static SystemFacts Gather(AppSettings settings, bool isFirstStart)
        {
            var f = new SystemFacts { IsFirstStart = isFirstStart };

            f.InstalledTiaVersions = Probe(InstalledTiaVersions, new string[0]);
            f.OpennessApiFolder = Probe(() => TiaApiResolver.ApiFolder, (string)null);
            f.OpennessGroup = Probe(ProbeGroup, GroupState.Unknown);
            f.DotNet48 = Probe(IsDotNet48, false);
            f.GitPath = Probe(() => GitLocator.Current, (string)null);
            f.GitUserName = Probe(() => GitService.GetIdentityValue("user.name", null), (string)null);
            f.GitUserEmail = Probe(() => GitService.GetIdentityValue("user.email", null), (string)null);
            f.DataDirWritable = Probe(IsDataDirWritable, false);
            f.RunningPortalExe = Probe(TiaApiResolver.FindRunningPortalExe, (string)null);
            f.MasterRootPath = settings == null ? null : settings.MasterRootPath;
            f.MasterIsRepo = Probe(() => !string.IsNullOrEmpty(f.MasterRootPath)
                && new GitService(f.MasterRootPath).IsRepository(), false);
            f.IsPortable = Probe(() => AppPaths.IsPortable, false);
            return f;
        }

        internal static GroupState ClassifyGroup(bool groupExists, bool inMemberList, bool inToken)
        {
            if (!groupExists) return GroupState.GroupMissing;
            if (inToken) return GroupState.Effective;
            if (inMemberList) return GroupState.MemberNotEffective;
            return GroupState.NotMember;
        }

        // DOMAIN\user of the current process.
        public static string CurrentUserAccount()
        {
            return WindowsIdentity.GetCurrent().Name;
        }

        internal static string AddToGroupArguments(string account)
        {
            return "localgroup \"" + OpennessGroupName + "\" \"" + account + "\" /add";
        }

        // Elevated "net localgroup ... /add". Never throws.
        public static GroupAddResult AddCurrentUserToOpennessGroup()
        {
            try
            {
                var psi = new ProcessStartInfo("net.exe", AddToGroupArguments(CurrentUserAccount()))
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return GroupAddResult.Failed;
                    p.WaitForExit();
                    return p.ExitCode == 0 ? GroupAddResult.Added : GroupAddResult.Failed;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return GroupAddResult.Cancelled; // UAC prompt cancelled
            }
            catch
            {
                return GroupAddResult.Failed;
            }
        }

        private static T Probe<T>(Func<T> probe, T fallback)
        {
            try { return probe(); }
            catch { return fallback; }
        }

        private static IReadOnlyList<string> InstalledTiaVersions()
        {
            string root = TiaApiResolver.RegistryAutomationRoot() ?? TiaApiLocator.DefaultAutomationRoot;
            var found = new List<string>();
            foreach (string v in new[] { "V20", "V21" })
                if (Directory.Exists(Path.Combine(root, "Portal " + v)))
                    found.Add(v);
            return found;
        }

        private static GroupState ProbeGroup()
        {
            SecurityIdentifier groupSid;
            try
            {
                groupSid = (SecurityIdentifier)new NTAccount(OpennessGroupName)
                    .Translate(typeof(SecurityIdentifier));
            }
            catch (IdentityNotMappedException)
            {
                return ClassifyGroup(false, false, false);
            }

            WindowsIdentity me = WindowsIdentity.GetCurrent();
            bool inToken = me.Groups != null && me.Groups.Contains(groupSid);

            bool inList = false;
            try
            {
                using (var ctx = new PrincipalContext(ContextType.Machine))
                using (GroupPrincipal g = GroupPrincipal.FindByIdentity(ctx, OpennessGroupName))
                {
                    if (g == null) return ClassifyGroup(false, false, false);
                    using (PrincipalSearchResult<Principal> members = g.GetMembers(false))
                        foreach (Principal m in members)
                            using (m)
                                if (m.Sid != null && m.Sid.Equals(me.User)) { inList = true; break; }
                }
            }
            catch
            {
                // Member list unreadable: the token alone decides.
                if (!inToken) return GroupState.Unknown;
            }
            return ClassifyGroup(true, inList, inToken);
        }

        private static bool IsDotNet48()
        {
            using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
            {
                object release = k == null ? null : k.GetValue("Release");
                return release is int && (int)release >= 528040;
            }
        }

        private static bool IsDataDirWritable()
        {
            string dir = AppPaths.DataDir;
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
    }
}
