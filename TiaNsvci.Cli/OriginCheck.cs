using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering.SW;

namespace TiaNsvci.Cli
{
    // Change origin for single files without a full project export: export
    // only the named objects from TIA into a temp folder and run the same
    // 3-way classification as the GUI compare (git HEAD vs master vs TIA).
    // PLC files only; HMI files are not checked (noted in the output).
    internal static class OriginCheck
    {
        public static Dictionary<string, ChangeOrigin> ForFiles(PlcSoftware plc,
            string master, List<string> files, bool useSd, out List<string> notes)
        {
            notes = new List<string>();
            var origins = new Dictionary<string, ChangeOrigin>(StringComparer.OrdinalIgnoreCase);

            var plcFiles = files.Where(f =>
            {
                ImportKind k = ImportService.Route(f, master);
                return k == ImportKind.PlcXml || k == ImportKind.PlcScl;
            }).ToList();
            int hmi = files.Count - plcFiles.Count;
            if (hmi > 0)
            {
                notes.Add(string.Format(Strings.Cli_OriginNonPlcSkipped, hmi));
            }
            if (plcFiles.Count == 0) return origins;

            var git = new GitService(master);
            if (!git.IsRepository())
            {
                notes.Add(Strings.Cli_OriginNotGitRepo);
                return origins;
            }

            string temp = Path.Combine(Path.GetTempPath(),
                "TiaNsvci_Origin_" + Guid.NewGuid().ToString("N"));
            try
            {
                var exporter = new BlockExporter(temp, useSd);
                var names = plcFiles.Select(f => Path.GetFileNameWithoutExtension(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                HashSet<string> found = exporter.ExportNamed(plc, names);

                foreach (string f in plcFiles)
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (!found.Contains(name))
                    {
                        origins[f] = ChangeOrigin.None;   // new in master
                        continue;
                    }
                    string projectFile = FindExported(temp, name, Path.GetExtension(f));
                    if (projectFile == null)
                    {
                        // Exported in another format (e.g. SD vs XML): cannot
                        // compare like for like -> unknown, but say so.
                        notes.Add(string.Format(Strings.Cli_OriginUnknownFormat, Path.GetFileName(f)));
                        origins[f] = ChangeOrigin.None;
                        continue;
                    }

                    var row = new CompareResult
                    {
                        RelativePath = Commands.Rel(master, f),
                        LeftFullPath = f,
                        RightFullPath = projectFile,
                        Status = CompareStatus.Modified
                    };
                    string left = FolderComparer.Normalize(FolderComparer.ReadTextFile(f));
                    string right = FolderComparer.Normalize(FolderComparer.ReadTextFile(projectFile));
                    if (left == right)
                    {
                        origins[f] = ChangeOrigin.None;   // identical: nothing to lose
                        continue;
                    }
                    CompareService.ClassifyChangeOrigin(git, row);
                    origins[f] = row.Origin;
                }
            }
            finally
            {
                CompareService.TryDeleteTempDir(temp);
            }
            return origins;
        }

        private static string FindExported(string folder, string name, string ext)
        {
            string p = Path.Combine(folder, BlockExporter.SanitizeName(name) + ext);
            return File.Exists(p) ? p : null;
        }
    }
}
