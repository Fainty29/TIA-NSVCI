using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TiaNsvci;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // ActionLog is written from the UI thread and the TIA thread at the same
    // time (audit F-18 Teil 2, Schritt 7). The log is global, so the test
    // only checks its own, uniquely marked sections and never clears.
    public class ActionLogTests
    {
        [Fact]
        public void ConcurrentSections_StayInOnePiece()
        {
            string run = Guid.NewGuid().ToString("N");
            const int threads = 4, sections = 50, linesPerSection = 5;

            var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
            {
                for (int s = 0; s < sections; s++)
                {
                    string id = run + "-" + t + "-" + s;
                    ActionLog.AddSection("title " + id,
                        Enumerable.Range(0, linesPerSection).Select(i => "line " + id + " " + i));
                    ActionLog.AddLine("single " + id);
                }
            })).ToList();
            workers.ForEach(w => w.Start());
            workers.ForEach(w => w.Join());

            List<string> lines = ActionLog.GetText().Replace("\r\n", "\n").Split('\n').ToList();
            for (int t = 0; t < threads; t++)
            {
                for (int s = 0; s < sections; s++)
                {
                    string id = run + "-" + t + "-" + s;
                    int title = lines.FindIndex(l => l.EndsWith("title " + id));
                    Assert.True(title > 0, "section missing: " + id);
                    for (int i = 0; i < linesPerSection; i++)
                    {
                        // divider after the title, then the body in order
                        Assert.Equal("line " + id + " " + i, lines[title + 2 + i]);
                    }
                    Assert.Contains(lines, l => l.EndsWith("single " + id));
                }
            }
        }
    }
}
