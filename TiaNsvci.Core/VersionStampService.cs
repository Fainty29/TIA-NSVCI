using System;
using Siemens.Engineering.SW;

namespace TiaNsvci
{
    // What to do with DB_VersionInfo after a commit made by the tool.
    public enum VersionStampDecision
    {
        NoNewCommit,   // HEAD did not move (nothing committed) -> silent
        NoProject,     // no PLC connected -> note only
        OtherMaster,   // committed repo is not this project's master -> skip
        Stamp
    }

    // Result of writing DB_VersionInfo and compiling afterwards.
    public class VersionStampResult
    {
        public string Info { get; set; }
        public CompileOutcome Compile { get; set; }
    }

    // The version stamp after a commit and the manual "write version DB"
    // action, without UI (audit F-08): the decision is testable, the write
    // is one shared step so both paths cannot drift apart.
    public static class VersionStampService
    {
        // headAfter: HEAD after the commit ("" = no commit at all).
        // registeredMaster: master folder stored for the open project in the
        // machine registry, null/empty if the tool cannot tell - then the
        // stamp runs like the manual button. repoRoot: the committed repo.
        public static VersionStampDecision Decide(string headBefore,
            string headAfter, bool projectConnected, string registeredMaster,
            string repoRoot)
        {
            // Success = HEAD moved. The commit output text is not reliable
            // ("nothing to commit" is non-empty too), so compare the hashes.
            if (string.IsNullOrEmpty(headAfter)
                || string.Equals(headBefore, headAfter, StringComparison.Ordinal))
            {
                return VersionStampDecision.NoNewCommit;
            }
            if (!projectConnected) return VersionStampDecision.NoProject;

            // Do not stamp a project with the hash of an unrelated repo.
            if (IsOtherMaster(registeredMaster, repoRoot))
            {
                return VersionStampDecision.OtherMaster;
            }
            return VersionStampDecision.Stamp;
        }

        public static bool IsOtherMaster(string registeredMaster, string repoRoot)
        {
            if (string.IsNullOrWhiteSpace(registeredMaster) || repoRoot == null)
            {
                return false;
            }
            return !string.Equals(registeredMaster.TrimEnd('\\'),
                repoRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // Write DB_VersionInfo (under OpennessWriteLock, see VersionInfoDb)
        // and compile the PLC. Throws if the write fails; the compile result
        // carries its own errors.
        public static VersionStampResult WriteAndCompile(PlcSoftware plc,
            string hash, string branch)
        {
            string info = VersionInfoDb.WriteToProject(plc, hash, branch);
            return new VersionStampResult
            {
                Info = info,
                Compile = CompileService.CompilePlc(plc)
            };
        }
    }
}
