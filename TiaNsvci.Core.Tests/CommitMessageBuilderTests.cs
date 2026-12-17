using System;
using System.Collections.Generic;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // Commit message of a "-> Master" take-over, moved out of MainWindow
    // (audit F-08) without changes.
    public class CommitMessageBuilderTests : IDisposable
    {
        static CommitMessageBuilderTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");

        public void Dispose()
        {
            _culture.Dispose();
        }

        private static CompareResult Row(string rel, CompareStatus status)
        {
            return new CompareResult { RelativePath = rel, Status = status };
        }

        private static readonly string NL = Environment.NewLine;

        [Fact]
        public void changed_and_new_blocks_are_listed_sorted()
        {
            string msg = CommitMessageBuilder.Build(new List<CompareResult>
            {
                Row(@"PLC_1\ProgramBlocks\Station2.scl", CompareStatus.Modified),
                Row(@"PLC_1\ProgramBlocks\Dosing.xml", CompareStatus.Modified),
                Row(@"PLC_1\ProgramBlocks\SaucePump.scl", CompareStatus.OnlyInRight)
            });

            Assert.Equal("Apply: 2 changed, 1 new" + NL + NL
                + "Changed: Dosing, Station2" + NL
                + "New: SaucePump", msg);
        }

        [Fact]
        public void sd_pair_counts_as_one_block()
        {
            string msg = CommitMessageBuilder.Build(new List<CompareResult>
            {
                Row(@"PLC_1\ProgramBlocks\FB_Mühle.s7dcl", CompareStatus.Modified),
                Row(@"PLC_1\ProgramBlocks\FB_Mühle.s7res", CompareStatus.Modified)
            });

            Assert.Equal("Apply: 1 changed" + NL + NL + "Changed: FB_Mühle", msg);
        }

        [Fact]
        public void only_new_blocks()
        {
            string msg = CommitMessageBuilder.Build(new List<CompareResult>
            {
                Row(@"PLC_1\ProgramBlocks\FC_Neu.scl", CompareStatus.OnlyInRight)
            });

            Assert.Equal("Apply: 1 new" + NL + "New: FC_Neu", msg);
        }

        [Fact]
        public void empty_selection()
        {
            Assert.Equal("Apply: no changes",
                CommitMessageBuilder.Build(new List<CompareResult>()));
        }
    }
}
