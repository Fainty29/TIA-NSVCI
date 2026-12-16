using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // Plan() is the dry run: route, order and guards, no TIA involved
    // (plc/project null). Fixtures are small synthetic files in the
    // exporter's folder layout, built per test in a temp master.
    public class ImportServiceTests : IDisposable
    {
        static ImportServiceTests()
        {
            TiaApiResolver.Register();
        }

        private readonly string _master;
        private readonly UiCultureScope _culture = new UiCultureScope("en");

        public ImportServiceTests()
        {
            _master = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_master);
        }

        public void Dispose()
        {
            _culture.Dispose();
            try { Directory.Delete(_master, true); } catch { }
        }

        private string Put(string rel, string content)
        {
            string full = Path.Combine(_master, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content, new UTF8Encoding(true));
            return full;
        }

        private static string BlockXml(string root, string language)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Document>\n  <" + root + " ID=\"0\">\n"
                + "    <AttributeList>\n      <ProgrammingLanguage>" + language + "</ProgrammingLanguage>\n"
                + "    </AttributeList>\n  </" + root + ">\n</Document>\n";
        }

        // TIA exports instance DBs of an FB and UDT-typed DBs both as
        // SW.Blocks.InstanceDB; only InstanceOfType tells them apart.
        // instanceOfType null = element missing.
        private static string InstanceDbXml(string name, string instanceOfType)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Document>\n  <SW.Blocks.InstanceDB ID=\"0\">\n"
                + "    <AttributeList>\n      <InstanceOfName>X</InstanceOfName>\n"
                + (instanceOfType == null ? "" : "      <InstanceOfType>" + instanceOfType + "</InstanceOfType>\n")
                + "      <Name>" + name + "</Name>\n      <ProgrammingLanguage>DB</ProgrammingLanguage>\n"
                + "    </AttributeList>\n  </SW.Blocks.InstanceDB>\n</Document>\n";
        }

        private ImportService Service(ImportGuardOptions guards = null)
        {
            return new ImportService(null, null, _master, guards);
        }

        [Fact]
        public void FBlock_Xml_IsRefused_AndCannotBeForced()
        {
            string f = Put(@"PLC_1\ProgramBlocks\01_Safety\Safety.xml", BlockXml("SW.Blocks.FB", "F_FBD"));
            var plan = Service(new ImportGuardOptions { ForceOrigin = true }).Plan(new[] { f });
            ImportItem item = plan.Items.Single();
            Assert.True(item.Refused);
            Assert.False(item.CanForce);
            Assert.Equal(UiCultureScope.Text("en", "Import_Refuse_SafetyBlock"), item.Reason);
        }

        [Fact]
        public void FDataBlock_IsRefused()
        {
            string f = Put(@"PLC_1\ProgramBlocks\01_Safety\SafetyDB.xml", BlockXml("SW.Blocks.GlobalDB", "F_DB"));
            Assert.True(Service().Plan(new[] { f }).Items.Single().Refused);
        }

        [Fact]
        public void InstanceDb_OfFb_IsRefused()
        {
            string f = Put(@"PLC_1\ProgramBlocks\iDB_X.xml", InstanceDbXml("iDB_X", "FB"));
            ImportItem item = Service().Plan(new[] { f }).Items.Single();
            Assert.True(item.Refused);
            Assert.False(item.CanForce);
            Assert.Equal(UiCultureScope.Text("en", "Import_Refuse_InstanceDb"), item.Reason);
        }

        [Fact]
        public void UdtDb_NotInProject_IsAccepted()
        {
            string f = Put(@"PLC_1\ProgramBlocks\DB_Restore.xml", InstanceDbXml("DB_Restore", "UDT"));
            ImportService service = Service();
            service.BlockExists = name => false;
            Assert.False(service.Plan(new[] { f }).Items.Single().Refused);
        }

        // The block name in the XML decides what TIA overwrites, so a renamed
        // file must not slip past the check.
        [Theory]
        [InlineData("DB_Para.xml")]
        [InlineData("Renamed.xml")]
        public void UdtDb_InProject_IsRefused_AndCannotBeForced(string fileName)
        {
            string f = Put(@"PLC_1\ProgramBlocks\" + fileName, InstanceDbXml("DB_Para", "UDT"));
            ImportService service = Service(new ImportGuardOptions { ForceOrigin = true });
            service.BlockExists = name => name == "DB_Para";
            ImportItem item = service.Plan(new[] { f }).Items.Single();
            Assert.True(item.Refused);
            Assert.False(item.CanForce);
            Assert.Equal(UiCultureScope.Text("en", "Import_Refuse_UdtDbExists"), item.Reason);
        }

        [Fact]
        public void UdtDb_ProjectLookupFails_IsRefused()
        {
            string f = Put(@"PLC_1\ProgramBlocks\DB_Para.xml", InstanceDbXml("DB_Para", "UDT"));
            ImportService service = Service();
            service.BlockExists = name => { throw new InvalidOperationException("TIA busy"); };
            ImportItem item = service.Plan(new[] { f }).Items.Single();
            Assert.True(item.Refused);
            Assert.Equal(UiCultureScope.Text("en", "Import_Refuse_InstanceDbUnknown"), item.Reason);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void InstanceDb_UnknownType_IsRefused(string instanceOfType)
        {
            string f = Put(@"PLC_1\ProgramBlocks\DB_X.xml", InstanceDbXml("DB_X", instanceOfType));
            ImportItem item = Service().Plan(new[] { f }).Items.Single();
            Assert.True(item.Refused);
            Assert.False(item.CanForce);
            Assert.Equal(UiCultureScope.Text("en", "Import_Refuse_InstanceDbUnknown"), item.Reason);
        }

        [Fact]
        public void InstanceDb_BrokenXml_IsRefused()
        {
            string f = Put(@"PLC_1\ProgramBlocks\DB_X.xml",
                "<Document><SW.Blocks.InstanceDB><AttributeList><InstanceOfType>UDT</InstanceOfType>");
            Assert.True(Service().Plan(new[] { f }).Items.Single().Refused);
        }

        // Second safety net at write time: the DB may have been created in TIA
        // after the plan was made.
        [Fact]
        public void UdtDb_IsWrittenWithoutOverride_OtherBlocksWithOverride()
        {
            string udtDb = Put(@"PLC_1\ProgramBlocks\DB_Restore.xml", InstanceDbXml("DB_Restore", "UDT"));
            string fc = Put(@"PLC_1\ProgramBlocks\Lad.xml", BlockXml("SW.Blocks.FC", "LAD"));
            Assert.False(BlockImporter.MayOverride(udtDb));
            Assert.True(BlockImporter.MayOverride(fc));
        }

        [Fact]
        public void SclFallback_DependentListedFirst_ImportsBoth()
        {
            var done = new List<string>();
            var failed = BlockImporter.ImportInPasses(new[] { "Main", "CallSystem", "CallRestore" }, f =>
            {
                if (f == "Main" && !done.Contains("CallSystem")) throw new InvalidOperationException("CallSystem unknown");
                if (f == "CallSystem" && !done.Contains("CallRestore")) throw new InvalidOperationException("CallRestore unknown");
                done.Add(f);
            });
            Assert.Empty(failed);
            Assert.Equal(new[] { "CallRestore", "CallSystem", "Main" }, done);
        }

        [Fact]
        public void SclFallback_RealError_StopsAndIsReportedOnce()
        {
            int calls = 0;
            var failed = BlockImporter.ImportInPasses(new[] { "Bad", "Good" }, f =>
            {
                if (f == "Bad") { calls++; throw new InvalidOperationException("syntax " + calls); }
            });
            Assert.Equal("Bad", failed.Single().Key);
            Assert.Equal("syntax 2", failed.Single().Value.Message);
            Assert.Equal(2, calls);
        }

        [Fact]
        public void DenyList_IsRefused_CaseInsensitive()
        {
            string f = Put(@"PLC_1\ProgramBlocks\_Retain\db_retain.xml", BlockXml("SW.Blocks.GlobalDB", "DB"));
            var options = new ImportGuardOptions { DenyList = new[] { "DB_Retain" } };
            ImportItem item = Service(options).Plan(new[] { f }).Items.Single();
            Assert.True(item.Refused);
            Assert.False(item.CanForce);
        }

        [Fact]
        public void FbAlarm_IsAccepted_WithNote()
        {
            string f = Put(@"PLC_1\ProgramBlocks\FB_Alarm.scl", "FUNCTION_BLOCK \"FB_Alarm\"\nEND_FUNCTION_BLOCK\n");
            ImportItem item = Service().Plan(new[] { f }).Items.Single();
            Assert.False(item.Refused);
            Assert.Equal(UiCultureScope.Text("en", "Import_Note_FbAlarm"), item.Reason);
        }

        [Fact]
        public void Order_Tags_Udts_Blocks_Scl_GlobalDbs_Hmi()
        {
            string db = Put(@"PLC_1\ProgramBlocks\DB_Loc.xml", BlockXml("SW.Blocks.GlobalDB", "DB"));
            string scl = Put(@"PLC_1\ProgramBlocks\Conveyor.scl", "FUNCTION_BLOCK \"Conveyor\"\nEND_FUNCTION_BLOCK\n");
            string lad = Put(@"PLC_1\ProgramBlocks\Lad.xml", BlockXml("SW.Blocks.FC", "LAD"));
            string udt = Put(@"PLC_1\PlcDataTypes\UDT_A.xml", "<Document><SW.Types.PlcStruct ID=\"0\"/></Document>");
            string tags = Put(@"PLC_1\PlcTags\STATES.xml", "<Document><SW.Tags.PlcTagTable ID=\"0\"/></Document>");
            string hmi = Put(@"HMI\HMI_RT_1\TextLists\States.xml", "<Document/>");

            var plan = Service().Plan(new[] { hmi, db, scl, lad, udt, tags });
            var order = plan.Items.OrderBy(i => i.Step).Select(i => Path.GetFileName(i.File)).ToList();

            Assert.True(plan.Items.All(i => !i.Refused));
            Assert.Equal(new[] { "STATES.xml", "UDT_A.xml", "Lad.xml", "Conveyor.scl", "DB_Loc.xml", "States.xml" }, order);
            Assert.Equal(ImportKind.HmiTextList, plan.Items.Single(i => i.File == hmi).Kind);
        }

        [Fact]
        public void Origin_Project_IsRefused_ButForceable()
        {
            string f = Put(@"PLC_1\ProgramBlocks\Conveyor.scl", "FUNCTION_BLOCK \"Conveyor\"\nEND_FUNCTION_BLOCK\n");
            var origins = new Dictionary<string, ChangeOrigin>(StringComparer.OrdinalIgnoreCase) { { f, ChangeOrigin.Project } };

            ImportItem refused = Service().Plan(new[] { f }, origins).Items.Single();
            Assert.True(refused.Refused);
            Assert.True(refused.CanForce);

            ImportItem forced = Service(new ImportGuardOptions { ForceOrigin = true }).Plan(new[] { f }, origins).Items.Single();
            Assert.False(forced.Refused);
        }

        [Fact]
        public void Origin_Master_IsAccepted()
        {
            string f = Put(@"PLC_1\ProgramBlocks\Conveyor.scl", "FUNCTION_BLOCK \"Conveyor\"\nEND_FUNCTION_BLOCK\n");
            var origins = new Dictionary<string, ChangeOrigin>(StringComparer.OrdinalIgnoreCase) { { f, ChangeOrigin.Master } };
            Assert.False(Service().Plan(new[] { f }, origins).Items.Single().Refused);
        }

        [Fact]
        public void S7resAlone_IsRoutedToItsS7dcl()
        {
            string dcl = Put(@"PLC_1\ProgramBlocks\Motor.s7dcl", "FUNCTION_BLOCK \"Motor\"\n");
            string res = Put(@"PLC_1\ProgramBlocks\Motor.s7res", "res");
            var plan = Service().Plan(new[] { res });
            Assert.Equal(dcl, plan.Items.Single().File);
        }

        [Fact]
        public void RealSafetyExport_IsRefused_WhenMasterRepoPresent()
        {
            // Smoke test against the real master export, skipped silently on
            // machines without the Master repo (set NSVCI_REAL_MASTER to its root).
            string root = Environment.GetEnvironmentVariable("NSVCI_REAL_MASTER");
            if (string.IsNullOrEmpty(root)) return;
            string real = Path.Combine(root, "PLC_1", "ProgramBlocks", "01_Safety", "Safety.xml");
            if (!File.Exists(real)) return;
            var svc = new ImportService(null, null, Path.GetDirectoryName(real));
            Assert.True(svc.Plan(new[] { real }).Items.Single().Refused);
        }
    }

    public class RealRepoTests
    {
        static RealRepoTests()
        {
            TiaApiResolver.Register();
        }

        // Dry run over every PLC export of the real master: only F
        // blocks, instance DBs and the deny list may be refused, and every
        // refused file must be one of those. Skipped without the repo.
        [Fact]
        public void RealMaster_RefusesExactlyFInstanceAndDenied()
        {
            string master = Environment.GetEnvironmentVariable("NSVCI_REAL_MASTER");
            if (string.IsNullOrEmpty(master)) return;
            string plc = Path.Combine(master, "PLC_1");
            if (!Directory.Exists(plc)) return;

            var files = Directory.GetFiles(plc, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".scl", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".s7dcl", StringComparison.OrdinalIgnoreCase))
                .Where(f => f.IndexOf(@"\docs\", StringComparison.OrdinalIgnoreCase) < 0)
                .ToList();
            var plan = new ImportService(null, null, master).Plan(files);

            foreach (var item in plan.Items)
            {
                string text = File.ReadAllText(item.File);
                bool isF = text.Contains("<ProgrammingLanguage>F_");
                // No PLC here, so a UDT-typed DB counts as new = accepted.
                bool isInstance = text.Contains("SW.Blocks.InstanceDB")
                    && !text.Contains("<InstanceOfType>UDT</InstanceOfType>");
                bool denied = ImportGuardOptions.DefaultDenyList()
                    .Any(d => d.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
                Assert.True(item.Refused == (isF || isInstance || denied),
                    item.File + " refused=" + item.Refused + " reason=" + item.Reason);
            }
            Assert.Contains(plan.Items, i => i.Refused && i.Name == "Safety");
        }
    }

    public class CompareScopeTests
    {
        [Fact]
        public void Parse_All_And_Lists()
        {
            Assert.True(CompareScope.Parse(null).Screens);
            CompareScope s = CompareScope.Parse("software,screens");
            Assert.True(s.Software);
            Assert.True(s.Screens);
            Assert.False(s.TextLists);
            Assert.Throws<ArgumentException>(() => CompareScope.Parse("nope"));
        }

        [Fact]
        public void VersionHistoryLine_Detection()
        {
            Assert.True(CompareService.IsVersionHistoryLine("//   v0.2  01.01.2026  AB  move"));
            Assert.False(CompareService.IsVersionHistoryLine("// version note"));
            Assert.False(CompareService.IsVersionHistoryLine("x := 1;"));
        }
    }
}
