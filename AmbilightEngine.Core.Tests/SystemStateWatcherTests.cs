using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AmbilightEngine.Core.SystemState;
using Xunit;

namespace AmbilightEngine.Core.Tests
{
    public sealed class SystemStateWatcherTests
    {
        [Fact]
        public async Task SuspendWithLockScreen_DoesNotRestoreOnResume_RestoresWithHardwareRecoveryOnUnlock()
        {
            var settings = new AmbilightSettings();
            using var watcher = new SystemStateWatcher(settings, IntPtr.Zero)
            {
                ResumeRecoveryDelay = TimeSpan.FromMilliseconds(40),
                UnlockRecoveryDelay = TimeSpan.FromMilliseconds(40)
            };

            var ambientEvents = new List<SystemAmbientTrigger>();
            int normalCount = 0;
            int resumeCount = 0;

            watcher.AmbientModeRequested += t => ambientEvents.Add(t);
            watcher.NormalModeRequested += () => normalCount++;
            watcher.SystemResumeRequested += () => resumeCount++;

            // 1. Blokada ekranu przed uśpieniem + uśpienie
            watcher.HandleSessionLock();
            watcher.HandleSystemSuspend();

            Assert.Single(ambientEvents);
            Assert.Equal(SystemAmbientTrigger.LockOrSleep, ambientEvents[0]);

            // 2. Komputer wybudza się na ekran blokady — NIE wolno jeszcze przywracać Video Sync
            watcher.HandleSystemResume();
            await Task.Delay(120);

            Assert.Equal(0, normalCount);
            Assert.Equal(0, resumeCount);

            // 3. Użytkownik wpisuje PIN (SessionUnlock) — powinno wywołać pełne SystemResumeRequested
            watcher.HandleSessionUnlock();
            await Task.Delay(120);

            Assert.Equal(0, normalCount);
            Assert.Equal(1, resumeCount);
        }

        [Fact]
        public async Task ResumeFollowedQuicklyByLockScreen_CancelsPrematureRestore_AndRestoresOnUnlock()
        {
            var settings = new AmbilightSettings();
            using var watcher = new SystemStateWatcher(settings, IntPtr.Zero)
            {
                ResumeRecoveryDelay = TimeSpan.FromMilliseconds(120),
                UnlockRecoveryDelay = TimeSpan.FromMilliseconds(40)
            };

            int normalCount = 0;
            int resumeCount = 0;

            watcher.NormalModeRequested += () => normalCount++;
            watcher.SystemResumeRequested += () => resumeCount++;

            // Uśpienie bez wcześniejszego SessionLock (np. Modern Standby)
            watcher.HandleSystemSuspend();
            watcher.HandleSystemResume();

            // Chwilę po Resume Windows pokazuje ekran blokady
            await Task.Delay(30);
            watcher.HandleSessionLock();

            // Nawet po minięciu ResumeRecoveryDelay nie wolno przywracać na ekranie blokady
            await Task.Delay(180);
            Assert.Equal(0, normalCount);
            Assert.Equal(0, resumeCount);

            // Dopiero odblokowanie ekranu uruchamia pełny powrót po uśpieniu
            watcher.HandleSessionUnlock();
            await Task.Delay(180);

            Assert.Equal(0, normalCount);
            Assert.Equal(1, resumeCount);
        }

        [Fact]
        public async Task SuspendWithoutLockScreen_RestoresWithHardwareRecoveryAfterResume()
        {
            var settings = new AmbilightSettings();
            using var watcher = new SystemStateWatcher(settings, IntPtr.Zero)
            {
                ResumeRecoveryDelay = TimeSpan.FromMilliseconds(40),
                UnlockRecoveryDelay = TimeSpan.FromMilliseconds(40)
            };

            int normalCount = 0;
            int resumeCount = 0;

            watcher.NormalModeRequested += () => normalCount++;
            watcher.SystemResumeRequested += () => resumeCount++;

            watcher.HandleSystemSuspend();
            watcher.HandleSystemResume();

            await Task.Delay(120);

            Assert.Equal(0, normalCount);
            Assert.Equal(1, resumeCount);
        }

