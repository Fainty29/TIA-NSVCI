using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace TiaNsvci
{
    // Interprets BlockExporter skip reasons for the UI. When TIA refuses to
    // export program blocks because a licence is missing, Openness reports e.g.
    // "...Necessary license 'STEP 7 Professional' is missing." The status line
    // used to summarise every skip vaguely as "(inconsistent?)", which hid this
    // actionable cause (seen on a V21 VM without STEP 7 Professional). Surface
    // the real licence instead.
    public static class ExportSkipReason
    {
        private static readonly Regex License =
            new Regex(@"Necessary license '([^']+)' is missing",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // The missing licence product name (e.g. "STEP 7 Professional") if any
        // skip reason is a licensing failure, else null. First match wins.
        public static string MissingLicense(IEnumerable<string> skipReasons)
        {
            if (skipReasons == null) return null;
            foreach (string reason in skipReasons)
            {
                if (string.IsNullOrEmpty(reason)) continue;
                Match m = License.Match(reason);
                if (m.Success) return m.Groups[1].Value;
            }
            return null;
        }
    }
}
