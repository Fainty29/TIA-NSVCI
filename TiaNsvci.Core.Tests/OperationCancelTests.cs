using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Siemens.Engineering.Hmi;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // Optional cancel/progress of the Core services (audit F-18 Teil 2,
    // Schritt 3). Pins the parts that run without TIA: default = old
    // behaviour, cancel only between two objects, cancel is never swallowed
    // as an HMI error, import reports instead of throwing.
    public class OperationCancelTests : IDisposable
    {
        static OperationCancelTests()
        {
            TiaApiResolver.Register();
        }

        private readonly UiCultureScope _culture = new UiCultureScope("en");
        private readonly string _dir;

        public OperationCancelTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "tmt_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            _culture.Dispose();
            StagedFile.TryDeleteDir(_dir);
        }

        // Synchronous IProgress (Progress<T> would post to a context).
        private sealed class Recorder : IProgress<OperationProgress>
        {
            public readonly List<OperationProgress> Seen = new List<OperationProgress>();
            public void Report(OperationProgress value) { Seen.Add(value); }
        }

        private static List<KeyValuePair<string, string>> Items(params string[] names)
        {
            return names.Select(n => new KeyValuePair<string, string>(n, "dir")).ToList();
        }

        // ---- BlockExporter -------------------------------------------------

        [Fact]
        public void exporter_reports_start_and_each_object_with_total()
        {
            var progress = new Recorder();
            var exporter = new BlockExporter(_dir) { Progress = progress };
            var done = new List<string>();

            exporter.ExportAll(Items("A", "B", "C"), "PHASE", (n, d) => done.Add(n));

            Assert.Equal(new[] { "A", "B", "C" }, done);
            Assert.Equal(new[] { 0, 1, 2, 3 }, progress.Seen.Select(p => p.Done));
            Assert.All(progress.Seen, p => { Assert.Equal(3, p.Total); Assert.Equal("PHASE", p.Phase); });
        }

        [Fact]
        public void exporter_without_token_and_progress_exports_everything()
        {
            var exporter = new BlockExporter(_dir);
            var done = new List<string>();
            exporter.ExportAll(Items("A", "B"), "PHASE", (n, d) => done.Add(n));
            Assert.Equal(2, done.Count);
        }

        [Fact]
        public void exporter_cancel_stops_between_two_objects()
        {
            using (var cts = new CancellationTokenSource())
            {
                var exporter = new BlockExporter(_dir) { Cancellation = cts.Token };
                var done = new List<string>();

                Assert.Throws<OperationCanceledException>(() =>
                    exporter.ExportAll(Items("A", "B", "C"), "PHASE", (n, d) =>
                    {
                        done.Add(n);
                        if (n == "B") cts.Cancel();   // during B: B still completes
                    }));

                Assert.Equal(new[] { "A", "B" }, done);
            }
        }

        // ---- HMI handlers ----------------------------------------------------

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
            public void Export(string dir, string name, Action<FileInfo> export)
            {
                ExportOne(dir, "Panel_1", () => name, export);
            }
        }

        [Fact]
        public void hmi_cancelled_before_object_does_not_touch_it()
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var h = new ProbeHandler { Cancellation = cts.Token };
                bool called = false;

                Assert.Throws<OperationCanceledException>(() =>
                    h.Export(_dir, "S1", f => called = true));

                Assert.False(called);
                Assert.Equal(0, h.ExportedCount + h.FailedCount);
            }
        }

        [Fact]
        public void hmi_reports_progress_for_exported_and_failed_objects()
        {
            var progress = new Recorder();
            var h = new ProbeHandler { Progress = progress };

            h.Export(_dir, "S1", f => File.WriteAllText(f.FullName, "<x/>"));
            h.Export(_dir, "S2", f => { throw new InvalidOperationException("boom"); });

            Assert.Equal(new[] { 1, 2 }, progress.Seen.Select(p => p.Done));
            Assert.All(progress.Seen, p => { Assert.Equal(0, p.Total); Assert.Equal("KIND", p.Phase); });
        }

        // ---- ExportService: cancel is not an HMI error -----------------------

        [Fact]
        public void hmi_kind_cancel_is_passed_on_with_partial_log()
        {
            var log = new List<string> { "exported S1" };
            string title = "TITLE_" + Guid.NewGuid().ToString("N");

            Assert.Throws<OperationCanceledException>(() =>
                ExportService.RunKind(title, "SKIP {0}", log,
                    () => { throw new OperationCanceledException(); }));

            Assert.Equal(Strings.Op_LogCancelled, log.Last());
            Assert.Contains(title, ActionLog.GetText());
        }

        [Fact]
        public void hmi_kind_error_is_still_logged_and_not_thrown()
        {
            string reason = "R_" + Guid.NewGuid().ToString("N");
            ExportService.RunKind("T", "SKIP {0}", new List<string>(),
                () => { throw new InvalidOperationException(reason); });
            Assert.Contains("SKIP " + reason, ActionLog.GetText());
        }

        // ---- ImportService ---------------------------------------------------

        private static ImportPlan Plan(int accepted, int refused)
        {
            var plan = new ImportPlan();
            for (int i = 0; i < accepted; i++)
            {
                plan.Items.Add(new ImportItem { File = "a" + i + ".xml", Kind = ImportKind.HmiScreen, Step = 6 });
            }
            for (int i = 0; i < refused; i++)
            {
                plan.Items.Add(new ImportItem { File = "r" + i + ".xml", Refused = true, Reason = "no" });
            }
            return plan;
        }

        [Fact]
        public void import_cancelled_before_start_writes_nothing_and_reports()
        {
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var service = new ImportService(null, null, _dir);

                ImportReport report = service.Execute(Plan(3, 1), cts.Token);

                Assert.True(report.Cancelled);
                Assert.Equal(3, report.NotImported);
                Assert.False(report.LockBusy);
                Assert.Equal(0, report.TotalImported + report.TotalFailed);
                string line = string.Format(Strings.Import_LogCancelled, 3);
                Assert.Equal(line, report.Log.Last());
                Assert.Contains(line, report.SummaryLines());
            }
        }

        // ---- Rollback lines (Schritt 9, transaction mode) ----------------
        // The transaction itself needs TIA (prototype P2); pinned here is what
        // the report says about it.

        [Fact]
        public void rolled_back_by_cancel_says_project_unchanged_not_partial()
        {
            var report = new ImportReport { RolledBack = true, Cancelled = true, NotImported = 3 };

            List<string> lines = report.SummaryLines();

            Assert.Contains(Strings.Import_LogRolledBackCancel, lines);
            Assert.DoesNotContain(string.Format(Strings.Import_LogCancelled, 3), lines);
        }

        [Fact]
        public void rolled_back_by_error_names_the_error()
        {
            var report = new ImportReport { RolledBack = true, RollbackError = "boom" };

            Assert.Equal(string.Format(Strings.Import_LogRolledBackError, "boom"), report.RollbackLine());
            Assert.Contains(report.RollbackLine(), report.SummaryLines());
        }

        [Fact]
        public void cancel_too_late_is_reported_and_not_a_cancel()
        {
            var report = new ImportReport { CancelTooLate = true };

            List<string> lines = report.SummaryLines();

            Assert.Contains(Strings.Import_LogCancelTooLate, lines);
            Assert.DoesNotContain(lines, l => l == Strings.Import_LogRolledBackCancel);
            Assert.False(report.Cancelled);
        }

        [Fact]
        public void import_without_token_is_not_cancelled()
        {
            // No project: HMI files are skipped (logged), nothing is cancelled.
            var progress = new Recorder();
            var service = new ImportService(null, null, _dir);

            ImportReport report = service.Execute(Plan(2, 0), progress: progress);

            Assert.False(report.Cancelled);
            Assert.DoesNotContain(report.SummaryLines(), l => l.Contains("cancelled"));
            OperationProgress last = progress.Seen.Last();
            Assert.Equal(2, last.Done);
            Assert.Equal(2, last.Total);
        }

        [Fact]
        public void progress_without_receiver_is_ignored()
        {
            OperationProgress.Report(null, "P", 1, 2);   // must not throw
        }
    }
}
