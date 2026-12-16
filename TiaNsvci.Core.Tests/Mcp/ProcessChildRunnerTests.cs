using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace TiaNsvci.Core.Tests.Mcp
{
    // Runs a real child (powershell.exe, no TIA) to prove the pipe handling.
    public class ProcessChildRunnerTests
    {
        private static readonly string PowerShell =
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

        private static Task<ChildResult> Run(string script, out IChildProcess process)
        {
            var runner = new ProcessChildRunner(PowerShell);
            process = runner.Start(new List<string> { "-NoProfile", "-Command", script }, Path.GetTempPath());
            return process.Completion;
        }

        [Fact]
        public async Task Exit_code_utf8_stdout_and_stderr_are_captured()
        {
            var r = await Run(
                "[Console]::OutputEncoding=[Text.Encoding]::UTF8; Write-Output 'ä°'; [Console]::Error.WriteLine('e'); exit 3",
                out _);
            Assert.Equal(3, r.ExitCode);
            Assert.Equal("ä°", r.Stdout.Trim());
            Assert.Equal("e", r.Stderr.Trim());
            Assert.False(r.Killed);
        }

        [Fact]
        public async Task Two_megabytes_of_stdout_do_not_deadlock()
        {
            var task = Run("[Console]::Out.Write('x' * 2097152); [Console]::Error.Write('y' * 65536)", out _);
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(60))));
            var r = await task;
            Assert.Equal(2097152, r.Stdout.Length);
            Assert.Equal(65536, r.Stderr.Length);
        }

        [Fact]
        public async Task KillTree_ends_the_child_and_marks_it_killed()
        {
            var task = Run("Start-Sleep -Seconds 60", out var process);
            await Task.Delay(500);
            process.KillTree();
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30))));
            Assert.True((await task).Killed);
        }
    }
}
