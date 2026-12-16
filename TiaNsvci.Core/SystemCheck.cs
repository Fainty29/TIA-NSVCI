using System.Collections.Generic;
using System.Linq;

namespace TiaNsvci
{
    public enum CheckStatus { Ok, Warning, Error }

    public enum CheckId
    {
        TiaInstalled, OpennessApi, OpennessGroup, DotNet, Git, GitIdentity,
        DataDirWritable, TiaRunning, MasterRepo, ImportOldSettings
    }

    public enum FixKind { None, AddToOpennessGroup, OpenGitDownload, SetGitIdentity, ChooseMasterFolder, ImportOldSettings }

    public enum GroupState { Unknown, GroupMissing, NotMember, MemberNotEffective, Effective }

    public sealed class CheckResult
    {
        public CheckId Id { get; }
        public CheckStatus Status { get; }
        public string Message { get; }
        public FixKind Fix { get; }

        public CheckResult(CheckId id, CheckStatus status, string message, FixKind fix)
        {
            Id = id; Status = status; Message = message; Fix = fix;
        }
    }

    /// <summary>Snapshot of the machine state; gathered elsewhere, evaluated purely here.</summary>
    public sealed class SystemFacts
    {
        public IReadOnlyList<string> InstalledTiaVersions { get; set; }
        public string OpennessApiFolder { get; set; }
        public GroupState OpennessGroup { get; set; }
        public bool DotNet48 { get; set; }
        public string GitPath { get; set; }
        public string GitUserName { get; set; }
        public string GitUserEmail { get; set; }
        public bool DataDirWritable { get; set; }
        public string RunningPortalExe { get; set; }
        public string MasterRootPath { get; set; }
        public bool MasterIsRepo { get; set; }
        public bool IsFirstStart { get; set; }
        public bool IsPortable { get; set; }
    }

    public static class SystemCheck
    {
        public static IReadOnlyList<CheckResult> Evaluate(SystemFacts f)
        {
            var r = new List<CheckResult>();

            var versions = f.InstalledTiaVersions ?? new string[0];
            r.Add(versions.Count > 0
                ? Res(CheckId.TiaInstalled, CheckStatus.Ok, string.Format(Strings.Check_TiaInstalled_Ok, string.Join(", ", versions)))
                : Res(CheckId.TiaInstalled, CheckStatus.Error, Strings.Check_TiaInstalled_Error));

            r.Add(!string.IsNullOrEmpty(f.OpennessApiFolder)
                ? Res(CheckId.OpennessApi, CheckStatus.Ok, Strings.Check_OpennessApi_Ok)
                : Res(CheckId.OpennessApi, CheckStatus.Error, Strings.Check_OpennessApi_Error));

            r.Add(EvaluateGroup(f.OpennessGroup));

            r.Add(f.DotNet48
                ? Res(CheckId.DotNet, CheckStatus.Ok, Strings.Check_DotNet_Ok)
                : Res(CheckId.DotNet, CheckStatus.Error, Strings.Check_DotNet_Error));

            bool hasGit = !string.IsNullOrEmpty(f.GitPath);
            r.Add(hasGit
                ? Res(CheckId.Git, CheckStatus.Ok, Strings.Check_Git_Ok)
                : Res(CheckId.Git, CheckStatus.Error, Strings.Check_Git_Error, FixKind.OpenGitDownload));

            if (!hasGit)
                r.Add(Res(CheckId.GitIdentity, CheckStatus.Warning, Strings.Check_GitIdentity_Warning));
            else if (string.IsNullOrWhiteSpace(f.GitUserName) || string.IsNullOrWhiteSpace(f.GitUserEmail))
                r.Add(Res(CheckId.GitIdentity, CheckStatus.Error, Strings.Check_GitIdentity_Error, FixKind.SetGitIdentity));
            else
                r.Add(Res(CheckId.GitIdentity, CheckStatus.Ok, string.Format(Strings.Check_GitIdentity_Ok, f.GitUserName, f.GitUserEmail)));

            r.Add(f.DataDirWritable
                ? Res(CheckId.DataDirWritable, CheckStatus.Ok, Strings.Check_DataDirWritable_Ok)
                : Res(CheckId.DataDirWritable, CheckStatus.Error, Strings.Check_DataDirWritable_Error));

            r.Add(!string.IsNullOrEmpty(f.RunningPortalExe)
                ? Res(CheckId.TiaRunning, CheckStatus.Ok, Strings.Check_TiaRunning_Ok)
                : Res(CheckId.TiaRunning, CheckStatus.Warning, Strings.Check_TiaRunning_Warning));

            r.Add(!string.IsNullOrEmpty(f.MasterRootPath) && f.MasterIsRepo
                ? Res(CheckId.MasterRepo, CheckStatus.Ok, Strings.Check_MasterRepo_Ok)
                : Res(CheckId.MasterRepo, CheckStatus.Warning, Strings.Check_MasterRepo_Warning, FixKind.ChooseMasterFolder));

            // Import stays available after the first start (on-demand check):
            // a warning only on first start, otherwise Ok with the same fix.
            // Not in portable mode: there the data lives next to the EXE.
            if (!f.IsPortable)
                r.Add(f.IsFirstStart
                    ? Res(CheckId.ImportOldSettings, CheckStatus.Warning, Strings.Check_ImportOldSettings_Warning, FixKind.ImportOldSettings)
                    : Res(CheckId.ImportOldSettings, CheckStatus.Ok, Strings.Check_ImportOldSettings_Ok, FixKind.ImportOldSettings));

            return r;
        }

        /// <summary>Open the window on first start or when a blocking check failed.</summary>
        public static bool ShouldAutoOpen(IReadOnlyList<CheckResult> r, bool isFirstStart)
        {
            if (isFirstStart) return true;
            return r.Any(x => x.Status == CheckStatus.Error &&
                (x.Id == CheckId.OpennessApi || x.Id == CheckId.OpennessGroup ||
                 x.Id == CheckId.Git || x.Id == CheckId.GitIdentity));
        }

        static CheckResult EvaluateGroup(GroupState s)
        {
            switch (s)
            {
                case GroupState.Effective:
                    return Res(CheckId.OpennessGroup, CheckStatus.Ok, Strings.Check_OpennessGroup_Ok);
                case GroupState.NotMember:
                    return Res(CheckId.OpennessGroup, CheckStatus.Error, Strings.Check_OpennessGroup_NotMember, FixKind.AddToOpennessGroup);
                case GroupState.MemberNotEffective:
                    return Res(CheckId.OpennessGroup, CheckStatus.Warning, Strings.Check_OpennessGroup_MemberNotEffective);
                case GroupState.GroupMissing:
                    return Res(CheckId.OpennessGroup, CheckStatus.Warning, Strings.Check_OpennessGroup_GroupMissing);
                default:
                    return Res(CheckId.OpennessGroup, CheckStatus.Warning, Strings.Check_OpennessGroup_Unknown);
            }
        }

        static CheckResult Res(CheckId id, CheckStatus s, string msg, FixKind fix = FixKind.None)
            => new CheckResult(id, s, msg, fix);
    }
}
