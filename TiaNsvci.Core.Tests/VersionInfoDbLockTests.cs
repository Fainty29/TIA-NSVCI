using System;
using System.Threading;
using Xunit;

namespace TiaNsvci.Core.Tests
{
    // DB_VersionInfo used to be written without OpennessWriteLock, also
    // automatically after every commit. These tests pin that the write now
    // refuses while another process holds the lock, and frees it afterwards.
    // The mutex is re-entrant per thread, so "another process" is simulated
    // by a helper thread holding it.
    public class VersionInfoDbLockTests
    {
        static VersionInfoDbLockTests()
        {
            TiaApiResolver.Register();
        }

        private static bool CanAcquireFromOtherThread()
        {
            bool acquired = false;
            var t = new Thread(() =>
            {
                using (var l = OpennessWriteLock.TryAcquire(TimeSpan.FromSeconds(2)))
                {
                    acquired = l != null;
                }
            });
            t.Start();
            t.Join();
            return acquired;
        }

        [Fact]
        public void busy_lock_refuses_before_touching_the_project()
        {
            using (var culture = new UiCultureScope("en"))
            using (var held = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                var holder = new Thread(() =>
                {
                    using (OpennessWriteLock.TryAcquire(TimeSpan.FromSeconds(2)))
                    {
                        held.Set();
                        release.Wait(TimeSpan.FromSeconds(10));
                    }
                });
                holder.Start();
                Assert.True(held.Wait(TimeSpan.FromSeconds(5)));
                try
                {
                    // PlcSoftware null: a refusal must come before any
                    // project access, otherwise this would be a NullReference.
                    var ex = Assert.Throws<InvalidOperationException>(() =>
                        VersionInfoDb.WriteToProject(null, "abc1234", "master",
                            TimeSpan.FromMilliseconds(200)));
                    Assert.Equal(Strings.VersionInfo_LockBusy, ex.Message);
                }
                finally
                {
                    release.Set();
                    holder.Join();
                }
            }
        }

        [Fact]
        public void lock_is_released_after_a_failed_write()
        {
            // Lock free -> acquired; null PlcSoftware then fails the write.
            Assert.ThrowsAny<Exception>(() =>
                VersionInfoDb.WriteToProject(null, "abc1234", "master",
                    TimeSpan.FromSeconds(2)));

            Assert.True(CanAcquireFromOtherThread());
        }
    }
}
