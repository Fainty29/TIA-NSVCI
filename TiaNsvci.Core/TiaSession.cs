using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

namespace TiaNsvci
{
    // A running TIA Portal instance seen before attach.
    public class TiaProcessInfo
    {
        public int Id { get; set; }
        public string ProjectPath { get; set; }   // null if none open / unreadable
    }

    // UI-free connection to one running TIA Portal: portal, open project and
    // one PLC (chosen explicitly when the project has several). Used by the
    // nsvci CLI; the GUI uses the static helpers.
    // All calls on the creating thread (Openness objects are thread-bound).
    public class TiaSession : IDisposable
    {
        public TiaPortal Portal { get; private set; }
        public Project Project { get; private set; }
        public PlcSoftware Plc { get; private set; }
        public int ProcessId { get; private set; }

        public string ProjectFile
        {
            get
            {
                try { return Project != null && Project.Path != null ? Project.Path.FullName : null; }
                catch { return null; }
            }
        }

        public static List<TiaProcessInfo> ListProcesses()
        {
            var list = new List<TiaProcessInfo>();
            foreach (TiaPortalProcess p in TiaPortal.GetProcesses())
            {
                list.Add(new TiaProcessInfo { Id = p.Id, ProjectPath = SafeProjectPath(p) });
            }
            return list;
        }

        private static string SafeProjectPath(TiaPortalProcess p)
        {
            try { return p.ProjectPath != null ? p.ProjectPath.FullName : null; }
            catch { return null; }
        }

        // Pick the process to attach to:
        //   1. exactly one process -> that one
        //   2. a process whose project file matches the hint (name or path
        //      substring, case-insensitive)
        //   3. otherwise none: the caller must decide (never guess [0]).
        public static TiaPortalProcess SelectProcess(IList<TiaPortalProcess> processes,
            string projectHint, out string error)
        {
            error = null;
            if (processes.Count == 0)
            {
                error = Strings.Tia_NoRunningTia;
                return null;
            }
            if (!string.IsNullOrWhiteSpace(projectHint))
            {
                var matches = processes.Where(p =>
                {
                    string path = SafeProjectPath(p);
                    return path != null && path.IndexOf(projectHint, StringComparison.OrdinalIgnoreCase) >= 0;
                }).ToList();
                if (matches.Count == 1) return matches[0];
                error = matches.Count == 0
                    ? string.Format(Strings.Tia_NoProcessForProject, projectHint)
                    : string.Format(Strings.Tia_MultipleProcessesMatch, projectHint);
                return null;
            }
            if (processes.Count == 1) return processes[0];
            error = Strings.Tia_MultipleProcessesSpecify;
            return null;
        }

        // Pick the process that has exactly this project file open. Used to
        // re-attach after a stale connection: a substring hint (as in
        // SelectProcess) is too loose there, and guessing a process would let
        // a following import write into another project. No match -> null.
        public static TiaPortalProcess SelectProcessByProjectFile(
            IList<TiaPortalProcess> processes, string projectFile, out string error)
        {
            error = null;
            var matches = processes
                .Where(p => SameProjectFile(SafeProjectPath(p), projectFile))
                .ToList();
            if (matches.Count == 1) return matches[0];
            error = matches.Count == 0
                ? string.Format(Strings.Tia_NoProcessForProject, projectFile)
                : string.Format(Strings.Tia_MultipleProcessesMatch, projectFile);
            return null;
        }

