using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // Routing used to look for "HMI" + "<Kind>" or "Faceplates" as a segment
    // ANYWHERE in the full path, master root included (audit F-10). A PLC
    // group "Faceplates" was not imported, a PLC group "HMI/Tags" went to the
    // HMI importer past the F-block guard, a screen folder "Tags" routed as a
    // tag table. Now: master-relative, fixed positions (MasterLayout).
    public class RoutingTests : IDisposable
    {
        static RoutingTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _root;

        public RoutingTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"), "Master");
        }

        public void Dispose()
        {
            _culture.Dispose();
            StagedFile.TryDeleteDir(Path.GetDirectoryName(_root));
        }

        private ImportKind Route(string rel, string root = null)
        {
            root = root ?? _root;
            return ImportService.Route(Path.Combine(root, rel), root);
        }

        [Theory]
        [InlineData(@"HMI\Panel_1\TextLists\Alarms.xml", ImportKind.HmiTextList)]
        [InlineData(@"HMI\Panel_1\TextLists\_unified\Texts.xml", ImportKind.HmiTextList)]
        [InlineData(@"HMI\Panel_1\Tags\Default tag table.xml", ImportKind.HmiTagTable)]
        [InlineData(@"HMI\Panel_1\Screens\Main.xml", ImportKind.HmiScreen)]
        [InlineData(@"HMI\Panel_1\Screens\Sub\Detail.xml", ImportKind.HmiScreen)]
        [InlineData(@"HMI\Panel_1\Popups\Confirm.xml", ImportKind.HmiPopup)]
        [InlineData(@"HMI\Panel_1\Templates\Base.xml", ImportKind.HmiTemplate)]
        [InlineData(@"HMI\Panel_1\Slideins\Top.xml", ImportKind.HmiSlidein)]
        [InlineData(@"Faceplates\Valves\Valve.xml", ImportKind.HmiFaceplate)]
        [InlineData(@"PLC_1\ProgramBlocks\10_Motors\FB_Motor.scl", ImportKind.PlcScl)]
        [InlineData(@"PLC_1\ProgramBlocks\10_Motors\FB_Motor.xml", ImportKind.PlcXml)]
        [InlineData(@"PLC_1\PlcAlarmTextLists.xlsx", ImportKind.PlcAlarmXlsx)]
        public void exported_layout_routes_as_before(string rel, ImportKind expected)
        {
            Assert.Equal(expected, Route(rel));
        }

        [Theory]
        // PLC group "Faceplates": was HmiFaceplate -> not imported at all.
        [InlineData(@"PLC_1\ProgramBlocks\Faceplates\FB_Valve.scl", ImportKind.PlcScl)]
        // PLC groups "HMI/Tags", "HMI/Screens": were routed to the HMI importers.
        [InlineData(@"PLC_1\ProgramBlocks\HMI\Tags\FC_Tags.scl", ImportKind.PlcScl)]
        [InlineData(@"PLC_1\ProgramBlocks\HMI\Screens\DB_Screen.xml", ImportKind.PlcXml)]
        // Screen sub folder "Tags": was routed as a tag table.
        [InlineData(@"HMI\Panel_1\Screens\Tags\Overview.xml", ImportKind.HmiScreen)]
        // HMI device named like a kind folder.
        [InlineData(@"HMI\Screens\Tags\Default.xml", ImportKind.HmiTagTable)]
        // Too short to be HMI/<device>/<Kind>/<file>.
        [InlineData(@"HMI\Screens\Main.xml", ImportKind.PlcXml)]
        public void folders_count_only_at_their_fixed_position(string rel, ImportKind expected)
        {
            Assert.Equal(expected, Route(rel));
        }

        [Fact]
        public void master_root_path_is_never_parsed()
        {
            string tmp = Path.GetDirectoryName(_root);
            string hmiRoot = Path.Combine(tmp, "HMI", "Panel", "Screens");
            string faceplateRoot = Path.Combine(tmp, "Faceplates");

            Assert.Equal(ImportKind.PlcScl, Route(@"PLC_1\ProgramBlocks\FB.scl", hmiRoot));
            Assert.Equal(ImportKind.PlcScl, Route(@"PLC_1\ProgramBlocks\FB.scl", faceplateRoot));
            Assert.Equal(ImportKind.HmiScreen, Route(@"HMI\Panel_1\Screens\Main.xml", hmiRoot));
        }

        [Fact]
        public void file_outside_the_master_is_not_routed_as_hmi()
        {
            Assert.Equal(ImportKind.PlcXml,
                ImportService.Route(@"C:\Elsewhere\HMI\Panel_1\Screens\Main.xml", _root));
        }

        [Fact]
        public void safety_block_in_a_plc_group_named_hmi_tags_is_refused()
        {
            // Before: routed as HMI tag table -> the F-block guard (PLC kinds
            // only) never ran.
            string file = Path.Combine(_root, @"PLC_1\ProgramBlocks\HMI\Tags\F_Main.scl");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "FUNCTION_BLOCK \"F_Main\"\r\n{ S7_PreferredLanguage := \"F_SCL\" }");

            ImportPlan plan = new ImportService(null, null, _root).Plan(new[] { file });

            ImportItem item = plan.Items.Single();
            Assert.Equal(ImportKind.PlcScl, item.Kind);
            Assert.True(item.Refused);
        }

        [Fact]
        public void compare_scope_uses_the_same_anchoring()
        {
            CompareScope softwareOnly = CompareScope.Parse("software");
            CompareScope faceplatesOnly = CompareScope.Parse("faceplates");

            Assert.True(softwareOnly.IsPathInScope(@"PLC_1\ProgramBlocks\Faceplates\FB_Valve.scl"));
            Assert.False(faceplatesOnly.IsPathInScope(@"PLC_1\ProgramBlocks\Faceplates\FB_Valve.scl"));
            Assert.True(faceplatesOnly.IsPathInScope(@"Faceplates\Valves\Valve.xml"));
        }

        [Fact]
        public void plc_data_types_are_their_own_scope_kind()
        {
            const string udt = @"PLC_1\PlcDataTypes\Motor\UDT_Motor.xml";
            const string block = @"PLC_1\ProgramBlocks\PlcDataTypes\FB_X.scl";

            // "software" keeps its old meaning (incl. data types).
            Assert.True(CompareScope.Parse("software").IsPathInScope(udt));

            CompareScope blocksOnly = CompareScope.Parse("blocks");
            Assert.False(blocksOnly.IsPathInScope(udt));
            Assert.True(blocksOnly.IsPathInScope(block));

            CompareScope typesOnly = CompareScope.Parse("plctypes");
            Assert.True(typesOnly.IsPathInScope(udt));
            Assert.False(typesOnly.IsPathInScope(block));
            Assert.False(typesOnly.IsPathInScope(@"PLC_1\PlcTags\Default.xml"));
        }

        [Fact]
        public void device_and_sub_folders_come_from_fixed_positions()
        {
            string[] rel = MasterLayout.RelativeSegments(_root,
                Path.Combine(_root, @"HMI\Screens\Screens\Area 1\Unter\Main.xml"));

            Assert.True(MasterLayout.IsHmiKind(rel, "Screens"));
            Assert.Equal("Screens", MasterLayout.HmiDevice(rel));
            Assert.Equal(new List<string> { "Area 1", "Unter" }, MasterLayout.HmiSubFolders(rel));
        }

        [Theory]
        [InlineData(@"HMI\Bedienpanel Süd\Screens\Übersicht.xml")]
        [InlineData(@"HMI/Panel_1/Screens/Main.xml")]
        public void relative_paths_with_umlauts_and_either_separator(string rel)
        {
            Assert.Equal(ImportKind.HmiScreen, Route(rel));
            Assert.True(HmiScreenHandler.IsHmiScreenFile(rel));
        }
    }
}
