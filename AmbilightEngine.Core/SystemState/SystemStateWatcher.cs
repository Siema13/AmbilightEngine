using System;
using System.Threading;
using Microsoft.Win32;

namespace AmbilightEngine.Core.SystemState
{
    public enum SystemAmbientTrigger
    {
        None,
        LockOrSleep,
        Idle
    }

    // Nasłuchuje zdarzeń systemowych Windows (blokada, uśpienie, bezczynność, zamknięcie systemu)
    // i zgłasza zdarzenie, gdy aplikacja powinna przełączyć się w tryb ambientowy, wrócić do normalnej
    // pracy, przywrócić stan po wybudzeniu, albo trwale wygasić i zamknąć połączenie z urządzeniem
    // wyjściowym przed shutdownem/restartem/wylogowaniem.
    // Wykrywanie blokady ekranu jest teraz w pełni zdarzeniowe (WM_WTSSESSION_CHANGE przez
    // WtsSessionMessageMonitor) - poprzednie podejścia oparte na pollingu (OpenInputDesktop,
    // WTSQuerySessionInformation) okazały się niewiarygodne w testach na tym środowisku.
    public sealed class SystemStateWatcher : IDisposable
    {
        private static readonly string DiagLogPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            "ambilight_diag.log");

        private static void WriteDiagLog(string message)
        {
            if (!DiagnosticsConfig.IsFileLoggingEnabled) return;

            try
            {
                string line = $"{DateTime.Now:HH:mm:ss.fff} {message}\n";
                System.IO.File.AppendAllText(DiagLogPath, line);
            }
            catch
            {
                // Log diagnostyczny nie może wywalić aplikacji.
            }
        }

        private readonly AmbilightSettings settings;
        private readonly Timer idleCheckTimer;
        private readonly WtsSessionMessageMonitor? messageMonitor;
        private bool isSessionLocked;
        private bool isSystemSuspended;
        private bool isDisplayOff;
        private bool isIdleTriggered;
        private bool needsHardwareRecoveryOnWake;
        private SystemAmbientTrigger activeAmbientTrigger = SystemAmbientTrigger.None;
        private CancellationTokenSource? wakeDelayCts;

        // Opóźnienia wybudzenia (konfigurowalne wewnętrznie dla testów jednostkowych).
        internal TimeSpan ResumeRecoveryDelay { get; set; } = TimeSpan.FromSeconds(2.5);
        internal TimeSpan UnlockRecoveryDelay { get; set; } = TimeSpan.FromSeconds(1.5);

        // Kluczowe zabezpieczenie: cała logika wewnętrzna (CheckIdleState, TriggerLockMode,
        // TriggerUnlockMode, OnSessionEnding) jest chroniona tym samym lockiem co Dispose().
        // Eliminuje to race condition, w którym Timer.CheckIdleState (wątek z ThreadPool) albo
        // callback WtsSessionMessageMonitor mógłby wystrzelić zdarzenie w kierunku już
        // zdysponowanego PipelineManager/AppEngineHost, powodując ObjectDisposedException.
        private readonly object disposeLock = new object();

        private volatile bool isDisposed;

        // Ustawiana PRZED wywołaniem SystemShutdownRequested - blokuje wszystkie inne ścieżki
        // (idle, lock/unlock, resume) przed kolizją z sekwencją gaszenia diod przy zamykaniu
        // systemu. Windows daje aplikacji tylko kilka sekund w handlerze SessionEnding, więc
        // ta flaga musi być ustawiana synchronicznie i natychmiast.
        private volatile bool isShuttingDown;

        // NOWOŚĆ: cache ostatniego wyniku sprawdzenia odtwarzania multimediów - CheckIdleState
        // jest synchronicznym callbackiem Timera, a sprawdzenie GlobalSystemMediaTransport-
        // ControlsSessionManager jest asynchroniczne. Odpytujemy je w tle (fire-and-forget,
        // co 2s razem z resztą logiki) i korzystamy z ostatniego znanego wyniku - unikamy
        // blokowania wątku Timera na oczekiwaniu na wolne, natywne WinRT API.
        private volatile bool isMediaCurrentlyPlaying;