        [Fact]
        public async Task LockAndUnlockWithoutSuspend_RaisesNormalModeRequested()
        {
            var settings = new AmbilightSettings();
            using var watcher = new SystemStateWatcher(settings, IntPtr.Zero)
            {
                ResumeRecoveryDelay = TimeSpan.FromMilliseconds(40),
                UnlockRecoveryDelay = TimeSpan.FromMilliseconds(40)
            };

            int normalCount = 0;
            int resumeCount = 0;

            watcher.NormalModeRequested += () => normalCount++;
            watcher.SystemResumeRequested += () => resumeCount++;

            watcher.HandleSessionLock();
            watcher.HandleSessionUnlock();

            await Task.Delay(120);

            Assert.Equal(1, normalCount);
            Assert.Equal(0, resumeCount);
        }

        [Fact]
        public async Task DisplayPowerOffAndOn_EntersAmbientAndRestoresWithHardwareRecovery()
        {
            var settings = new AmbilightSettings { ReactToDisplayPowerOff = true };
            using var watcher = new SystemStateWatcher(settings, IntPtr.Zero)
            {
                ResumeRecoveryDelay = TimeSpan.FromMilliseconds(40),
                UnlockRecoveryDelay = TimeSpan.FromMilliseconds(40)
            };

            var ambientEvents = new List<SystemAmbientTrigger>();
            int normalCount = 0;
            int resumeCount = 0;

            watcher.AmbientModeRequested += t => ambientEvents.Add(t);
            watcher.NormalModeRequested += () => normalCount++;
            watcher.SystemResumeRequested += () => resumeCount++;

            // Początkowe powiadomienie "włączony" przy rejestracji — ignorowane
            watcher.HandleDisplayStateChanged(1);
            await Task.Delay(80);
            Assert.Empty(ambientEvents);
            Assert.Equal(0, resumeCount);

            // Windows wyłącza monitor
            watcher.HandleDisplayStateChanged(0);
            Assert.Single(ambientEvents);
            Assert.Equal(SystemAmbientTrigger.LockOrSleep, ambientEvents[0]);

            // Monitor wraca (bez blokady ekranu)
            watcher.HandleDisplayStateChanged(1);
            await Task.Delay(120);

            Assert.Equal(0, normalCount);
            Assert.Equal(1, resumeCount);
        }

        [Fact]
        public async Task DisplayPowerOnWhileLocked_WaitsForSessionUnlock()
        {
            var settings = new AmbilightSettings { ReactToDisplayPowerOff = true };
            using var watcher = new SystemStateWatcher(settings, IntPtr.Zero)
            {
                ResumeRecoveryDelay = TimeSpan.FromMilliseconds(40),
                UnlockRecoveryDelay = TimeSpan.FromMilliseconds(40)
            };

            int resumeCount = 0;
            watcher.SystemResumeRequested += () => resumeCount++;

            watcher.HandleDisplayStateChanged(0);
            watcher.HandleSessionLock();
            watcher.HandleDisplayStateChanged(1);

            await Task.Delay(120);
            Assert.Equal(0, resumeCount);

            watcher.HandleSessionUnlock();
            await Task.Delay(120);
            Assert.Equal(1, resumeCount);
        }

        [Fact]
        public void DisplayPowerOff_WhenDisabledInSettings_IsIgnored()
        {
            var settings = new AmbilightSettings { ReactToDisplayPowerOff = false };
            using var watcher = new SystemStateWatcher(settings, IntPtr.Zero);

            int ambientCount = 0;
            watcher.AmbientModeRequested += _ => ambientCount++;

            watcher.HandleDisplayStateChanged(0);
            Assert.Equal(0, ambientCount);
        }
    }
}
