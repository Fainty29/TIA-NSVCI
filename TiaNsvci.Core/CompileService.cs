using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

namespace TiaNsvci
{
    public class CompileMessage
    {
        public string Path { get; set; }          // e.g. "PLC_1 > Program blocks > 30_Module > SealV2"
        public string State { get; set; }         // Success / Information / Warning / Error
        public string Description { get; set; }
    }

    public class CompileOutcome
    {
        public string State { get; set; }         // overall state, "Unknown" if not run
        public int ErrorCount { get; set; } = -1; // -1 = compile could not run
        public int WarningCount { get; set; } = -1;
        public string Failure { get; set; }       // exception text if not run
        public List<CompileMessage> Messages { get; } = new List<CompileMessage>();

        // Timing spike: how long the compile call itself took vs. how long it
        // took to read out (traverse) the message tree over Openness COM.
        // -1 = not measured (compile could not run).
        public long CompileMillis { get; set; } = -1;
        public long CollectMillis { get; set; } = -1;

        public bool Ok { get { return ErrorCount == 0; } }

        // The old one-line format, kept so the GUI texts stay unchanged.
        public string Summary
        {
            get
            {
                if (Failure != null) return Failure;
                return string.Format(Strings.Compile_Summary, ShortSummary);
            }
        }

        // Same line without the leading "Status: " label, so callers never
        // have to strip displayed text.
        public string ShortSummary
        {
            get
            {
                if (Failure != null) return Failure;
                return string.Format(Strings.Compile_ShortSummary, State, ErrorCount, WarningCount);
            }
        }
    }

    // Compiles PLC software or single blocks and returns the messages, not
    // only the counts (CompilerResult.Messages was never read before).
    public static class CompileService
    {
        // readErrors / readWarnings control whether the (expensive) message
        // tree is read out for that severity. The counts are always returned -
        // they come free off the CompilerResult. Defaults keep every existing
        // caller (and the CLI) reading everything.
        public static CompileOutcome CompilePlc(PlcSoftware plc,
            bool readErrors = true, bool readWarnings = true)
        {
            if (plc == null)
            {
                return new CompileOutcome { State = "Unknown", Failure = Strings.Compile_NoPlcConnected };
            }
            return Run(plc.GetService<ICompilable>(), Strings.Compile_ServiceUnavailable,
                readErrors, readWarnings);
        }

        // Fast feedback on just the given blocks (by name). Missing names are
        // reported as error messages. Not a substitute for CompilePlc.
        public static CompileOutcome CompileBlocks(PlcSoftware plc, IEnumerable<string> names,
            bool readErrors = true, bool readWarnings = true)
        {
            var total = new CompileOutcome
            {
                State = "Success", ErrorCount = 0, WarningCount = 0,
                CompileMillis = 0, CollectMillis = 0
            };
            foreach (string name in names)
            {
                PlcBlock block = FindBlock(plc.BlockGroup, name);
                if (block == null)
                {
                    total.ErrorCount++;
                    total.Messages.Add(new CompileMessage
                    {
                        Path = name, State = "Error",
                        Description = Strings.Compile_BlockNotFound
                    });
                    continue;
                }
                CompileOutcome one = Run(block.GetService<ICompilable>(),
                    string.Format(Strings.Compile_BlockServiceUnavailable, name),
                    readErrors, readWarnings);
                if (one.ErrorCount < 0)
                {
                    total.ErrorCount++;
                    total.Messages.Add(new CompileMessage { Path = name, State = "Error", Description = one.Failure });
                    continue;
                }
                total.ErrorCount += one.ErrorCount;
                total.WarningCount += one.WarningCount;
                if (one.CompileMillis > 0) total.CompileMillis += one.CompileMillis;
                if (one.CollectMillis > 0) total.CollectMillis += one.CollectMillis;
                total.Messages.AddRange(one.Messages);
            }
            total.State = total.ErrorCount > 0 ? "Error" : total.WarningCount > 0 ? "Warning" : "Success";
            return total;
        }

        private static CompileOutcome Run(ICompilable compiler, string missingText,
            bool readErrors, bool readWarnings)
        {
            var outcome = new CompileOutcome { State = "Unknown" };
            if (compiler == null)
            {
                outcome.Failure = missingText;
                return outcome;
            }
            try
            {
                var swCompile = Stopwatch.StartNew();
                CompilerResult result = compiler.Compile();
                swCompile.Stop();
                outcome.CompileMillis = swCompile.ElapsedMilliseconds;

                outcome.State = result.State.ToString();
                outcome.ErrorCount = result.ErrorCount;
                outcome.WarningCount = result.WarningCount;

                // The counts are free; reading out the message tree is the slow
                // part (~650 ms/message over Openness COM). Walk it only when a
                // severity the caller wants actually occurred - in the common
                // "0 errors, warnings off" case this is skipped entirely.
                bool needTraversal =
                    (readErrors && result.ErrorCount > 0)
                    || (readWarnings && result.WarningCount > 0);
                if (needTraversal)
                {
                    var swCollect = Stopwatch.StartNew();
                    Collect(result.Messages, outcome.Messages, null,
                        readErrors, readWarnings);
                    swCollect.Stop();
                    outcome.CollectMillis = swCollect.ElapsedMilliseconds;
                }
                else
                {
                    outcome.CollectMillis = 0;
                }
            }
            catch (Exception ex)
            {
                outcome.Failure = string.Format(Strings.Compile_Failed, ex.Message);
                outcome.ErrorCount = -1;
                outcome.WarningCount = -1;
            }
            return outcome;
        }

        // Keeps only the severities the caller asked for (Error / Warning);
        // Information/Success nodes are never kept (they are not shown in the
        // result or log anyway). The subtree is always recursed - errors and
        // warnings sit as siblings, so a branch cannot be pruned by state - but
        // the expensive Description is read only for a node that is kept.
        // A leaf's own Path is only the network/line ("1"), so the path is
        // built from all parent nodes: "PLC_1 > Program blocks > Group > 1".
        private static void Collect(CompilerResultMessageComposition messages,
            List<CompileMessage> into, string parentPath,
            bool readErrors, bool readWarnings)
        {
            foreach (CompilerResultMessage m in messages)
            {
                string path = string.IsNullOrEmpty(m.Path) ? parentPath
                    : string.IsNullOrEmpty(parentPath) ? m.Path
                    : parentPath + " > " + m.Path;

                bool keep =
                    (m.State == CompilerResultState.Error && readErrors)
                    || (m.State == CompilerResultState.Warning && readWarnings);
                if (keep && !string.IsNullOrEmpty(m.Description))
                {
                    into.Add(new CompileMessage
                    {
                        Path = path,
                        State = m.State.ToString(),
                        Description = m.Description
                    });
                }
                Collect(m.Messages, into, path, readErrors, readWarnings);
            }
        }

        private static PlcBlock FindBlock(PlcBlockGroup group, string name)
        {
            PlcBlock b = group.Blocks.Find(name);
            if (b != null) return b;
            foreach (PlcBlockUserGroup g in group.Groups)
            {
                b = FindBlock(g, name);
                if (b != null) return b;
            }
            return null;
        }
    }
}
