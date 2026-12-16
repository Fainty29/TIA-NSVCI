using System;
using System.Collections.Generic;
using Xunit;

namespace TiaNsvci
{
    public class FolderComparerStatusTextTests
    {
        [Fact]
        public void StatusText_is_projection_of_status()
        {
            var seen = new Dictionary<string, string>();
            foreach (CompareStatus status in Enum.GetValues(typeof(CompareStatus)))
            {
                // Origin only matters for Modified; other statuses ignore it.
                var origins = status == CompareStatus.Modified
                    ? (ChangeOrigin[])Enum.GetValues(typeof(ChangeOrigin))
                    : new[] { ChangeOrigin.None };
                foreach (var origin in origins)
                {
                    string key = status + "/" + origin;
                    string text = new CompareResult { Status = status, Origin = origin }.StatusText;
                    Assert.False(string.IsNullOrWhiteSpace(text), key);
                    Assert.False(seen.TryGetValue(text, out var other),
                        key + " has the same text as " + other);
                    seen[text] = key;
                }
            }
        }

        [Fact]
        public void CompileOutcome_ShortSummary_is_summary_without_status_prefix()
        {
            var ok = new CompileOutcome { State = "Success", ErrorCount = 0, WarningCount = 2 };
            Assert.Equal("Status: " + ok.ShortSummary, ok.Summary);
            Assert.DoesNotContain("Status:", ok.ShortSummary);

            var failed = new CompileOutcome { Failure = "boom" };
            Assert.Equal("boom", failed.ShortSummary);
            Assert.Equal("boom", failed.Summary);
        }
    }
}
