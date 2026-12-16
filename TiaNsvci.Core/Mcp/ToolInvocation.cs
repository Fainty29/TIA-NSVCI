using System;
using System.Collections.Generic;

namespace TiaNsvci
{
    public enum JobKind { Read, Write }

    /// <summary>A tool call translated into a child nsvci.exe run.</summary>
    public sealed class ToolInvocation
    {
        public string Tool { get; set; }
        public List<string> CliArgs { get; set; } = new List<string>();
        public JobKind Kind { get; set; }
        public bool TouchesTia { get; set; }
        /// <summary>Null for write jobs: they are never killed.</summary>
        public TimeSpan? HardTimeout { get; set; }
    }
}
