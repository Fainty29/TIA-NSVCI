using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;

namespace TiaNsvci
{
    // Outcome of TiaConnection.Reattach.
    public enum ReattachStatus
    {
        Reattached,   // same project and PLC again; references swapped
        NoProcesses,  // no TIA running
        NoProject,    // attached, but TIA has no project open
        Refused       // not the same project/PLC (or ambiguous); Message says why
    }

    public sealed class ReattachResult
    {
        public ReattachStatus Status { get; set; }
        public string Message { get; set; }
        public string ProjectName { get; set; }
    }

    // Immutable copy of the connection state for readers that must not touch
    // Openness (status, branch/master lookups; later other threads). It is
    // the last known state, not a liveness check: after TIA died it still
    // names the project until a reconnect or a new connect replaces it.
    public sealed class ConnectionSnapshot
    {
        public static readonly ConnectionSnapshot None = new ConnectionSnapshot(0, false, null, null, null);

        public ConnectionSnapshot(int generation, bool isConnected,
            string projectName, string projectFile, string plcName)
        {
            Generation = generation;
            IsConnected = isConnected;
            ProjectName = projectName;
            ProjectFile = projectFile;
            PlcName = plcName;
        }

        public int Generation { get; private set; }
        public bool IsConnected { get; private set; }

        // Project open in TIA at the last load - also when no PLC could be
        // chosen (branch and master assignment work without a PLC).
        public string ProjectName { get; private set; }
        public string ProjectFile { get; private set; }

        // PLC in use; null while none is chosen.
        public string PlcName { get; private set; }
    }

    // The GUI's one TIA connection: portal, PLC, project file and PLC name in
    // one owner instead of four MainWindow fields (audit F-08, Stufe 2).
    // Generation increases with every attach, so later steps can tell
    // results of an old connection apart (F-18, Teil 2).
    //
    // Not thread-safe; Openness objects are used on the creating thread only.
    // With an owner (TiaWorker), Portal and Plc may only be read on its
    // thread - anything else throws instead of silently calling Openness
    // across threads (F-18 Teil 2, Schritt 6). Readers elsewhere use
    // Snapshot. The UI-free selection rules stay in TiaSession (shared with
    // the CLI).
    public sealed class TiaConnection
    {
        private readonly TiaWorker _owner;
        private TiaPortal _portal;
        private PlcSoftware _plc;

        // Set when TIA disposed the attached portal (TIA closed or crashed;
        // audit F-18 Teil 2, Schritt 10). The event may arrive on another
        // thread (Siemens readme), so it only sets this flag; readable from
        // any thread. Cleared by the next attach.
        private volatile bool _lost;

        public TiaConnection()
            : this(null)
        {
        }

        public TiaConnection(TiaWorker owner)
        {
            _owner = owner;
            Snapshot = ConnectionSnapshot.None;
        }

        public TiaPortal Portal
        {
            get { Verify(); return _portal; }
            private set { _portal = value; }
        }

        public PlcSoftware Plc
        {
            get { Verify(); return _plc; }
            private set { _plc = value; }
        }

        private void Verify()
        {
            if (_owner != null) _owner.VerifyAccess();
        }

        // Project file of the last successful load. A stale connection may
        // only be re-attached to this exact project, never to whatever TIA
        // instance happens to be first (audit F-01).
        public string ProjectFile { get; private set; }

        // PLC of the current connection; a reconnect must find the same one
        // (audit F-14).
        public string PlcName { get; private set; }

        public int Generation { get; private set; }

        // Rebuilt on every change; never null.
        public ConnectionSnapshot Snapshot { get; private set; }

        // Project seen at the last load (see ConnectionSnapshot.ProjectFile);
        // unlike ProjectFile also set when no PLC was chosen.
        private string _openProjectName;
        private string _openProjectFile;

        // Attach to the instance with this PID (chosen from
        // TiaSession.ListProcesses).
        // False if it is gone in the meantime.
        public bool AttachById(int processId)
        {
            Verify();
            TiaPortalProcess process = TiaPortal.GetProcesses()
                .FirstOrDefault(p => p.Id == processId);
            if (process == null) return false;
            Attach(process);
            return true;
        }

        // Attach to the chosen TIA process. The previous connection (if any)
        // is released; PLC and project file must be loaded again.
        public void Attach(TiaPortalProcess process)
        {
            TiaPortal portal = process.Attach();
            Release(Portal);
            Watch(portal);
            Portal = portal;
            Plc = null;
            ProjectFile = null;
            PlcName = null;
            _openProjectName = null;
            _openProjectFile = null;
            Generation++;
            Publish();
        }

        public Project CurrentProject()
        {
            return Portal != null ? Portal.Projects.FirstOrDefault() : null;
        }

        // Steps of loading after Attach (LoadBlocks): forget the project,
        // note the open project (returns its file, null if unknown), use the
        // chosen PLC (null = none usable), confirm the project file once the
        // PLC content was read.
        public void ClearProjectFile()
        {
            ProjectFile = null;
            _openProjectName = null;
            _openProjectFile = null;
            Publish();
        }

        public string UseProject(Project project)
        {
            _openProjectName = NameOf(project);
            _openProjectFile = PathOf(project);
            Publish();
            return _openProjectFile;
        }

        public void UsePlc(PlcSoftware plc)
        {
            Plc = plc;
            if (plc != null) PlcName = plc.Name;
            Publish();
        }

