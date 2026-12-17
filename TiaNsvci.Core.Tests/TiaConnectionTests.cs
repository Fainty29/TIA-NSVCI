using System;
using System.Threading;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // TiaConnection holds the GUI's one TIA connection (audit F-08 Stufe 2,
    // F-18 Teil 2, Schritt 1). Attach/Reattach need a running TIA; these
    // tests pin the state rules that run without it.
    public class TiaConnectionTests
    {
        static TiaConnectionTests()
        {
            TiaApiResolver.Register();
        }

        [Fact]
        public void NewConnection_IsEmpty()
        {
            var c = new TiaConnection();
            Assert.Null(c.Portal);
            Assert.Null(c.Plc);
            Assert.Null(c.ProjectFile);
            Assert.Null(c.PlcName);
            Assert.Equal(0, c.Generation);
        }

        [Fact]
        public void IsAlive_WithoutPlc_IsFalse()
        {
            Assert.False(new TiaConnection().IsAlive());
        }

        [Fact]
        public void CurrentProject_WithoutPortal_IsNull()
        {
            Assert.Null(new TiaConnection().CurrentProject());
        }

        [Fact]
        public void UsePlc_Null_KeepsPlcName()
        {
            // No usable PLC must not wipe the name a reconnect has to find.
            var c = new TiaConnection();
            c.UsePlc(null);
            Assert.Null(c.Plc);
            Assert.Null(c.PlcName);
        }

        [Fact]
        public void ConfirmLoaded_ThenClear_ForgetsProjectFile()
        {
            var c = new TiaConnection();
            c.ConfirmLoaded(@"C:\p\a.ap20");
            Assert.Equal(@"C:\p\a.ap20", c.ProjectFile);
            c.ClearProjectFile();
            Assert.Null(c.ProjectFile);
            Assert.Equal(0, c.Generation);   // loading does not start a new connection
        }

        [Fact]
        public void Snapshot_NewConnection_IsNone()
        {
            var s = new TiaConnection().Snapshot;
            Assert.Same(ConnectionSnapshot.None, s);
            Assert.False(s.IsConnected);
            Assert.Null(s.ProjectFile);
            Assert.Null(s.ProjectName);
            Assert.Null(s.PlcName);
            Assert.Equal(0, s.Generation);
        }

        [Fact]
        public void UseProject_Null_ReturnsNullAndPublishesNoProject()
        {
            var c = new TiaConnection();
            Assert.Null(c.UseProject(null));
            Assert.Null(c.Snapshot.ProjectFile);
            Assert.Null(c.Snapshot.ProjectName);
        }

        [Fact]
        public void Snapshot_IsReplacedOnChange_OldCopyStaysUnchanged()
        {
            // Readers keep an immutable copy; a change publishes a new one.
            var c = new TiaConnection();
            ConnectionSnapshot before = c.Snapshot;
            c.ConfirmLoaded(@"C:\p\a.ap20");
            Assert.NotSame(before, c.Snapshot);
            Assert.Null(before.ProjectFile);
        }

        [Fact]
        public void Snapshot_ProjectFile_IsTheOpenProject_NotTheReattachAuthority()
        {
            // ConfirmLoaded sets the reconnect authority only; the snapshot
            // names the project noted by UseProject (none here).
            var c = new TiaConnection();
            c.ConfirmLoaded(@"C:\p\a.ap20");
            Assert.Null(c.Snapshot.ProjectFile);
        }

        [Fact]
        public void PathOf_Null_IsNull()
        {
            Assert.Null(TiaConnection.PathOf(null));
        }

        // ---- thread guard (Schritt 6) -------------------------------------

        [Fact]
        public void WithWorkerOwner_TiaObjects_OnlyOnTheWorkerThread()
        {
            using (var worker = new TiaWorker())
            {
                var c = new TiaConnection(worker);

                // From here (not the TIA thread): a bug, reported loudly.
                Assert.Throws<InvalidOperationException>(() => { var p = c.Portal; });
                Assert.Throws<InvalidOperationException>(() => { var p = c.Plc; });
                Assert.Throws<InvalidOperationException>(() => c.IsAlive());

                // On the TIA thread: allowed.
                Assert.True(worker.Run(t => c.Portal == null && c.Plc == null && !c.IsAlive())
                    .Wait(10000));

                // The snapshot is readable everywhere.
                Assert.False(c.Snapshot.IsConnected);
            }
        }

        [Fact]
        public void IsAlive_OnWrongThread_IsNotTreatedAsDeadConnection()
        {
            // A stale connection triggers a reconnect; a wrong thread must not.
            using (var worker = new TiaWorker())
            {
                var c = new TiaConnection(worker);
                var ex = Assert.Throws<InvalidOperationException>(() => c.IsAlive());
                Assert.Contains(worker.Run(t => Thread.CurrentThread.ManagedThreadId).Result.ToString(),
                    ex.Message);
            }
        }

        // ---- Connection loss (Schritt 10) ------------------------------------

        // The Siemens type has no public constructor; an uninitialized
        // instance is enough for a type check.
        private static Exception Disposed()
        {
            return (Exception)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(
                typeof(Siemens.Engineering.EngineeringObjectDisposedException));
        }

        [Fact]
        public void IsConnectionLoss_FindsDisposedAlsoWhenWrapped()
        {
            Assert.True(TiaConnection.IsConnectionLoss(Disposed()));
            Assert.True(TiaConnection.IsConnectionLoss(new InvalidOperationException("outer", Disposed())));
            Assert.True(TiaConnection.IsConnectionLoss(new AggregateException(new Exception("a"), Disposed())));
        }

        [Fact]
        public void IsConnectionLoss_OtherErrorsAreNotLoss()
        {
            Assert.False(TiaConnection.IsConnectionLoss(null));
            Assert.False(TiaConnection.IsConnectionLoss(new InvalidOperationException("x")));
            Assert.False(TiaConnection.IsConnectionLoss(new AggregateException(new Exception("a"))));
        }

        [Fact]
        public void NewConnection_IsNotLost()
        {
            Assert.False(new TiaConnection().ConnectionLost);
        }
    }
}
