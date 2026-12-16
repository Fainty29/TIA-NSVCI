using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace TiaNsvci
{
    public class SystemCheckTests
    {
        static SystemFacts AllGood() => new SystemFacts
        {
            InstalledTiaVersions = new[] { "V20" },
            OpennessApiFolder = @"C:\api",
            OpennessGroup = GroupState.Effective,
            DotNet48 = true,
            GitPath = @"C:\git.exe",
            GitUserName = "A",
            GitUserEmail = "a@b.c",
            DataDirWritable = true,
            RunningPortalExe = @"C:\p.exe",
            MasterRootPath = @"C:\m",
            MasterIsRepo = true
        };

        static CheckResult Get(IReadOnlyList<CheckResult> r, CheckId id) => r.Single(x => x.Id == id);

        [Fact]
        public void All_good_is_all_ok_and_does_not_auto_open()
        {
            var r = SystemCheck.Evaluate(AllGood());
            Assert.Equal(10, r.Count);
            Assert.All(r, x => Assert.Equal(CheckStatus.Ok, x.Status));
            Assert.False(SystemCheck.ShouldAutoOpen(r, false));
        }

        [Fact]
        public void Results_are_in_enum_order()
        {
            var ids = SystemCheck.Evaluate(AllGood()).Select(x => x.Id).ToList();
            Assert.Equal(System.Enum.GetValues(typeof(CheckId)).Cast<CheckId>().ToList(), ids);
        }

        [Fact]
        public void Not_member_is_error_with_add_fix()
        {
            var f = AllGood(); f.OpennessGroup = GroupState.NotMember;
            var r = SystemCheck.Evaluate(f);
            var g = Get(r, CheckId.OpennessGroup);
            Assert.Equal(CheckStatus.Error, g.Status);
            Assert.Equal(FixKind.AddToOpennessGroup, g.Fix);
            Assert.True(SystemCheck.ShouldAutoOpen(r, false));
        }

        [Fact]
        public void Member_not_effective_is_warning_without_fix()
        {
            var f = AllGood(); f.OpennessGroup = GroupState.MemberNotEffective;
            var r = SystemCheck.Evaluate(f);
            var g = Get(r, CheckId.OpennessGroup);
            Assert.Equal(CheckStatus.Warning, g.Status);
            Assert.Equal(FixKind.None, g.Fix);
            Assert.False(SystemCheck.ShouldAutoOpen(r, false));
        }

        [Fact]
        public void Group_missing_is_warning_without_fix()
        {
            var f = AllGood(); f.OpennessGroup = GroupState.GroupMissing;
            var g = Get(SystemCheck.Evaluate(f), CheckId.OpennessGroup);
            Assert.Equal(CheckStatus.Warning, g.Status);
            Assert.Equal(FixKind.None, g.Fix);
        }

        [Fact]
        public void Missing_git_makes_identity_a_warning()
        {
            var f = AllGood(); f.GitPath = null; f.GitUserName = null; f.GitUserEmail = null;
            var r = SystemCheck.Evaluate(f);
            Assert.Equal(CheckStatus.Error, Get(r, CheckId.Git).Status);
            Assert.Equal(FixKind.OpenGitDownload, Get(r, CheckId.Git).Fix);
            Assert.Equal(CheckStatus.Warning, Get(r, CheckId.GitIdentity).Status);
            Assert.Equal(FixKind.None, Get(r, CheckId.GitIdentity).Fix);
        }

        [Fact]
        public void Unknown_group_is_warning_without_fix()
        {
            var f = AllGood(); f.OpennessGroup = GroupState.Unknown;
            var g = Get(SystemCheck.Evaluate(f), CheckId.OpennessGroup);
            Assert.Equal(CheckStatus.Warning, g.Status);
            Assert.Equal(FixKind.None, g.Fix);
        }

        [Fact]
        public void Missing_openness_api_auto_opens()
        {
            var f = AllGood(); f.OpennessApiFolder = null;
            Assert.True(SystemCheck.ShouldAutoOpen(SystemCheck.Evaluate(f), false));
        }

        [Fact]
        public void Missing_git_auto_opens()
        {
            var f = AllGood(); f.GitPath = null;
            Assert.True(SystemCheck.ShouldAutoOpen(SystemCheck.Evaluate(f), false));
        }

        [Fact]
        public void Non_blocking_errors_do_not_auto_open()
        {
            var a = AllGood(); a.DotNet48 = false;
            var b = AllGood(); b.DataDirWritable = false;
            var c = AllGood(); c.InstalledTiaVersions = new string[0];
            foreach (var f in new[] { a, b, c })
            {
                var r = SystemCheck.Evaluate(f);
                Assert.Contains(r, x => x.Status == CheckStatus.Error);
                Assert.False(SystemCheck.ShouldAutoOpen(r, false));
            }
        }

        [Fact]
        public void Empty_identity_with_git_is_error_with_fix()
        {
            var f = AllGood(); f.GitUserEmail = " ";
            var r = SystemCheck.Evaluate(f);
            Assert.Equal(CheckStatus.Error, Get(r, CheckId.GitIdentity).Status);
            Assert.Equal(FixKind.SetGitIdentity, Get(r, CheckId.GitIdentity).Fix);
            Assert.True(SystemCheck.ShouldAutoOpen(r, false));
        }

        [Fact]
        public void First_start_adds_import_item_and_auto_opens()
        {
            var f = AllGood(); f.IsFirstStart = true;
            var r = SystemCheck.Evaluate(f);
            var i = Get(r, CheckId.ImportOldSettings);
            Assert.Equal(CheckStatus.Warning, i.Status);
            Assert.Equal(FixKind.ImportOldSettings, i.Fix);
            Assert.True(SystemCheck.ShouldAutoOpen(r, true));
        }

        [Fact]
        public void Later_start_keeps_import_item_as_ok_with_fix_and_does_not_auto_open()
        {
            var r = SystemCheck.Evaluate(AllGood());
            var i = Get(r, CheckId.ImportOldSettings);
            Assert.Equal(CheckStatus.Ok, i.Status);
            Assert.Equal(FixKind.ImportOldSettings, i.Fix);
            Assert.False(SystemCheck.ShouldAutoOpen(r, false));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Portable_has_no_import_item(bool firstStart)
        {
            var f = AllGood(); f.IsFirstStart = firstStart; f.IsPortable = true;
            Assert.DoesNotContain(SystemCheck.Evaluate(f), x => x.Id == CheckId.ImportOldSettings);
        }

        [Fact]
        public void Tia_not_running_never_blocks()
        {
            var f = AllGood(); f.RunningPortalExe = null;
            var r = SystemCheck.Evaluate(f);
            Assert.Equal(CheckStatus.Warning, Get(r, CheckId.TiaRunning).Status);
            Assert.False(SystemCheck.ShouldAutoOpen(r, false));
        }

        [Fact]
        public void Master_not_repo_is_warning_with_choose_fix()
        {
            var f = AllGood(); f.MasterIsRepo = false;
            var m = Get(SystemCheck.Evaluate(f), CheckId.MasterRepo);
            Assert.Equal(CheckStatus.Warning, m.Status);
            Assert.Equal(FixKind.ChooseMasterFolder, m.Fix);
        }

        static IEnumerable<SystemFacts> AllStates()
        {
            yield return AllGood();
            foreach (var g in new[] { GroupState.Unknown, GroupState.GroupMissing, GroupState.NotMember, GroupState.MemberNotEffective })
            { var f = AllGood(); f.OpennessGroup = g; yield return f; }
            { var f = AllGood(); f.InstalledTiaVersions = new string[0]; yield return f; }
            { var f = AllGood(); f.OpennessApiFolder = null; yield return f; }
            { var f = AllGood(); f.DotNet48 = false; yield return f; }
            { var f = AllGood(); f.GitPath = null; yield return f; }
            { var f = AllGood(); f.GitUserName = ""; yield return f; }
            { var f = AllGood(); f.DataDirWritable = false; yield return f; }
            { var f = AllGood(); f.RunningPortalExe = null; yield return f; }
            { var f = AllGood(); f.MasterRootPath = null; f.MasterIsRepo = false; yield return f; }
            { var f = AllGood(); f.IsFirstStart = true; yield return f; }
        }

        [Fact]
        public void Every_message_exists_in_both_languages()
        {
            foreach (var facts in AllStates())
            {
                IReadOnlyList<CheckResult> en, de;
                using (new UiCultureScope("en")) en = SystemCheck.Evaluate(facts);
                using (new UiCultureScope("de")) de = SystemCheck.Evaluate(facts);
                for (int i = 0; i < en.Count; i++)
                {
                    Assert.False(string.IsNullOrWhiteSpace(en[i].Message), en[i].Id + " en");
                    Assert.False(string.IsNullOrWhiteSpace(de[i].Message), de[i].Id + " de");
                    Assert.NotEqual(en[i].Message, de[i].Message);
                }
            }
        }
    }
}
