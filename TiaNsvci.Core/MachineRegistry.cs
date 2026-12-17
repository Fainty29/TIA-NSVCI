using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TiaNsvci
{
    // One known machine (= one TIA project / one variant of the series
    // machine). The stable Id - NOT the project file name - is what mappings
    // and records reference long-term: file names get renamed or copied,
    // ids don't. The project file name is kept as the current matching hint
    // and as display information.
    public class MachineEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ProjectFileName { get; set; }
        public string Branch { get; set; }
        public string ArchivePath { get; set; }

        // Master folder for this machine's project family. Different,
        // unrelated machines each get their own master (own Git repo);
        // resolving it from the open project removes the need to manually
        // re-point the global master path when switching between machines.
        public string MasterRootPath { get; set; }

        // PLC used for this machine when the project holds several (audit
        // F-14). Null = not chosen yet; a project with one PLC never needs it.
        public string PlcName { get; set; }
    }

    // Central registry of all machines, stored as JSON next to the exe
    // (TiaNsvci.machines.json). Replaces the two loose
    // project->branch / project->archive maps with one coherent model.
    public class MachineRegistry
    {
        public int SchemaVersion { get; set; }
        public List<MachineEntry> Machines { get; set; }

        private static string RegistryFilePath
        {
            get
            {
                return Path.Combine(AppPaths.DataDir,
                    "TiaNsvci.machines.json");
            }
        }

        // Load the registry. If no registry file exists yet, migrate the
        // legacy maps from AppSettings (project->branch, project->archive)
        // into machine entries once, and save the result.
        public static MachineRegistry LoadOrMigrate(AppSettings legacy)
        {
            AppPaths.EnsureMigrated();

            try
            {
                if (File.Exists(RegistryFilePath))
                {
                    var ser = new DataContractJsonSerializer(
                        typeof(MachineRegistry));
                    using (var fs = File.OpenRead(RegistryFilePath))
                    {
                        var loaded = (MachineRegistry)ser.ReadObject(fs);
                        loaded.Normalize();
                        return loaded;
                    }
                }
            }
            catch
            {
                // Unreadable registry: fall through and rebuild from legacy.
                // The broken file is left on disk for manual inspection; the
                // next Save() overwrites it.
            }

            var registry = new MachineRegistry();
            registry.Normalize();

            // One-time migration from the legacy settings maps.
            if (legacy != null)
            {
                var names = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                if (legacy.ProjectBranchMap != null)
                {
                    foreach (var k in legacy.ProjectBranchMap.Keys)
                        names.Add(k);
                }
                if (legacy.ProjectArchivePathMap != null)
                {
                    foreach (var k in legacy.ProjectArchivePathMap.Keys)
                        names.Add(k);
                }

                foreach (string projName in names)
                {
                    var entry = registry.GetOrCreateForProject(projName);

                    string branch;
                    if (legacy.ProjectBranchMap != null
                        && legacy.ProjectBranchMap.TryGetValue(projName,
                            out branch))
                    {
                        entry.Branch = branch;
                    }

                    string archive;
                    if (legacy.ProjectArchivePathMap != null
                        && legacy.ProjectArchivePathMap.TryGetValue(projName,
                            out archive))
                    {
                        entry.ArchivePath = archive;
                    }
                }

                if (names.Count > 0)
                {
                    registry.Save();
                }
            }

            return registry;
        }

        public void Save()
        {
            try
            {
                Normalize();
                var ser = new DataContractJsonSerializer(
                    typeof(MachineRegistry));
                using (var fs = File.Create(RegistryFilePath))
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(
                    fs, Encoding.UTF8, true, true, "  "))
                {
                    ser.WriteObject(writer, this);
                    writer.Flush();
                }
            }
            catch
            {
                // Non-fatal: the registry lives in memory for this session.
            }
        }

        // Find the machine whose ProjectFileName matches (case-insensitive).
        // Returns null if unknown.
        public MachineEntry FindByProjectFile(string projectFileName)
        {
            if (string.IsNullOrEmpty(projectFileName)) return null;

            foreach (var m in Machines)
            {
                if (string.Equals(m.ProjectFileName, projectFileName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return m;
                }
            }
            return null;
        }

        // Find or create the machine entry for a project file. New entries
        // get a fresh stable Id and the file name (without extension) as
        // display name.
        public MachineEntry GetOrCreateForProject(string projectFileName)
        {
            var existing = FindByProjectFile(projectFileName);
            if (existing != null) return existing;

            var entry = new MachineEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = Path.GetFileNameWithoutExtension(projectFileName),
                ProjectFileName = projectFileName
            };
            Machines.Add(entry);
            return entry;
        }

        // JSON deserialization skips property initializers (uninitialized
        // object), so anything can be null after ReadObject - repair here.
        private void Normalize()
        {
            if (Machines == null)
            {
                Machines = new List<MachineEntry>();
            }
            if (SchemaVersion <= 0)
            {
                SchemaVersion = 1;
            }

            foreach (var m in Machines)
            {
                if (string.IsNullOrEmpty(m.Id))
                {
                    m.Id = Guid.NewGuid().ToString("N");
                }
            }
        }
    }
}