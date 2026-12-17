using System;
using System.Collections.Generic;
using System.Text;

namespace TiaNsvci
{
    // Session-wide log of what the tool did: exports, compares, imports.
    // Held in memory only - never auto-saved. The user can view it in a
    // window and optionally open it in their external editor on demand.
    public static class ActionLog
    {
        private static readonly StringBuilder _log = new StringBuilder();

        // Written from the UI thread and, since the TIA thread (audit F-18
        // Teil 2), from the Core services running there; a section stays in
        // one piece.
        private static readonly object _gate = new object();

        // Append a titled section (e.g. one export run) to the log.
        public static void AddSection(string title, IEnumerable<string> lines)
        {
            // Materialise first: the caller's list must not be enumerated
            // inside the lock.
            List<string> body = lines != null ? new List<string>(lines) : null;
            lock (_gate)
            {
                AppendSection(title, body);
            }
        }

        private static void AppendSection(string title, List<string> lines)
        {
            _log.AppendLine("==============================================");
            _log.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                + "  -  " + title);
            _log.AppendLine("==============================================");

            if (lines != null)
            {
                foreach (string line in lines)
                {
                    _log.AppendLine(line);
                }
            }
            _log.AppendLine();
        }

        // Append a single line (e.g. a quick note).
        public static void AddLine(string line)
        {
            lock (_gate)
            {
                _log.AppendLine(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
            }
        }

        // The whole log so far.
        public static string GetText()
        {
            lock (_gate)
            {
                return _log.Length == 0
                    ? Strings.ActionLog_Empty
                    : _log.ToString();
            }
        }

        // The log with the NEWEST sections first. Each section stays intact
        // and readable (title on top, its lines below); only the ORDER of the
        // sections is reversed, so the latest action is shown at the top.
        // Single lines added via AddLine that sit between sections travel with
        // the section block above them.
        public static string GetTextNewestFirst()
        {
            string text;
            lock (_gate)
            {
                if (_log.Length == 0)
                {
                    return Strings.ActionLog_Empty;
                }
                text = _log.ToString();
            }

            const string divider =
                "==============================================";

            string[] rawLines = text.Replace("\r\n", "\n").Split('\n');

            // Re-group into blocks. A new block starts at each divider line.
            // The divider appears as: divider / title / divider / body...
            var blocks = new List<List<string>>();
            List<string> current = null;

            for (int i = 0; i < rawLines.Length; i++)
            {
                bool startsSection = rawLines[i] == divider
                    && i + 2 < rawLines.Length
                    && rawLines[i + 2] == divider;

                if (startsSection)
                {
                    if (current != null) blocks.Add(current);
                    current = new List<string>();
                }

                if (current == null)
                {
                    // Anything before the first section (rare) is its own block.
                    current = new List<string>();
                }
                current.Add(rawLines[i]);
            }
            if (current != null) blocks.Add(current);

            blocks.Reverse();

            var sb = new StringBuilder();
            foreach (var block in blocks)
            {
                foreach (string line in block)
                {
                    sb.AppendLine(line);
                }
            }

            return sb.ToString();
        }

        public static void Clear()
        {
            lock (_gate)
            {
                _log.Clear();
            }
        }
    }
}