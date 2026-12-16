using System;

namespace TiaNsvci
{
    // Envelope every MCP tool call returns: exit code, meaning, output, trimmed stderr, hint.
    public sealed class ToolResult
    {
        internal const int StderrLimit = 4096;
        private const int OutputTextLimit = 16384;
        private const string Ellipsis = "…";

        public const string RefusedHint =
            "A guard stopped this (lock held by the GUI or another nsvci, or master edits TIA does not have). " +
            "Overriding needs the user in the GUI or `nsvci … --force-origin`.";
        public const string NoConnectionHint =
            "No TIA Portal with an open project found – ask the user to open TIA/the project.";

        public Obj Body { get; private set; }
        public bool IsError { get; private set; }

        private ToolResult(Obj body, bool isError)
        {
            Body = body;
            IsError = isError;
        }

        public static ToolResult FromChild(ChildResult r, long durationMs)
        {
            string stdout = r.Stdout ?? string.Empty;
            string meaning = MeaningOf(r.ExitCode);
            object output = null;
            string outputText = null;
            if (stdout.Trim().Length == 0)
            {
                meaning = "crashed";
            }
            else
            {
                try { output = JsonRead.Parse(stdout); }
                catch (FormatException)
                {
                    outputText = Trim(stdout, OutputTextLimit);
                    meaning = "crashed";
                }
            }
            if (r.TimedOut || r.Killed) meaning = "timeout";

            var body = new Obj()
                .Add("exitCode", r.ExitCode)
                .Add("meaning", meaning)
                .Add("durationMs", durationMs);
            if (output != null) body.Add("output", output);
            if (outputText != null) body.Add("outputText", outputText);
            if (!string.IsNullOrEmpty(r.Stderr)) body.Add("stderr", Trim(r.Stderr, StderrLimit));
            if (meaning == "refused") body.Add("hint", RefusedHint);
            else if (meaning == "noConnection") body.Add("hint", NoConnectionHint);

            bool isError = !(meaning == "ok" || meaning == "refused");
            return new ToolResult(body, isError);
        }

        public static ToolResult Running(string jobId, string tool, long elapsedMs)
        {
            var body = new Obj()
                .Add("meaning", "running")
                .Add("jobId", jobId)
                .Add("tool", tool)
                .Add("elapsedMs", elapsedMs)
                .Add("hint", "Still running. Call nsvci_job with this jobId to wait for the result.");
            return new ToolResult(body, false);
        }

        public static ToolResult Refused(string message, string hint)
        {
            return Simple(2, "refused", message, hint, false);
        }

        public static ToolResult Usage(string message, string hint)
        {
            return Simple(4, "usage", message, hint, true);
        }

        public static ToolResult Ok(Obj output)
        {
            return new ToolResult(new Obj().Add("exitCode", 0).Add("meaning", "ok").Add("output", output), false);
        }

        public static ToolResult Errors(string message)
        {
            return Simple(1, "errors", message, null, true);
        }

        public Obj ToCallResult()
        {
            var block = new Obj().Add("type", "text").Add("text", Json.Write(Body, false));
            return new Obj()
                .Add("content", new object[] { block })
                .Add("isError", IsError);
        }

        private static ToolResult Simple(int exitCode, string meaning, string message, string hint, bool isError)
        {
            var body = new Obj()
                .Add("exitCode", exitCode)
                .Add("meaning", meaning)
                .Add("output", new Obj().Add("message", message));
            if (hint != null) body.Add("hint", hint);
            return new ToolResult(body, isError);
        }

        private static string MeaningOf(int exitCode)
        {
            switch (exitCode)
            {
                case 0: return "ok";
                case 1: return "errors";
                case 2: return "refused";
                case 3: return "noConnection";
                case 4: return "usage";
                default: return "crashed";
            }
        }

        internal static string Trim(string s, int limit)
        {
            return s.Length <= limit ? s : s.Substring(0, limit) + Ellipsis;
        }
    }
}
