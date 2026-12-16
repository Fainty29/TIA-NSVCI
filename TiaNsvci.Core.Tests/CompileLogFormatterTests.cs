using Xunit;

namespace TiaNsvci
{
    public class CompileLogFormatterTests : System.IDisposable
    {
        // Pinned to English; expected text is read from the resources.
        private readonly UiCultureScope _culture = new UiCultureScope("en");

        public void Dispose() { _culture.Dispose(); }

        static CompileMessage M(string state, string path, string desc) =>
            new CompileMessage { State = state, Path = path, Description = desc };

        static CompileOutcome Outcome(params CompileMessage[] m)
        {
            var o = new CompileOutcome();
            o.Messages.AddRange(m);
            return o;
        }

        [Fact]
        public void Format_NoErrorsOrWarnings_Empty()
        {
            var o = Outcome(M("Information", "A > B", "info"));
            Assert.Empty(CompileLogFormatter.Format(o));
        }

        [Fact]
        public void Format_Errors_HeaderThenPathThenDescription()
        {
            var o = Outcome(M("Error", "PLC_1 > Line > 810", "Tag X not defined."));
            var lines = CompileLogFormatter.Format(o);
            Assert.Equal(UiCultureScope.Text("en", "CompileLog_Errors", 1), lines[0]);
            Assert.Equal("  PLC_1 > Line > 810", lines[1]);
            Assert.Equal("    Tag X not defined.", lines[2]);
        }

        [Fact]
        public void Format_IdenticalWarnings_CollapsedWithCountAndLines()
        {
            var o = Outcome(
                M("Warning", "PLC_1 > ModMotor (FB64) > 29", "sign may be lost"),
                M("Warning", "PLC_1 > ModMotor (FB64) > 107", "sign may be lost"));
            var lines = CompileLogFormatter.Format(o);
            Assert.Equal(UiCultureScope.Text("en", "CompileLog_Warnings", 2), lines[0]);
            Assert.Equal("  2×  sign may be lost", lines[1]);
            Assert.Equal("    " + UiCultureScope.Text("en", "CompileLog_OwnerLines", "PLC_1 > ModMotor (FB64)", "29, 107"), lines[2]);
        }

        [Fact]
        public void Format_WarningWithoutLineNumber_ListsFullPath()
        {
            var o = Outcome(M("Warning", "PLC_1 > ModMotor (FB64)", "w"));
            var lines = CompileLogFormatter.Format(o);
            Assert.Equal("    PLC_1 > ModMotor (FB64)", lines[2]);
        }

        [Fact]
        public void Format_ErrorsThenWarnings_BlankSeparatorBetween()
        {
            var o = Outcome(
                M("Error", "PLC_1 > Line > 810", "e"),
                M("Warning", "PLC_1 > FB64 > 29", "w"));
            var lines = CompileLogFormatter.Format(o);
            int wi = lines.IndexOf(UiCultureScope.Text("en", "CompileLog_Warnings", 1));
            Assert.Equal("", lines[wi - 1]);
        }
    }
}
