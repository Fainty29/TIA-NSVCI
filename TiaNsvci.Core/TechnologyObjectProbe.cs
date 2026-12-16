using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;

namespace TiaNsvci
{
    // One-off DIAGNOSTIC probe: answers "can Openness export Technology
    // Objects (TOs) or their technology DBs?" for the EXACT TIA version and
    // Siemens.Engineering.dll this machine runs against.
    //
    // Why reflection-heavy: the public Openness object model around technology
    // objects differs between V18/V19/V20 builds, and a missing member would be
    // a COMPILE error if referenced directly. So we discover members at runtime
    // and probe actual Export()/GenerateSource() behavior on candidate blocks,
    // writing a plain-text report. Nothing here mutates the project; export
    // attempts go to a throwaway temp folder that is deleted afterwards.
    public static class TechnologyObjectProbe
    {
        // Runtime type names we consider "ordinary" program blocks. Anything
        // else that shows up gets highlighted as a candidate worth a look.
        private static readonly HashSet<string> OrdinaryBlockTypes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "OB", "FB", "FC", "GlobalDB", "ArrayDB"
            };

        public static List<string> Run(PlcSoftware plc)
        {
            var log = new List<string>();
            log.Add(Strings.ToProbe_Title);
            log.Add(string.Format(Strings.Probe_Time, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            AddLines(log, Strings.ToProbe_Purpose);
            log.Add("");

            if (plc == null)
            {
                log.Add(Strings.ToProbe_NoPlc);
                return log;
            }

            ReportEngineeringVersion(log);
            ReportPlcSoftwareMembers(log, plc);
            ReportModifiedDateSupport(log, plc);

            var candidates = new List<PlcBlock>();
            ScanBlockTree(log, plc, candidates);

            ProbeExport(log, plc, candidates);

            log.Add("");
            log.Add(Strings.Probe_Conclusion);
            if (candidates.Count == 0)
            {
                AddLines(log, Strings.ToProbe_ConclusionNone);
            }
            else
            {
                AddLines(log, Strings.ToProbe_ConclusionFound);
            }

            return log;
        }

        // Adds a multi-line resource text as one log entry per line.
        private static void AddLines(List<string> log, string text)
        {
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                log.Add(line);
            }
        }

        // ---------------------------------------------------------------
        // Which Siemens.Engineering.dll are we actually bound to?
        // ---------------------------------------------------------------
        private static void ReportEngineeringVersion(List<string> log)
        {
            log.Add(Strings.ToProbe_AssemblyHeader);
            try
            {
                Assembly asm = typeof(PlcSoftware).Assembly;
                log.Add(string.Format(Strings.ToProbe_AssemblyName,
                    asm.GetName().Name, asm.GetName().Version));
                log.Add(string.Format(Strings.ToProbe_AssemblyPath, asm.Location));
            }
            catch (Exception ex)
            {
                log.Add("  " + string.Format(Strings.ToProbe_VersionUnknown, ex.Message));
            }
            log.Add("");
        }

        // ---------------------------------------------------------------
        // Dump every public property on PlcSoftware. This is the decisive
        // discovery step: if a technology-object collection exists in this
        // API version, it shows up here (e.g. a member whose name/type
        // mentions "Technolog").
        // ---------------------------------------------------------------
        private static void ReportPlcSoftwareMembers(List<string> log, PlcSoftware plc)
        {
            log.Add(Strings.ToProbe_MembersHeader);
            log.Add(Strings.ToProbe_MembersSearch);
            try
            {
                PropertyInfo[] props = plc.GetType().GetProperties(
                    BindingFlags.Public | BindingFlags.Instance);
                Array.Sort(props, delegate (PropertyInfo a, PropertyInfo b)
                {
                    return string.Compare(a.Name, b.Name, StringComparison.Ordinal);
                });

                foreach (PropertyInfo p in props)
                {
                    string line = "   " + p.Name + " : "
                        + FriendlyTypeName(p.PropertyType);

                    bool interesting =
                        Contains(p.Name, "Technolog")
                        || Contains(FriendlyTypeName(p.PropertyType), "Technolog");
                    if (interesting)
                    {
                        line += "   " + Strings.ToProbe_Candidate;
                    }
                    log.Add(line);
                }
            }
            catch (Exception ex)
            {
                log.Add("  " + string.Format(Strings.ToProbe_PropertiesUnreadable, ex.Message));
            }
            log.Add("");
        }

        // ---------------------------------------------------------------
        // Does this API version expose a usable block ModifiedDate? This is
        // what the incremental Project<->Master compare relies on to skip
        // re-exporting unchanged blocks. Samples a handful of blocks and
        // reports whether the attribute reads back as a DateTime.
        // ---------------------------------------------------------------
        private static void ReportModifiedDateSupport(List<string> log, PlcSoftware plc)
        {
            log.Add(Strings.ToProbe_ModifiedHeader);
            int ok = 0, fail = 0, sampled = 0;
            try
            {
                var sample = new List<PlcBlock>();
                CollectSome(plc.BlockGroup, sample, 5);
                foreach (PlcBlock b in sample)
                {
                    sampled++;
                    try
                    {
                        object v = b.GetAttribute("ModifiedDate");
                        if (v is DateTime)
                        {
                            ok++;
                            log.Add("   " + b.Name + " : "
                                + ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss"));
                        }
                        else
                        {
                            fail++;
                            log.Add("   " + b.Name + " : " + string.Format(Strings.ToProbe_NotDateTime,
                                v == null ? "null" : v.GetType().Name));
                        }
                    }
                    catch (Exception ex)
                    {
                        fail++;
                        log.Add("   " + b.Name + " : " + string.Format(Strings.Probe_ErrorDetail, ShortMsg(ex)));
                    }
                }
            }
            catch (Exception ex)
            {
                log.Add("  " + string.Format(Strings.ToProbe_SampleFailed, ex.Message));
            }

            if (sampled == 0)
            {
                log.Add("  " + Strings.ToProbe_NoBlocksToCheck);
            }
            else if (fail == 0)
            {
                log.Add(Strings.ToProbe_ModifiedOk);
            }
            else
            {
                AddLines(log, Strings.ToProbe_ModifiedPartial);
            }
            log.Add("");
        }

        private static void CollectSome(PlcBlockGroup group,
            List<PlcBlock> into, int max)
        {
            foreach (PlcBlock b in group.Blocks)
            {
                if (into.Count >= max) return;
                into.Add(b);
            }
            foreach (PlcBlockGroup sub in group.Groups)
            {
                if (into.Count >= max) return;
                CollectSome(sub, into, max);
            }
        }

        // ---------------------------------------------------------------
        // Walk the program-block tree and tally block runtime types. Any
        // block whose type is not an ordinary program block, and any DB
        // whose "InstanceOfName" looks like a TO (TO_*, PID_*, ...), is
        // collected as an export candidate.
        // ---------------------------------------------------------------
        private static void ScanBlockTree(List<string> log, PlcSoftware plc,
            List<PlcBlock> candidates)
        {
            log.Add(Strings.ToProbe_ScanHeader);
            var typeTally = new Dictionary<string, int>(StringComparer.Ordinal);
            int total = 0;

            try
            {
                WalkGroup(plc.BlockGroup, typeTally, candidates, ref total);
            }
            catch (Exception ex)
            {
                log.Add("  " + string.Format(Strings.ToProbe_ScanAborted, ex.Message));
            }

            log.Add(string.Format(Strings.ToProbe_BlocksTotal, total));
            var keys = new List<string>(typeTally.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (string k in keys)
            {
                log.Add("   " + k + " : " + typeTally[k]);
            }

            log.Add(string.Format(Strings.ToProbe_CandidateCount, candidates.Count));
            foreach (PlcBlock b in candidates)
            {
                log.Add("   " + string.Format(Strings.ToProbe_CandidateLine,
                    b.Name, b.GetType().Name, SafeInstanceOf(b)));
            }
            log.Add("");
        }

        private static void WalkGroup(PlcBlockGroup group,
            Dictionary<string, int> tally, List<PlcBlock> candidates, ref int total)
        {
            foreach (PlcBlock block in group.Blocks)
            {
                total++;
                string typeName = block.GetType().Name;
                if (tally.ContainsKey(typeName)) tally[typeName]++;
                else tally[typeName] = 1;

                if (IsTechnologyCandidate(block, typeName))
                {
                    candidates.Add(block);
                }
            }

            foreach (PlcBlockGroup sub in group.Groups)
            {
                WalkGroup(sub, tally, candidates, ref total);
            }
        }

        private static bool IsTechnologyCandidate(PlcBlock block, string typeName)
        {
            // (a) runtime type itself mentions "Technolog"
            if (Contains(typeName, "Technolog")) return true;

            // (b) an instance DB that is the data block of a known TO type
            string instOf = SafeInstanceOf(block);
            if (instOf != null)
            {
                if (instOf.StartsWith("TO_", StringComparison.OrdinalIgnoreCase)
                    || Contains(instOf, "PID")
                    || Contains(instOf, "Axis")
                    || Contains(instOf, "Technolog"))
                {
                    return true;
                }
            }

            // (c) anything whose type is not an ordinary program block and is
            //     also not a plain InstanceDB (those are normal FB instances).
            if (!OrdinaryBlockTypes.Contains(typeName)
                && !typeName.Equals("InstanceDB", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        // ---------------------------------------------------------------
        // The actual behavior test: for each candidate, try the two export
        // paths the tool uses (Export -> XML, GenerateSource -> .scl) into a
        // throwaway temp folder and record exactly what happens.
        // ---------------------------------------------------------------
        private static void ProbeExport(List<string> log, PlcSoftware plc,
            List<PlcBlock> candidates)
        {
            log.Add(Strings.ToProbe_ExportHeader);
            if (candidates.Count == 0)
            {
                log.Add("  " + Strings.ToProbe_NoCandidates);
                log.Add("");
                return;
            }

            string tempRoot = Path.Combine(Path.GetTempPath(),
                "TiaNsvci_TOProbe_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            try
            {
                // Limit to a handful so the probe stays quick even on big PLCs.
                int max = candidates.Count < 8 ? candidates.Count : 8;
                for (int i = 0; i < max; i++)
                {
                    PlcBlock b = candidates[i];
                    log.Add(string.Format(Strings.ToProbe_CandidateName, b.Name, b.GetType().Name));

                    // Export -> XML
                    try
                    {
                        string xml = Path.Combine(tempRoot,
                            Sanitize(b.Name) + ".xml");
                        b.Export(new FileInfo(xml), ExportOptions.WithDefaults);
                        long size = File.Exists(xml) ? new FileInfo(xml).Length : 0;
                        log.Add("   " + string.Format(Strings.ToProbe_ExportXmlOk, size));
                    }
                    catch (Exception ex)
                    {
                        log.Add("   " + string.Format(Strings.ToProbe_ExportXmlFailed, ShortMsg(ex)));
                    }

                    // GenerateSource -> .scl (only meaningful for text blocks,
                    // but we test it to document the exact refusal message)
                    try
                    {
                        string scl = Path.Combine(tempRoot,
                            Sanitize(b.Name) + ".scl");
                        plc.ExternalSourceGroup.GenerateSource(
                            new[] { b }, new FileInfo(scl), GenerateOptions.None);
                        long size = File.Exists(scl) ? new FileInfo(scl).Length : 0;
                        log.Add("   " + string.Format(Strings.ToProbe_GenerateSclOk, size));
                    }
                    catch (Exception ex)
                    {
                        log.Add("   " + string.Format(Strings.ToProbe_GenerateSclFailed, ShortMsg(ex)));
                    }
                }

                if (candidates.Count > max)
                {
                    log.Add("  " + string.Format(Strings.ToProbe_MoreCandidates,
                        candidates.Count - max));
                }
            }
            finally
            {
                TryDeleteDir(tempRoot);
            }
            log.Add("");
        }

        // ------------------------- helpers -------------------------

        private static string SafeInstanceOf(PlcBlock block)
        {
            // InstanceDBs expose which FB/TO they are an instance of. Read it
            // defensively via GetAttribute so this works across API versions.
            try
            {
                object v = block.GetAttribute("InstanceOfName");
                return v != null ? v.ToString() : null;
            }
            catch
            {
                return null;
            }
        }

        private static string FriendlyTypeName(Type t)
        {
            if (t == null) return "?";
            return t.Name;
        }

        private static bool Contains(string haystack, string needle)
        {
            return haystack != null
                && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ShortMsg(Exception ex)
        {
            string m = ex.Message;
            if (m == null) return ex.GetType().Name;
            m = m.Replace("\r", " ").Replace("\n", " ");
            if (m.Length > 200) m = m.Substring(0, 200) + " ...";
            return ex.GetType().Name + ": " + m;
        }

        private static string Sanitize(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return name;
        }

        private static void TryDeleteDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
                // Temp cleanup is best-effort; TempCleaner handles leftovers.
            }
        }
    }
}
