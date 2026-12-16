using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    public class AppVersionTests
    {
        // Version.cs is the single source of the version; reading it here means
        // a version bump needs no test edit.
        private static string VersionFromSource()
        {
            for (var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); dir != null; dir = dir.Parent)
            {
                string file = Path.Combine(dir.FullName, "Version.cs");
                if (!File.Exists(file)) continue;
                Match m = Regex.Match(File.ReadAllText(file), "AssemblyInformationalVersion\\(\"([^\"]+)\"\\)");
                Assert.True(m.Success, "AssemblyInformationalVersion not found in " + file);
                return m.Groups[1].Value;
            }
            throw new InvalidOperationException("Version.cs not found above " + AppDomain.CurrentDomain.BaseDirectory);
        }

        [Fact]
        public void Current_matches_Version_cs() => Assert.Equal(VersionFromSource(), AppVersion.Current);
    }
}