        public event Action<SystemAmbientTrigger>? AmbientModeRequested;
        public event Action? NormalModeRequested;
        public event Action? SystemResumeRequested;

        // Zgłaszane, gdy Windows kończy sesję (wyłączenie, restart, wylogowanie). Handler tego
        // zdarzenia powinien działać jak najszybciej i w miarę możliwości synchronicznie - system
        // daje aplikacji tylko kilka sekund, zanim ubije proces bez dalszego ostrzeżenia.
        public event Action? SystemShutdownRequested;

        // hwnd MUSI być realnym uchwytem głównego okna aplikacji (WindowNative.GetWindowHandle) -
        // jest niezbędny do podczepienia się pod komunikat WM_WTSSESSION_CHANGE.
        public SystemStateWatcher(AmbilightSettings settings, IntPtr windowHandle)
        {
            WriteDiagLog("SystemStateWatcher: konstruktor wywołany, rejestruję zdarzenia.");
            this.settings = settings;

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionEnding += OnSessionEnding;

            if (windowHandle != IntPtr.Zero)
            {
                messageMonitor = new WtsSessionMessageMonitor(windowHandle);
                messageMonitor.SessionLocked += () =>
                {
                    WriteDiagLog("WtsSessionMessageMonitor: SessionLocked (WM_WTSSESSION_CHANGE).");
                    HandleSessionLock();
                };
                messageMonitor.SessionUnlocked += () =>
                {
                    WriteDiagLog("WtsSessionMessageMonitor: SessionUnlocked (WM_WTSSESSION_CHANGE).");
                    HandleSessionUnlock();
                };
                messageMonitor.SystemSuspending += () =>
                {
                    WriteDiagLog("WtsSessionMessageMonitor: SystemSuspending (WM_POWERBROADCAST).");
                    HandleSystemSuspend();
                };
                messageMonitor.SystemResumed += () =>
                {
                    WriteDiagLog("WtsSessionMessageMonitor: SystemResumed (WM_POWERBROADCAST).");
                    HandleSystemResume();
                };
                messageMonitor.DisplayStateChanged += state =>
                {
                    WriteDiagLog($"WtsSessionMessageMonitor: DisplayStateChanged={state} (GUID_CONSOLE_DISPLAY_STATE).");
                    HandleDisplayStateChanged(state);
                };
            }
            else
            {
                WriteDiagLog("SystemStateWatcher: windowHandle == IntPtr.Zero, WtsSessionMessageMonitor NIE zainicjalizowany!");
            }

            // Timer obsługuje TYLKO wykrywanie bezczynności - wykrywanie blokady ekranu
            // jest teraz w pełni zdarzeniowe i nie wymaga pollingu.
            idleCheckTimer = new Timer(CheckIdleState, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
            WriteDiagLog("SystemStateWatcher: rejestracja zakończona, timer bezczynności wystartował.");
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (isDisposed || isShuttingDown) return;

            WriteDiagLog($"OnSessionSwitch wywołane, powód: {e.Reason}");
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                HandleSessionLock();
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                HandleSessionUnlock();
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (isDisposed || isShuttingDown) return;

            WriteDiagLog($"OnPowerModeChanged wywołane, tryb: {e.Mode}");

            if (e.Mode == PowerModes.Suspend)
            {
                HandleSystemSuspend();
                return;
            }

            if (e.Mode == PowerModes.Resume)
            {
                HandleSystemResume();
            }
        }

        // Zgłaszane przez Windows przy Shutdown, Restart oraz Logoff - w przeciwieństwie do
        // PowerModes.Suspend (uśpienie), z którego system może się wybudzić, ta ścieżka zakłada,
        // że proces zostanie wkrótce ubity i NIE należy próbować przywracać żadnego stanu - należy
        // trwale wygasić diody i zamknąć połączenie sieciowe z WLED.
        private void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            lock (disposeLock)
            {
                if (isDisposed || isShuttingDown) return;

                WriteDiagLog($"OnSessionEnding wywołane, powód: {e.Reason}");
                isShuttingDown = true;
                CancelWakeDelayInternal();
            }

            // Wywołanie poza lockiem - handler w AppEngineHost wykonuje operacje I/O (wysyłka
            // ramki DDP, zamknięcie gniazda UDP) i nie powinien blokować wewnętrznej blokady
            // watchera na czas trwania tej operacji.
            SystemShutdownRequested?.Invoke();
        }

