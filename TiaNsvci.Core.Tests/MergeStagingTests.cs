using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The DiffWindow merge import used to write <temp>\<file name> only, so
    // the importer lost the block's group (root import / name clash) and HMI
    // files were never routed as HMI. StageMergedFile mirrors the master path;
    // these tests pin that, plus the guards on the staged content.
    public class MergeStagingTests : IDisposable
    {
        static MergeStagingTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly List<string> _roots = new List<string>();
        private readonly string _sidecarDir;

        public MergeStagingTests()
        {
            _sidecarDir = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_sidecarDir);
        }

        public void Dispose()
        {
            _culture.Dispose();
            foreach (string r in _roots) StagedFile.TryDeleteDir(r);
            StagedFile.TryDeleteDir(_sidecarDir);
        }

        private string Stage(string rel, string text, string sidecar = null)
        {
            string root;
            string staged = ImportService.StageMergedFile(rel, text, sidecar, out root);
            _roots.Add(root);
            Assert.StartsWith(root + Path.DirectorySeparatorChar, staged, StringComparison.OrdinalIgnoreCase);
            return staged;
        }

        [Fact]
        public void staged_file_keeps_the_master_folder_layout()
        {
            string staged = Stage(@"PLC_1\ProgramBlocks\10_Motors\FB_Motor.scl", "FUNCTION_BLOCK \"FB_Motor\"");

            string norm = staged.Replace('\\', '/');
            Assert.EndsWith("/PLC_1/ProgramBlocks/10_Motors/FB_Motor.scl", norm);
            Assert.Equal("FUNCTION_BLOCK \"FB_Motor\"", FolderComparer.ReadTextFile(staged));
        }

        [Fact]
        public void forward_slashes_are_accepted()
        {
            string staged = Stage("PLC_1/ProgramBlocks/10_Motors/FB_Motor.scl", "x");

            Assert.EndsWith(@"PLC_1\ProgramBlocks\10_Motors\FB_Motor.scl", staged);
        }

        [Fact]
        public void staged_scl_is_planned_as_scl()
        {
            string staged = Stage(@"PLC_1\ProgramBlocks\10_Motors\FB_Motor.scl", "FUNCTION_BLOCK \"FB_Motor\"");
            string root = _roots.Last();

            ImportPlan plan = new ImportService(null, null, root).Plan(new[] { staged });

            ImportItem item = plan.Items.Single();
            Assert.Equal(ImportKind.PlcScl, item.Kind);
            Assert.False(item.Refused);
        }

        [Fact]
        public void staged_hmi_screen_is_routed_as_hmi_screen()
        {
            // Before: imported via BlockImporter as a PLC block XML.
            string staged = Stage(@"HMI\HMI_1\Screens\Main.xml", "<Document />");
            string root = _roots.Last();

            ImportPlan plan = new ImportService(null, null, root).Plan(new[] { staged });

            Assert.Equal(ImportKind.HmiScreen, plan.Items.Single().Kind);
        }

        [Fact]
        public void safety_content_in_merged_text_is_refused()
        {
            string staged = Stage(@"PLC_1\ProgramBlocks\01_Safety\F_Main.scl",
                "FUNCTION_BLOCK \"F_Main\"\r\n{ S7_PreferredLanguage := \"F_SCL\" }");
            string root = _roots.Last();

            ImportPlan plan = new ImportService(null, null, root).Plan(new[] { staged });

            ImportItem item = plan.Items.Single();
            Assert.True(item.Refused);
            Assert.False(item.CanForce);
        }

        [Fact]
        public void deny_list_applies_to_merged_block()
        {
            string staged = Stage(@"PLC_1\ProgramBlocks\DB_Secret.scl", "DATA_BLOCK \"DB_Secret\"");
            string root = _roots.Last();
            var guards = new ImportGuardOptions { DenyList = new List<string> { "DB_Secret" } };

            ImportPlan plan = new ImportService(null, null, root, guards).Plan(new[] { staged });

            Assert.True(plan.Items.Single().Refused);
        }

        [Fact]
        public void sd_sidecar_is_copied_next_to_the_merged_half()
        {
            string res = Path.Combine(_sidecarDir, "FB_Lad.s7res");
            File.WriteAllText(res, "resource");

            string staged = Stage(@"PLC_1\ProgramBlocks\20_Lad\FB_Lad.s7dcl", "decl", res);

            string stagedRes = Path.ChangeExtension(staged, ".s7res");
            Assert.Equal("resource", File.ReadAllText(stagedRes));
        }

        [Fact]
        public void merged_s7res_half_is_planned_via_its_s7dcl()
        {
            string dcl = Path.Combine(_sidecarDir, "FB_Lad.s7dcl");
            File.WriteAllText(dcl, "decl");

            string staged = Stage(@"PLC_1\ProgramBlocks\20_Lad\FB_Lad.s7res", "merged res", dcl);
            string root = _roots.Last();

            ImportPlan plan = new ImportService(null, null, root).Plan(new[] { staged });

            Assert.EndsWith(".s7dcl", plan.Items.Single().File);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(@"..\outside.scl")]
        [InlineData(@"PLC_1\..\..\outside.scl")]
        [InlineData(@"C:\Windows\evil.scl")]
        public void paths_outside_the_stage_are_rejected(string rel)
        {
            string root;
            Assert.Throws<ArgumentException>(() =>
                ImportService.StageMergedFile(rel, "x", null, out root));
        }
    }
}
