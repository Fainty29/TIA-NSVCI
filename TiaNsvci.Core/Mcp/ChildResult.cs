namespace TiaNsvci
{
    // What a finished child nsvci.exe process left behind.
    public sealed class ChildResult
    {
        public int ExitCode { get; set; }
        public string Stdout { get; set; }
        public string Stderr { get; set; }
        public bool Killed { get; set; }
        public bool TimedOut { get; set; }
    }
}
