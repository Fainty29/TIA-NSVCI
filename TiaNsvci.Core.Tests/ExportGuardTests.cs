using System;
using System.Collections.Generic;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // IsAtRisk decides which compare rows block a project -> master export.
    // Pure function over the compare row and the master's uncommitted files.
    public class ExportGuardTests
    {
        private static CompareResult Row(string path, CompareStatus status, ChangeOrigin origin)
        {
            return new CompareResult { RelativePath = path, Status = status, Origin = origin };
        }

        private static readonly ISet<string> NonePending =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        [Theory]
        [InlineData(ChangeOrigin.Master)]
        [InlineData(ChangeOrigin.Both)]
        public void MasterSideChange_IsAtRisk(ChangeOrigin origin)
        {
            Assert.True(ExportGuard.IsAtRisk(
                Row(@"PLC_1\ProgramBlocks\Block1.scl", CompareStatus.Modified, origin), NonePending));
        }

        [Fact]
        public void ProjectSideChange_IsSafe()
        {
            // TIA changed, master equals the baseline: exporting is the point.
            var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PLC_1/ProgramBlocks/Block1.scl" };
            Assert.False(ExportGuard.IsAtRisk(
                Row(@"PLC_1\ProgramBlocks\Block1.scl", CompareStatus.Modified, ChangeOrigin.Project), pending));
        }

        [Fact]
        public void UnknownOrigin_AtRiskOnlyWithUncommittedEdits()
        {
            var row = Row(@"PlcAlarmTextLists.xlsx", CompareStatus.Modified, ChangeOrigin.None);
            Assert.False(ExportGuard.IsAtRisk(row, NonePending));

            var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PlcAlarmTextLists.xlsx" };
            Assert.True(ExportGuard.IsAtRisk(row, pending));
        }

        [Fact]
        public void PendingPath_MatchesAcrossSlashStyles()
        {
            // git reports forward slashes, the folder compare backslashes.
            var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ExportGuard.NormPath("HMI/HMI_RT_1/TextLists/TypeID.xml")
            };
            Assert.True(ExportGuard.IsAtRisk(
                Row(@"HMI\HMI_RT_1\TextLists\TypeID.xml", CompareStatus.Modified, ChangeOrigin.None), pending));
        }

        [Theory]
        [InlineData(CompareStatus.Identical)]
        [InlineData(CompareStatus.OnlyInLeft)]
        [InlineData(CompareStatus.OnlyInRight)]
        public void NotModified_IsSafe(CompareStatus status)
        {
            // Only-in-master files survive: the export never deletes them.
            Assert.False(ExportGuard.IsAtRisk(Row("x.scl", status, ChangeOrigin.Master), NonePending));
        }
    }
}
