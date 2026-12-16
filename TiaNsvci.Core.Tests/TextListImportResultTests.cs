using System;
using System.IO;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // The alarm text list import used to count every call as "imported":
    // ImportFromFile returned only a text, ImportService did Imported++ no
    // matter what (missing file, no provider, TIA result State Error), so the
    // CLI exited 0. These tests pin the evaluation of TIA's result.
    public class TextListImportResultTests
    {
        static TextListImportResultTests()
        {
            TiaApiResolver.Register();
        }

        private const string File_ = @"C:\Master\PLC_1\PlcAlarmTextLists.xlsx";

        [Fact]
        public void state_ok_counts_as_imported()
        {
            using (new UiCultureScope("en"))
            {
                string msg;
                Assert.True(TextListHandler.EvaluateImport(File_, "OK", @"C:\log.txt", out msg));
                Assert.Contains(File_, msg);
            }
        }

        [Fact]
        public void state_warning_counts_as_imported_but_says_so()
        {
            using (new UiCultureScope("en"))
            {
                string msg;
                Assert.True(TextListHandler.EvaluateImport(File_, "Warning", @"C:\log.txt", out msg));
                Assert.Contains("WARNINGS", msg);
                Assert.Contains(@"C:\log.txt", msg);
            }
        }

        [Theory]
        [InlineData("Error")]
        [InlineData(null)]       // no result object
        [InlineData("Unknown")]  // a state a later TIA version might add
        public void anything_else_counts_as_failed(string state)
        {
            using (new UiCultureScope("en"))
            {
                string msg;
                Assert.False(TextListHandler.EvaluateImport(File_, state, null, out msg));
                Assert.Contains("FAILED", msg);
                Assert.Contains(Strings.TextList_NoLogFile, msg);
            }
        }

        [Fact]
        public void missing_file_is_a_failure_not_a_success()
        {
            using (new UiCultureScope("en"))
            {
                string missing = Path.Combine(Path.GetTempPath(),
                    "tmt_tests_" + Guid.NewGuid().ToString("N"), "PlcAlarmTextLists.xlsx");
                string msg;

                // PlcSoftware null: the file check comes before any TIA access.
                Assert.False(new TextListHandler(null).ImportFromFile(missing, out msg));
                Assert.Contains(missing, msg);
            }
        }
    }
}
