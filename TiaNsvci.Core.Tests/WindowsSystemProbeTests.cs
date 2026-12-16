using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class WindowsSystemProbeTests
    {
        [Theory]
        [InlineData(false, false, false, GroupState.GroupMissing)]
        [InlineData(true, false, false, GroupState.NotMember)]
        [InlineData(true, true, false, GroupState.MemberNotEffective)]
        [InlineData(true, true, true, GroupState.Effective)]
        [InlineData(true, false, true, GroupState.Effective)] // nested group membership: token wins
        public void ClassifyGroup_maps_states(bool exists, bool member, bool token, GroupState expected)
        {
            Assert.Equal(expected, WindowsSystemProbe.ClassifyGroup(exists, member, token));
        }

        [Fact]
        public void Add_arguments_keep_domain_account()
        {
            Assert.Equal("localgroup \"Siemens TIA Openness\" \"CORP\\jmeier\" /add",
                WindowsSystemProbe.AddToGroupArguments(@"CORP\jmeier"));
        }

        [Fact]
        public void Gather_never_throws_on_this_machine()
        {
            SystemFacts f = WindowsSystemProbe.Gather(new AppSettings(), false);
            Assert.NotNull(f);
            // Tests run on net48, so this machine has .NET 4.8 by definition.
            Assert.True(f.DotNet48);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Gather_passes_first_start_through(bool first)
        {
            Assert.Equal(first, WindowsSystemProbe.Gather(new AppSettings(), first).IsFirstStart);
        }

        [Fact]
        public void Gather_reports_portable_mode_from_AppPaths()
        {
            Assert.Equal(AppPaths.IsPortable, WindowsSystemProbe.Gather(new AppSettings(), false).IsPortable);
        }

        [Fact]
        public void Gather_with_null_settings_has_no_master()
        {
            SystemFacts f = WindowsSystemProbe.Gather(null, false);
            Assert.Null(f.MasterRootPath);
            Assert.False(f.MasterIsRepo);
        }
    }
}