        public void ConfirmLoaded(string projectFile)
        {
            ProjectFile = projectFile;
            Publish();
        }

        // Quick liveness test: touch a harmless property. If the underlying
        // TIA object was disposed, this throws.
        public bool IsAlive()
        {
            Verify();   // a wrong thread is a bug, not a dead connection
            try
            {
                if (Plc == null) return false;
                string probe = Plc.Name;   // forces validation
                return true;
            }
            catch
            {
                return false;   // stale reference
            }
        }

        // Re-attach after the connection died - only to the project (and PLC)
        // we were connected to. Attaching to processes[0] let the calling
        // action run against whatever project the first TIA instance had
        // open, while the compare state still belonged to the old one.
        // Openness errors are thrown; an attached but refused connection is
        // detached again either way.
        public ReattachResult Reattach()
        {
            Verify();
            IList<TiaPortalProcess> processes = TiaPortal.GetProcesses();
            if (processes.Count == 0)
            {
                return new ReattachResult { Status = ReattachStatus.NoProcesses };
            }

            string error;
            TiaPortalProcess chosen = ProjectFile != null
                ? TiaSession.SelectProcessByProjectFile(processes, ProjectFile, out error)
                : TiaSession.SelectProcess(processes, null, out error);
            if (chosen == null)
            {
                return Refused(ProjectFile != null ? error : Strings.Main_Reconnect_Ambiguous);
            }

            TiaPortal newPortal = null;
            try
            {
                newPortal = chosen.Attach();
                Project project = newPortal.Projects.FirstOrDefault();
                if (project == null)
                {
                    return new ReattachResult { Status = ReattachStatus.NoProject };
                }

                // Second check after attach: the process-level path is read
                // before attach; the project itself is the authority.
                string projectFile = PathOf(project);
                if (ProjectFile != null && !TiaSession.SameProjectFile(projectFile, ProjectFile))
                {
                    return Refused(string.Format(Strings.Tia_NoProcessForProject, ProjectFile));
                }

                // Same PLC as before the connection died - never silently
                // the first one of a multi-PLC project (audit F-14).
                string plcError;
                PlcSoftware plc = TiaSession.SelectPlc(
                    TiaSession.FindAllPlcSoftware(project), PlcName, out plcError);
                if (plc == null)
                {
                    return Refused(plcError);
                }

                // Verified - swap now. The old portal is dead (that is why we
                // are here); releasing it only drops the stale connection.
                Release(Portal);
                Watch(newPortal);
                Portal = newPortal;
                newPortal = null;
                Plc = plc;
                ProjectFile = projectFile;
                _openProjectName = project.Name;
                _openProjectFile = projectFile;
                Generation++;
                Publish();
                return new ReattachResult
                {
                    Status = ReattachStatus.Reattached,
                    ProjectName = _openProjectName
                };
            }
            finally
            {
                // Attached but not taken over (refused or failed): detach again.
                Release(newPortal);
            }
        }

        // True once TIA disposed the connection (see _lost).
        public bool ConnectionLost
        {
            get { return _lost; }
        }

        // Release the connection, e.g. when the app closes: detach only, TIA
        // and its project stay open. Snapshot becomes "not connected".
        public void Disconnect()
        {
            Verify();
            Release(_portal);
            _portal = null;
            _plc = null;
            Publish();
        }

        // An exception that means "the TIA connection is gone". Compared by
        // name on purpose: called from catch blocks that must work even when
        // the Openness assembly cannot be loaded (a type reference would make
        // this method fail to compile at run time then).
        public static bool IsConnectionLoss(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e.GetType().FullName == "Siemens.Engineering.EngineeringObjectDisposedException")
                {
                    return true;
                }
                var aggregate = e as AggregateException;
                if (aggregate != null)
                {
                    foreach (Exception inner in aggregate.InnerExceptions)
                    {
                        if (IsConnectionLoss(inner)) return true;
                    }
                }
            }
            return false;
        }

        private void Watch(TiaPortal portal)
        {
            _lost = false;
            portal.Disposed += OnPortalDisposed;
        }

        private void OnPortalDisposed(object sender, EventArgs e)
        {
            _lost = true;
        }

        // Path/name of a project, null if unknown or unreadable (closed
        // project, dead connection) - callers treat null as "no project".
        public static string PathOf(Project project)
        {
            try { return project != null && project.Path != null ? project.Path.FullName : null; }
            catch { return null; }
        }

        private static string NameOf(Project project)
        {
            try { return project != null ? project.Name : null; }
            catch { return null; }
        }

        private void Publish()
        {
            Snapshot = new ConnectionSnapshot(Generation, _portal != null,
                _openProjectName, _openProjectFile, _plc != null ? PlcName : null);
        }

        private static ReattachResult Refused(string message)
        {
            return new ReattachResult { Status = ReattachStatus.Refused, Message = message };
        }

        // Detach only; never closes the user's TIA or project. Our own
        // Dispose raises Disposed too (P1) - unsubscribe first so it does not
        // count as a lost connection.
        private void Release(TiaPortal portal)
        {
            if (portal == null) return;
            try { portal.Disposed -= OnPortalDisposed; }
            catch { /* dead portal: nothing left to unsubscribe from */ }
            try { portal.Dispose(); }
            catch { /* already disposed with a dead process; nothing to report */ }
        }
    }
}
