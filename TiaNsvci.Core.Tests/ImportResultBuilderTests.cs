using Xunit;

namespace TiaNsvci
{
    public class ImportResultBuilderTests : System.IDisposable
    {
        // Pinned to English; expected text is read from the resources.
        private readonly UiCultureScope _culture = new UiCultureScope("en");

        public void Dispose() { _culture.Dispose(); }

        static CompileOutcome Clean() =>
            new CompileOutcome { State = "Success", ErrorCount = 0, WarningCount = 0 };

        static CompileMessage Err(string path, string desc) =>
            new CompileMessage { State = "Error", Path = path, Description = desc };

        // ImportReport.PerKind is public and ImportKindResult has public setters,
        // so a report is built directly — no Core change needed.
        static class ImportReportStub
        {
            public static ImportReport Imported(int imported, int failed)
            {
                var r = new ImportReport();
                r.PerKind[ImportKind.PlcXml] =
                    new ImportKindResult { Imported = imported, Failed = failed };
                return r;
            }
        }

        [Fact]
        public void Build_CleanCompile_IsOk()
        {
            var v = ImportResultBuilder.Build(ImportReportStub.Imported(3, 0), 0, Clean());
            Assert.Equal(ResultSeverity.Ok, v.Severity);
            Assert.Equal(UiCultureScope.Text("en", "ImportResult_HeadlineOk"), v.Headline);
            Assert.False(v.MoreInLog);
        }

        [Fact]
        public void Build_CompileError_IsErrorHeadlineAndListsErrors()
        {
            var c = new CompileOutcome { State = "Error", ErrorCount = 1, WarningCount = 21 };
            c.Messages.Add(Err("PLC_1 > Line > 810", "Tag X not defined."));
            var v = ImportResultBuilder.Build(ImportReportStub.Imported(0, 0), 0, c);
            Assert.Equal(ResultSeverity.Error, v.Severity);
            Assert.Equal(UiCultureScope.Text("en", "ImportResult_HeadlineCompileError"), v.Headline);
            Assert.Single(v.ErrorLines);
            Assert.True(v.MoreInLog); // 21 warnings
        }

        [Fact]
        public void Build_ImportFailed_IsErrorHeadline()
        {
            var v = ImportResultBuilder.Build(ImportReportStub.Imported(1, 2), 0, Clean());
            Assert.Equal(ResultSeverity.Error, v.Severity);
            Assert.Equal(UiCultureScope.Text("en", "ImportResult_HeadlineFailed", 2), v.Headline);
        }

        [Fact]
        public void Build_CompileCouldNotRun_IsWarningNotClean()
        {
            var c = new CompileOutcome { State = "Unknown", ErrorCount = -1,
                WarningCount = -1, Failure = "No PLC connected." };
            var v = ImportResultBuilder.Build(ImportReportStub.Imported(1, 0), 0, c);
            Assert.Equal(ResultSeverity.Warning, v.Severity);
            Assert.Equal(UiCultureScope.Text("en", "ImportResult_TitleNotCompiled"), v.Signals[1].Title);
            Assert.True(v.MoreInLog);
        }

        [Fact]
        public void Build_CompileErrorWithoutMessages_StillPointsToLog()
        {
            // Abnormal TIA state: error count > 0 but no detail messages.
            var c = new CompileOutcome { State = "Error", ErrorCount = 2, WarningCount = 0 };
            var v = ImportResultBuilder.Build(ImportReportStub.Imported(1, 0), 0, c);
            Assert.Empty(v.ErrorLines);
            Assert.True(v.MoreInLog); // red banner must not be a dead end
        }

        [Fact]
        public void Build_ManyErrors_CapsWithOverflowLine()
        {
            var c = new CompileOutcome { State = "Error", ErrorCount = 7, WarningCount = 0 };
            for (int i = 0; i < 7; i++) c.Messages.Add(Err("PLC_1 > B > " + i, "e" + i));
            var v = ImportResultBuilder.Build(ImportReportStub.Imported(0, 0), 0, c);
            Assert.Equal(6, v.ErrorLines.Count);           // 5 + overflow line
            Assert.Equal(UiCultureScope.Text("en", "ImportResult_MoreErrors", 2), v.ErrorLines[5]);
        }

        // The Core text follows the UI culture: the same failing import
        // yields the headline of whichever language is active.
        [Theory]
        [InlineData("en")]
        [InlineData("de")]
        public void Core_report_text_follows_culture(string culture)
        {
            using (new UiCultureScope(culture))
            {
                var v = ImportResultBuilder.Build(ImportReportStub.Imported(1, 2), 0, Clean());
                Assert.Equal(
                    UiCultureScope.Text(culture, "ImportResult_HeadlineFailed", 2),
                    v.Headline);
            }
        }
    }
}