        internal void HandleSessionLock()
        {
            bool shouldInvokeAmbient = false;

            lock (disposeLock)
            {
                if (isDisposed || isShuttingDown) return;

                isSessionLocked = true;
                CancelWakeDelayInternal();

                if (activeAmbientTrigger != SystemAmbientTrigger.LockOrSleep)
                {
                    activeAmbientTrigger = SystemAmbientTrigger.LockOrSleep;
                    shouldInvokeAmbient = true;
                    WriteDiagLog($"HandleSessionLock: wchodzę w tryb ambientowy LockOrSleep o {DateTime.Now:HH:mm:ss.fff}");
                }
            }

            if (shouldInvokeAmbient)
            {
                AmbientModeRequested?.Invoke(SystemAmbientTrigger.LockOrSleep);
            }
        }

        internal void HandleSystemSuspend()
        {
            bool shouldInvokeAmbient = false;

            lock (disposeLock)
            {
                if (isDisposed || isShuttingDown) return;

                isSystemSuspended = true;
                needsHardwareRecoveryOnWake = true;
                CancelWakeDelayInternal();

                if (activeAmbientTrigger != SystemAmbientTrigger.LockOrSleep)
                {
                    activeAmbientTrigger = SystemAmbientTrigger.LockOrSleep;
                    shouldInvokeAmbient = true;
                    WriteDiagLog($"HandleSystemSuspend: wchodzę w tryb ambientowy LockOrSleep o {DateTime.Now:HH:mm:ss.fff}");
                }
            }

            if (shouldInvokeAmbient)
            {
                AmbientModeRequested?.Invoke(SystemAmbientTrigger.LockOrSleep);
            }
        }

        internal void HandleSystemResume()
        {
            lock (disposeLock)
            {
                if (isDisposed || isShuttingDown) return;

                isSystemSuspended = false;
                needsHardwareRecoveryOnWake = true;

                if (isSessionLocked)
                {
                    // Komputer wybudził się na ekran blokady (PIN/hasło) — NIE przywracamy jeszcze
                    // normalnego trybu, czekamy na zdarzenie WTS_SESSION_UNLOCK po zalogowaniu.
                    WriteDiagLog($"HandleSystemResume: wykryto wybudzenie o {DateTime.Now:HH:mm:ss.fff}, ale ekran blokady jest aktywny — oczekuję na SessionUnlock.");
                    return;
                }

                WriteDiagLog($"HandleSystemResume: wykryto wybudzenie bez aktywnej blokady o {DateTime.Now:HH:mm:ss.fff}. Planuję opóźnione odtworzenie.");
                ScheduleDelayedRecoveryInternal(isHardwareResume: true);
            }
        }

