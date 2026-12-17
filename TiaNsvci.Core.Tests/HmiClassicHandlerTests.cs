using System;
using System.Collections.Generic;
using System.IO;
using Siemens.Engineering.Hmi;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The five classic HMI handlers share one flow in HmiClassicHandler
    // (audit F-17). These tests pin the shared parts that run without TIA:
    // path check per kind, staged export of one object, logging/counting.
    public class HmiClassicHandlerTests : IDisposable
    {
        static HmiClassicHandlerTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _dir;

        public HmiClassicHandlerTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            _culture.Dispose();
            StagedFile.TryDeleteDir(_dir);
        }

        // Test double: only the shared base logic is exercised.
        private class ProbeHandler : HmiClassicHandler
        {
            protected override string KindFolder { get { return "Screens"; } }
            protected override string ObjectLabel { get { return "OBJ"; } }
            protected override string KindLabel { get { return "KIND"; } }
            protected override string UnifiedOnlyText { get { return "UNIFIED"; } }
            protected override void ExportDevice(HmiTarget hmi, string dir, string hmiName)
            {
                throw new NotSupportedException();
            }
            protected override void ImportInto(HmiTarget hmi, List<string> subFolders, FileInfo file)
            {
                throw new NotSupportedException();
            }

            public void Export(string dir, string name, Action<FileInfo> export, bool sanitize = true)
            {
                ExportOne(dir, "Panel_1", () => name, export, sanitize);
            }
        }

        public static IEnumerable<object[]> Handlers()
        {
            // handler, master-relative path in a DIFFERENT kind folder, label
            yield return new object[] { new HmiScreenHandler(), @"HMI\Panel_1\Popups\A.xml", "HMI screen" };
            yield return new object[] { new HmiScreenPopupHandler(), @"HMI\Panel_1\Screens\A.xml", "HMI popup" };
            yield return new object[] { new HmiScreenTemplateHandler(), @"HMI\Panel_1\Screens\A.xml", "HMI template" };
            yield return new object[] { new HmiScreenSlideinHandler(), @"HMI\Panel_1\Screens\A.xml", "HMI slide-in" };
            yield return new object[] { new HmiTagTableHandler(), @"HMI\Panel_1\Screens\A.xml", "HMI tag table" };
        }

        [Theory]
        [MemberData(nameof(Handlers))]
        public void file_of_another_kind_is_refused_before_touching_tia(
            HmiClassicHandler handler, string rel, string label)
        {
            // project = null: the path check must fail before any TIA access.
            handler.ImportSingleFile(null, Path.Combine(_dir, rel), _dir);

            Assert.Equal(1, handler.FailedCount);
            Assert.Equal(0, handler.ImportedCount);
            Assert.False(handler.ConnectionLost);
            Assert.StartsWith(label + " path not recognized", Assert.Single(handler.Log));
        }

        [Fact]
        public void export_writes_the_sanitized_file_and_counts_it()
        {
            var h = new ProbeHandler();
            string name = "Übersicht: Süd";

            h.Export(_dir, name, f => File.WriteAllText(f.FullName, "<xml/>"));

            string expected = Path.Combine(_dir, BlockExporter.SanitizeName(name) + ".xml");
            Assert.True(File.Exists(expected));
            Assert.Equal(1, h.ExportedCount);
            Assert.Equal("OBJ: Panel_1 / " + name, Assert.Single(h.Log));
        }

        [Fact]
        public void export_without_sanitizing_keeps_the_name()
        {
            var h = new ProbeHandler();

            h.Export(_dir, "Top", f => File.WriteAllText(f.FullName, "<xml/>"), sanitize: false);

            Assert.True(File.Exists(Path.Combine(_dir, "Top.xml")));
        }

        [Fact]
        public void failed_export_keeps_the_master_file_and_is_counted()
        {
            var h = new ProbeHandler();
            string master = Path.Combine(_dir, "Main.xml");
            File.WriteAllText(master, "old");

            h.Export(_dir, "Main", f => { throw new InvalidOperationException("boom"); });

            Assert.Equal("old", File.ReadAllText(master));
            Assert.Equal(1, h.FailedCount);
            Assert.Equal(0, h.ExportedCount);
            Assert.Equal("ERROR OBJ Panel_1/Main -> boom", Assert.Single(h.Log));
        }
    }
}
