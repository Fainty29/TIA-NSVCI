using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaNsvci
{
    public enum ResultSeverity { Ok, Warning, Error }

    // One status line in the result window (import or compile), with its own
    // severity so the GUI can colour the marker independently of the banner.
    public class ResultSignal
    {
        public ResultSeverity Severity;
        public string Title;
        public string Detail;
    }

    // Everything the result window renders, built from the import report and
    // the compile outcome. Pure data — no WPF dependency.
    public class ImportResultView
    {
        public ResultSeverity Severity;
        public string Headline;
        public List<ResultSignal> Signals = new List<ResultSignal>();
        public List<string> ErrorLines = new List<string>();
        public bool MoreInLog;
    }

    // Decides the banner severity/headline, the two signal lines and the
    // capped error list for the "Übernahme → Projekt" result window.
    public static class ImportResultBuilder
    {
        private const int ErrorCap = 5;

        public static ImportResultView Build(
            ImportReport report, int refusedCount, CompileOutcome compile)
        {
            bool importFailed = report.TotalFailed > 0;
            bool couldNotRun = compile.ErrorCount < 0;
            bool compileError = compile.ErrorCount > 0;
            bool warnings = compile.WarningCount > 0;
            bool refused = refusedCount > 0;

            var view = new ImportResultView();

            view.Severity =
                (importFailed || compileError) ? ResultSeverity.Error
                : (couldNotRun || refused || warnings) ? ResultSeverity.Warning
                : ResultSeverity.Ok;

            if (importFailed)
                view.Headline = string.Format(Strings.ImportResult_HeadlineFailed, report.TotalFailed);
            else if (compileError)
                view.Headline = Strings.ImportResult_HeadlineCompileError;
            else if (couldNotRun)
                view.Headline = Strings.ImportResult_HeadlineNotCompiled;
            else if (refused)
                view.Headline = Strings.ImportResult_HeadlineRefused;
            else if (warnings)
                view.Headline = Strings.ImportResult_HeadlineWarnings;
            else
                view.Headline = Strings.ImportResult_HeadlineOk;

            // Import signal.
            view.Signals.Add(new ResultSignal
            {
                Severity = importFailed ? ResultSeverity.Error : ResultSeverity.Ok,
                Title = importFailed ? Strings.ImportResult_TitleFailed : Strings.ImportResult_TitleImported,
                Detail = string.Join(" · ", report.SummaryLines()
                    .Select(StripBullet))
            });

            // Compile signal.
            if (couldNotRun)
            {
                view.Signals.Add(new ResultSignal
                {
                    Severity = ResultSeverity.Warning,
                    Title = Strings.ImportResult_TitleNotCompiled,
                    Detail = compile.Failure
                });
            }
            else
            {
                view.Signals.Add(new ResultSignal
                {
                    Severity = compileError ? ResultSeverity.Error
                        : warnings ? ResultSeverity.Warning : ResultSeverity.Ok,
                    Title = string.Format(Strings.ImportResult_TitleCompile,
                        compile.ErrorCount, compile.WarningCount),
                    Detail = null
                });
            }

            // Compile errors, capped.
            var errors = compile.Messages.Where(m => m.State == "Error").ToList();
            foreach (var m in errors.Take(ErrorCap))
            {
                view.ErrorLines.Add(m.Description + "  (" + ShortPath(m.Path) + ")");
            }
            if (errors.Count > ErrorCap)
            {
                view.ErrorLines.Add(string.Format(Strings.ImportResult_MoreErrors, errors.Count - ErrorCap));
            }

            // Also point to the log when the compile errored but produced no
            // detail messages, so the red banner is never a dead end.
            view.MoreInLog = warnings || (errors.Count > ErrorCap) || couldNotRun
                || (compileError && errors.Count == 0);
            return view;
        }

        private static string StripBullet(string line)
        {
            return (line ?? "").StartsWith("• ", StringComparison.Ordinal)
                ? line.Substring(2) : line;
        }

        // The last two " > " segments of a path (or the whole path if fewer).
        private static string ShortPath(string path)
        {
            string[] parts = (path ?? "").Split(
                new[] { " > " }, StringSplitOptions.None);
            if (parts.Length <= 2) return path ?? "";
            return string.Join(" > ", parts.Skip(parts.Length - 2));
        }
    }
}