        internal void HandleDisplayStateChanged(int displayState)
        {
            bool shouldInvokeAmbient = false;

            lock (disposeLock)
            {
                if (isDisposed || isShuttingDown) return;

                if (displayState == 0)
                {
                    if (!settings.ReactToDisplayPowerOff)
                    {
                        return;
                    }

                    isDisplayOff = true;
                    needsHardwareRecoveryOnWake = true;
                    CancelWakeDelayInternal();

                    if (activeAmbientTrigger != SystemAmbientTrigger.LockOrSleep)
                    {
                        activeAmbientTrigger = SystemAmbientTrigger.LockOrSleep;
                        shouldInvokeAmbient = true;
                        WriteDiagLog($"HandleDisplayStateChanged: monitor wygaszony o {DateTime.Now:HH:mm:ss.fff} — wchodzę w LockOrSleep.");
                    }
                }
                else if (displayState == 1)
                {
                    if (!isDisplayOff)
                    {
                        // Windows wysyła początkowy stan "włączony" zaraz po rejestracji powiadomienia.
                        return;
                    }

                    isDisplayOff = false;
                    needsHardwareRecoveryOnWake = true;

                    if (isSessionLocked || isSystemSuspended)
                    {
                        WriteDiagLog($"HandleDisplayStateChanged: monitor włączony o {DateTime.Now:HH:mm:ss.fff}, ale sesja jest zablokowana/uśpiona — czekam.");
                        return;
                    }

                    WriteDiagLog($"HandleDisplayStateChanged: monitor włączony o {DateTime.Now:HH:mm:ss.fff} — planuję odtworzenie.");
                    ScheduleDelayedRecoveryInternal(isHardwareResume: true);
                }
            }

            if (shouldInvokeAmbient)
            {
                AmbientModeRequested?.Invoke(SystemAmbientTrigger.LockOrSleep);
            }
        }

        internal void HandleSessionUnlock()
        {
            lock (disposeLock)
            {
                if (isDisposed || isShuttingDown) return;

                isSessionLocked = false;
                isSystemSuspended = false;
                isDisplayOff = false;
                isIdleTriggered = false;

                if (activeAmbientTrigger == SystemAmbientTrigger.None && !needsHardwareRecoveryOnWake)
                {
                    return;
                }

                bool hardwareResume = needsHardwareRecoveryOnWake;
                WriteDiagLog($"HandleSessionUnlock: wykryto odblokowanie o {DateTime.Now:HH:mm:ss.fff} (hardwareResume={hardwareResume}). Planuję powrót.");
                ScheduleDelayedRecoveryInternal(isHardwareResume: hardwareResume);
            }
        }

        private void CancelWakeDelayInternal()
        {
            try
            {
                wakeDelayCts?.Cancel();
            }
            catch { }
            wakeDelayCts?.Dispose();
            wakeDelayCts = null;
        }

