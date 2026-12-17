using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The incremental compare cache was identified by the PLC name only
    // ("PLC_1" nearly everywhere) and survived an SD on/off switch, so
    // unchanged graphical blocks were copied in the old format (audit F-13).
    public class IncrementalCacheContextTests
    {
        static IncrementalCacheContextTests()
        {
            TiaApiResolver.Register();
        }

        private const string ProjectA = @"C:\Projects\Anlage_A\Anlage_A.ap20";
        private const string ProjectB = @"C:\Projects\Anlage_B\Anlage_B.ap20";

        [Fact]
        public void sd_switch_changes_the_context()
        {
            Assert.NotEqual(
                ExportService.IncrementalCacheContext(ProjectA, "PLC_1", true),
                ExportService.IncrementalCacheContext(ProjectA, "PLC_1", false));
        }

        [Fact]
        public void other_project_with_the_same_plc_name_changes_the_context()
        {
            Assert.NotEqual(
                ExportService.IncrementalCacheContext(ProjectA, "PLC_1", true),
                ExportService.IncrementalCacheContext(ProjectB, "PLC_1", true));
        }

        [Fact]
        public void other_plc_in_the_same_project_changes_the_context()
        {
            Assert.NotEqual(
                ExportService.IncrementalCacheContext(ProjectA, "PLC_1", true),
                ExportService.IncrementalCacheContext(ProjectA, "PLC_2", true));
        }

        [Fact]
        public void same_inputs_keep_the_cache_path_case_insensitive()
        {
            Assert.Equal(
                ExportService.IncrementalCacheContext(ProjectA, "PLC_1", true),
                ExportService.IncrementalCacheContext(ProjectA.ToLowerInvariant(), "PLC_1", true));
        }

        [Fact]
        public void unknown_project_file_is_still_a_stable_context()
        {
            Assert.Equal(
                ExportService.IncrementalCacheContext(null, "PLC_1", false),
                ExportService.IncrementalCacheContext(null, "PLC_1", false));
            Assert.NotEqual(
                ExportService.IncrementalCacheContext(null, "PLC_1", false),
                ExportService.IncrementalCacheContext(ProjectA, "PLC_1", false));
        }
    }
}