        // True if both paths name the same project file. Exact (normalised,
        // case-insensitive) compare, so "A.ap20" never matches "A.ap20_old".
        // Null, empty or invalid paths never match.
        public static bool SameProjectFile(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException
                || ex is PathTooLongException || ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        // plcName: which PLC to use when the project has several (exact
        // name, case-insensitive). plcForProjectFile: fallback lookup by
        // project file (machine registry) when plcName is empty. A project
        // with several PLCs and no choice is an error, never a guess.
        public static TiaSession Attach(string projectHint, out string error)
        {
            return Attach(projectHint, null, null, out error);
        }

        public static TiaSession Attach(string projectHint, string plcName,
            Func<string, string> plcForProjectFile, out string error)
        {
            IList<TiaPortalProcess> processes = TiaPortal.GetProcesses();
            TiaPortalProcess chosen = SelectProcess(processes, projectHint, out error);
            if (chosen == null) return null;

            var s = new TiaSession { ProcessId = chosen.Id };
            s.Portal = chosen.Attach();
            s.Project = s.Portal.Projects.FirstOrDefault();
            if (s.Project == null)
            {
                error = string.Format(Strings.Tia_NoProjectOpen, chosen.Id);
                s.Dispose();
                return null;
            }
            if (string.IsNullOrWhiteSpace(plcName) && plcForProjectFile != null)
            {
                plcName = plcForProjectFile(s.ProjectFile);
            }
            s.Plc = SelectPlc(FindAllPlcSoftware(s.Project), plcName, out error);
            if (s.Plc == null)
            {
                s.Dispose();
                return null;
            }
            return s;
        }

        // Every PLC software in the project, in project order: devices at
        // project level, ungrouped devices and devices in (nested) user
        // device groups; on each device the whole device-item tree (a CPU or
        // a software unit may sit below the top-level item). It used to
        // return only the FIRST PLC found among project.Devices and their
        // direct items (audit F-14).
        public static List<PlcSoftware> FindAllPlcSoftware(Project project)
        {
            var result = new List<PlcSoftware>();
            if (project == null) return result;
            foreach (Device device in AllDevices(project))
            {
                foreach (DeviceItem item in device.DeviceItems)
                {
                    CollectPlc(item, result);
                }
            }
            return result;
        }

        // Devices of the project including device groups. A device seen in
        // more than one composition is listed once (Openness objects compare
        // by identity via Equals).
        public static List<Device> AllDevices(Project project)
        {
            var devices = new List<Device>();
            if (project == null) return devices;
            AddDevices(project.Devices, devices);
            try
            {
                if (project.UngroupedDevicesGroup != null)
                    AddDevices(project.UngroupedDevicesGroup.Devices, devices);
            }
            catch (EngineeringNotSupportedException)
            {
                // No ungrouped-devices group in this project type.
            }
            foreach (DeviceUserGroup group in project.DeviceGroups)
            {
                AddGroup(group, devices);
            }
            return devices;
        }

        private static void AddGroup(DeviceUserGroup group, List<Device> devices)
        {
            AddDevices(group.Devices, devices);
            foreach (DeviceUserGroup sub in group.Groups)
            {
                AddGroup(sub, devices);
            }
        }

        private static void AddDevices(IEnumerable<Device> source, List<Device> devices)
        {
            foreach (Device d in source)
            {
                if (!devices.Contains(d)) devices.Add(d);
            }
        }

        private static void CollectPlc(DeviceItem item, List<PlcSoftware> result)
        {
            SoftwareContainer container = item.GetService<SoftwareContainer>();
            if (container != null && container.Software is PlcSoftware plc
                && !result.Contains(plc))
            {
                result.Add(plc);
            }
            foreach (DeviceItem sub in item.DeviceItems)
            {
                CollectPlc(sub, result);
            }
        }

        // Pick the PLC: the named one, else the only one. Several PLCs and no
        // name -> error listing the names (no arbitrary first PLC).
        public static PlcSoftware SelectPlc(IList<PlcSoftware> plcs, string plcName,
            out string error)
        {
            var names = plcs.Select(p => p.Name).ToList();
            int index = SelectPlcIndex(names, plcName, out error);
            return index < 0 ? null : plcs[index];
        }

        // TIA-free part of SelectPlc (unit-tested).
        public static int SelectPlcIndex(IList<string> names, string plcName, out string error)
        {
            error = null;
            if (names.Count == 0)
            {
                error = Strings.Tia_NoPlcInProject;
                return -1;
            }
            if (!string.IsNullOrWhiteSpace(plcName))
            {
                for (int i = 0; i < names.Count; i++)
                {
                    if (string.Equals(names[i], plcName.Trim(), StringComparison.OrdinalIgnoreCase))
                        return i;
                }
                error = string.Format(Strings.Tia_PlcNotFound, plcName, string.Join(", ", names));
                return -1;
            }
            if (names.Count == 1) return 0;
            error = string.Format(Strings.Tia_MultiplePlcs, names.Count, string.Join(", ", names));
            return -1;
        }

        // Facts that explain a failed connect (DLL version, TIA processes).
        public static string BuildConnectionDiagnostics()
        {
            var sb = new StringBuilder();
            sb.AppendLine(TiaApiResolver.DescribeSelection());
            try
            {
                var engAsm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "Siemens.Engineering");
                if (engAsm != null)
                {
                    sb.AppendLine(Strings.Tia_Diag_Loaded);
                    sb.AppendLine("  " + string.Format(Strings.Tia_Diag_Version, engAsm.GetName().Version));
                    sb.AppendLine("  " + string.Format(Strings.Tia_Diag_Path, engAsm.Location));
                }
                else
                {
                    sb.AppendLine(Strings.Tia_Diag_NotLoaded);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine(string.Format(Strings.Tia_Diag_AssemblyError, ex.Message));
            }
            try
            {
                var winProcs = System.Diagnostics.Process.GetProcessesByName("Siemens.Automation.Portal");
                sb.AppendLine("");
                sb.AppendLine(string.Format(Strings.Tia_Diag_WinProcesses, winProcs.Length));
                if (winProcs.Length > 0)
                {
                    sb.AppendLine(Strings.Tia_Diag_VersionMismatch);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine(string.Format(Strings.Tia_Diag_ProcessCheckError, ex.Message));
            }
            return sb.ToString().TrimEnd();
        }

        // Detach only; never closes the user's TIA or project.
        public void Dispose()
        {
            if (Portal != null)
            {
                try { Portal.Dispose(); } catch { }
                Portal = null;
            }
        }
    }
}