        private void ScheduleDelayedRecoveryInternal(bool isHardwareResume)
        {
            CancelWakeDelayInternal();
            var cts = new CancellationTokenSource();
            wakeDelayCts = cts;
            CancellationToken token = cts.Token;
            TimeSpan delay = isHardwareResume ? ResumeRecoveryDelay : UnlockRecoveryDelay;

            _ = Task.Run(async () =>
            {
                try
                {
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, token).ConfigureAwait(false);
                    }

                    bool invokeSystemResume;
                    lock (disposeLock)
                    {
                        if (isDisposed || isShuttingDown || token.IsCancellationRequested || isSessionLocked || isSystemSuspended || isDisplayOff)
                        {
                            return;
                        }

                        invokeSystemResume = isHardwareResume || needsHardwareRecoveryOnWake;
                        needsHardwareRecoveryOnWake = false;
                        activeAmbientTrigger = SystemAmbientTrigger.None;
                        isIdleTriggered = false;
                    }

                    if (invokeSystemResume)
                    {
                        WriteDiagLog("ScheduleDelayedRecovery: zgłaszam pełne odtworzenie po wybudzeniu (SystemResumeRequested).");
                        SystemResumeRequested?.Invoke();
                    }
                    else
                    {
                        WriteDiagLog("ScheduleDelayedRecovery: zgłaszam powrót do normalnego trybu (NormalModeRequested).");
                        NormalModeRequested?.Invoke();
                    }
                }
                catch (OperationCanceledException)
                {
                    // Anulowane np. przez ponowną blokadę ekranu lub kolejne zdarzenie wybudzenia.
                }
                catch (Exception ex)
                {
                    WriteDiagLog($"ScheduleDelayedRecovery: błąd opóźnionego powrotu: {ex.Message}");
                }
            });
        }

        private void CheckIdleState(object? state)
        {
            SystemAmbientTrigger? triggerToInvoke = null;
            bool invokeNormal = false;

            lock (disposeLock)
            {
                // Kluczowe zabezpieczenie: jeśli Dispose() już się rozpoczął (lub zakończył),
                // albo system jest w trakcie zamykania, ten callback natychmiast się wycofuje
                // i nie odpala żadnych zdarzeń w kierunku już zdysponowanego/gaszonego pipeline'u.
                if (isDisposed || isShuttingDown) return;

                // Blokada ekranu, uśpienie i wygaszenie monitora mają priorytet i są wykrywane zdarzeniowo.
                if (isSessionLocked || isSystemSuspended || isDisplayOff) return;

                _ = RefreshMediaPlaybackStateAsync();

                bool isIdleAmbientEnabled = settings.IdleAmbient?.IsEnabled ?? false;

                if (!isIdleAmbientEnabled)
                {
                    if (isIdleTriggered)
                    {
                        isIdleTriggered = false;
                        if (activeAmbientTrigger == SystemAmbientTrigger.Idle)
                        {
                            activeAmbientTrigger = SystemAmbientTrigger.None;
                            invokeNormal = true;
                        }
                    }
                }
                else if (isMediaCurrentlyPlaying)
                {
                    if (isIdleTriggered)
                    {
                        isIdleTriggered = false;
                        if (activeAmbientTrigger == SystemAmbientTrigger.Idle)
                        {
                            activeAmbientTrigger = SystemAmbientTrigger.None;
                            WriteDiagLog("CheckIdleState: wychodzę z trybu Idle (wykryto aktywne odtwarzanie multimediów).");
                            invokeNormal = true;
                        }
                    }
                }
                else
                {
                    TimeSpan idleDuration = IdleDetector.GetIdleDuration();
                    bool shouldBeIdle = idleDuration.TotalMinutes >= settings.IdleTimeoutMinutes;

                    if (shouldBeIdle && !isIdleTriggered)
                    {
                        isIdleTriggered = true;
                        if (activeAmbientTrigger == SystemAmbientTrigger.None)
                        {
                            activeAmbientTrigger = SystemAmbientTrigger.Idle;
                            WriteDiagLog($"CheckIdleState: wyzwalam tryb Idle po {idleDuration.TotalSeconds:F1}s bezczynności (próg: {settings.IdleTimeoutMinutes} min).");
                            triggerToInvoke = SystemAmbientTrigger.Idle;
                        }
                    }
                    else if (!shouldBeIdle && isIdleTriggered)
                    {
                        isIdleTriggered = false;
                        if (activeAmbientTrigger == SystemAmbientTrigger.Idle)
                        {
                            activeAmbientTrigger = SystemAmbientTrigger.None;
                            WriteDiagLog("CheckIdleState: wychodzę z trybu Idle (wykryto aktywność).");
                            invokeNormal = true;
                        }
                    }
                }
            }

            if (triggerToInvoke.HasValue)
            {
                AmbientModeRequested?.Invoke(triggerToInvoke.Value);
            }
            else if (invokeNormal)
            {
                NormalModeRequested?.Invoke();
            }
        }

        private async System.Threading.Tasks.Task RefreshMediaPlaybackStateAsync()
        {
            isMediaCurrentlyPlaying = await MediaPlaybackDetector.IsAnyMediaCurrentlyPlayingAsync();
        }

        public void Dispose()
        {
            lock (disposeLock)
            {
                if (isDisposed) return;
                isDisposed = true;
                CancelWakeDelayInternal();

                SystemEvents.SessionSwitch -= OnSessionSwitch;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.SessionEnding -= OnSessionEnding;
            }

            // Czekamy, aż ewentualny aktualnie wykonujący się callback timera zakończy działanie,
            // zanim zwolnimy zasoby - eliminuje to wyścig wątków będący źródłem ObjectDisposedException.
            using var waitHandle = new ManualResetEvent(false);
            idleCheckTimer.Dispose(waitHandle);
            waitHandle.WaitOne(TimeSpan.FromSeconds(2));

            messageMonitor?.Dispose();
        }
    }
}