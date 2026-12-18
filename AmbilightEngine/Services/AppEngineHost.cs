using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Automation;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.Pipeline;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using Windows.Graphics.Capture;
using Windows.Security.Authorization.AppCapabilityAccess;
using WinRT.Interop;

namespace AmbilightEngine
{
    public sealed class AppEngineHost : IDisposable
    {
        private readonly struct AmbientDisplaySnapshot
        {
            public AmbientDisplaySnapshot(
                DisplayMode mode,
                bool wasCapturing,
                int wledEffectId,
                int wledPaletteId,
                int wledSpeed,
                int wledIntensity,
                int wledBrightness,
                (byte R, byte G, byte B) wledPrimaryColor,
                (byte R, byte G, byte B) wledSecondaryColor,
                (byte R, byte G, byte B) staticColor,
                AudioReactiveMode audioReactiveMode,
                AudioReactiveSettings audioReactiveSettings)
            {
                Mode = mode;
                WasCapturing = wasCapturing;
                WledEffectId = wledEffectId;
                WledPaletteId = wledPaletteId;
                WledSpeed = wledSpeed;
                WledIntensity = wledIntensity;
                WledBrightness = wledBrightness;
                WledPrimaryColor = wledPrimaryColor;
                WledSecondaryColor = wledSecondaryColor;
                StaticColor = staticColor;
                AudioReactiveMode = audioReactiveMode;
                AudioReactiveSettings = audioReactiveSettings;
            }

            public DisplayMode Mode { get; }
            public bool WasCapturing { get; }
            public int WledEffectId { get; }
            public int WledPaletteId { get; }
            public int WledSpeed { get; }
            public int WledIntensity { get; }
            public int WledBrightness { get; }
            public (byte R, byte G, byte B) WledPrimaryColor { get; }
            public (byte R, byte G, byte B) WledSecondaryColor { get; }
            public (byte R, byte G, byte B) StaticColor { get; }
            public AudioReactiveMode AudioReactiveMode { get; }
            public AudioReactiveSettings AudioReactiveSettings { get; }
        }

        private readonly AmbilightSettings settings;
        private readonly Services.ImageProcessorConfigurator processorConfigurator = new();

        private WgcCaptureEngine? captureEngine;
        private ImageProcessor? imageProcessor;
        private WledDdpNetworkSender? ledSender;
        private PipelineManager? pipelineManager;
        private RoomCanvasRuntime? roomCanvasRuntime;
        private bool lastCanDisableCaptureBorder = true;
        private SystemStateWatcher? stateWatcher;
        private ProcessProfileWatcher? profileWatcher;
        private volatile bool isProfilePreviewActive;
        private volatile bool isCalibrationSceneBypassActive;
        private int videoSyncTransitionInProgress;
        private readonly object whitePresetTransitionLock = new();
        private CancellationTokenSource? whitePresetTransitionCts;
        private float currentWhitePresetTransitionKelvin = 6500f;

        private static readonly int[] WhitePresetKelvinCycle =
        {
    2700,
    4000,
    5000,
    6500,
    9300
};

        private const int WhitePresetTransitionDurationMs = 450;
        private const int WhitePresetTransitionFrameIntervalMs = 25;
        // NOWOŚĆ: chroni automatyczne przełączanie profili (ProcessProfileWatcher) przed
        // nadpisaniem imageProcessor w trakcie trwania trybu ambientowego (blokada/idle).
        // Bez tej flagi watcher (działający na własnym timerze 500ms, niezależnie od
        // stanu ambientu) mógł w trakcie idle wykryć zmianę aktywnego procesu i wywołać
        // ActivateProfile, które nadpisywało imageProcessor mimo że PipelineManager był
        // w trybie ambientowym - po powrocie z idle użytkownik widział losowy profil
        // zamiast tego, który był aktywny przed wejściem w ambient.
        private volatile bool isAmbientModeActive;
        private long ambientEpoch;
        private readonly SemaphoreSlim wakeRestoreGate = new(1, 1);
        private AmbientDisplaySnapshot? preAmbientSnapshot;
        // Preset/playlista WLED aktywny przed wejściem w tryb ambient lub uśpienie - snapshot
        // zawiera tylko parametry surowego efektu, więc preset zapamiętujemy osobno.
        private int? preAmbientPresetId;

        // Uchwyt okna zapamiętany przy połączeniu z WLED - pozwala silnikowi samodzielnie
        // uruchomić przechwytywanie (bez udziału UI), gdy włączono tryb wymagający silnika.
        private IntPtr lastWindowHandle = IntPtr.Zero;
        private readonly SemaphoreSlim captureStartGate = new(1, 1);
        private int lastCapturedWidth;
        private int lastCapturedHeight;
        private CaptureZone[]? currentZones;

        private readonly BlackBarDetectionService blackBarDetector = new BlackBarDetectionService();
        private readonly AmbilightEngine.Core.Hardware.WledPresetService wledPresetService = new AmbilightEngine.Core.Hardware.WledPresetService();
        private BlackBarInsets currentInsets = BlackBarInsets.None;

        public bool IsRunning { get; private set; }
        public bool IsCapturing { get; private set; }
        public int MasterBrightnessPercent => settings.MasterBrightnessPercent;
        public string CurrentProfileName { get; private set; } = "Domyślny";
        public string CaptureDiagnosticsSummary
        {
            get
            {
                if (!IsCapturing || captureEngine is null)
                {
                    return "Przechwytywanie nieaktywne";
                }

                string colorMode = captureEngine.IsHdrActive ? "HDR→SDR" : "SDR";
                string fpsCap = captureEngine.MaxCaptureFps > 0 ? $" · ≤{captureEngine.MaxCaptureFps} FPS" : "";
                if (captureEngine.IsGpuDownscalingActive)
                {
                    return $"GPU Downscaling: {captureEngine.OutputWidth}×{captureEngine.OutputHeight} (z {captureEngine.SourceWidth}×{captureEngine.SourceHeight}) · {colorMode}{fpsCap}";
                }

                return $"Pełna rozdzielczość: {captureEngine.SourceWidth}×{captureEngine.SourceHeight} (bez GPU Downscaling) · {colorMode}{fpsCap}";
            }
        }
        private string? currentProfileId;
        public EngineStatusInfo CurrentStatus { get; private set; } = EngineStatusInfo.Stopped("Gotowy do startu.");

        public event Action<EngineStatusInfo>? StatusChanged;
        public event Action<string>? ProfileChanged;

        public AppEngineHost(AmbilightSettings settings)
        {
            this.settings = settings;
            blackBarDetector.IsEnabled = settings.EnableBlackBarDetection;
        }

        // NOWOŚĆ / FIX: jedno, wspólne miejsce konfigurujące dynamikę (Attack, Decay,
        // Czułość, MinBrightness) i próbkowanie (PixelSkipStep, peak-blend, shadow boost,
        // noise floor) na podstawie AmbilightSettings. Musi być wywołane dla KAŻDEGO nowo
        // utworzonego ImageProcessor - wcześniej ActivateProfile (wywoływane przy każdej
        // zmianie aktywnego okna) w ogóle nie wołało SetDynamics/SetQuality, więc czułość
        // i pokrewne parametry cichcem resetowały się do wartości domyślnych klasy (1.0 / 0)
        // przy każdym przełączeniu profilu - niezależnie od tego, co użytkownik ustawił
        // w Ustawieniach obrazu. Wywołuj PRZED ApplyDspParameters/ApplyColorCalibration,
        // ponieważ ApplyDspParameters wewnętrznie przekazuje bieżące pola sensitivity/
        // minBrightness dalej do SetDynamics - taka kolejność zachowuje wartości globalne,
        // a jednocześnie pozwala profilowi nadpisać tylko Attack/Decay (przez Smoothing).
        private void ConfigureProcessorDynamics(ImageProcessor processor)
        {
            processorConfigurator.ConfigureDynamics(processor, settings);
            processor.SetCalibrationSceneBypass(isCalibrationSceneBypassActive);
        }

        public void SetCalibrationSceneBypass(bool active)
        {
            isCalibrationSceneBypassActive = active;
            imageProcessor?.SetCalibrationSceneBypass(active);
            roomCanvasRuntime?.SetCalibrationSceneBypass(active);
        }

        public async Task<bool> EnsureWledConnectionAsync(IntPtr windowHandle)
        {
            if (windowHandle != IntPtr.Zero)
            {
                lastWindowHandle = windowHandle;
            }

            if (ledSender != null)
            {
                return true;
            }

            SetStatus(EngineStatusInfo.Starting("Łączenie z urządzeniem WLED..."));

            try
            {
                var zones = BuildZones(1920, 1080);
                currentZones = zones;

                imageProcessor = new ImageProcessor(zones);
                ConfigureProcessorDynamics(imageProcessor);
                ApplyColorCalibrationToProcessor(imageProcessor);

                ledSender = new WledDdpNetworkSender(settings.EspIpAddress, zones.Length);
                ledSender.Open();

                stateWatcher?.Dispose();
                stateWatcher = new SystemStateWatcher(settings, windowHandle);
                stateWatcher.AmbientModeRequested += trigger =>
                {
                    long epoch = Interlocked.Increment(ref ambientEpoch);
                    isAmbientModeActive = true;
                    SaveAmbientDisplaySnapshot();

                    // Natychmiast wstrzymujemy strumień DDP na dodatkowych kontrolerach Mapy Pokoju 2D
                    // i zwalniamy ich sesję realtime, żeby każdy sterownik WLED przeszedł na swój preset.
                    roomCanvasRuntime?.PauseForAmbient();

                    var config = trigger == SystemAmbientTrigger.LockOrSleep
                        ? settings.LockScreenAmbient
                        : settings.IdleAmbient;

                    // PipelineManager zatrzymuje WGC/Audio/CustomEffects i zwalnia sesję live ({"live":false}).
                    // Jeśli UsePreset == true, PipelineManager NIE wysyła SetEffectAsync — nie ma wyścigu HTTP.
                    if (pipelineManager is not null)
                    {
                        pipelineManager.EnterAmbientMode(config);
                    }
                    else if (ledSender is not null)
                    {
                        try
                        {
                            ledSender.SetLiveOverrideAsync(false).Wait(TimeSpan.FromMilliseconds(800));
                        }
                        catch { }
                    }

                    if (config.IsEnabled && config.UsePreset && config.PresetId > 0)
                    {
                        _ = ActivateAmbientPresetWithRetryAsync(config.PresetId, epoch);

                        SetStatus(EngineStatusInfo.Ambient(
                            $"Tryb ambientowy ({trigger}), preset WLED nr {config.PresetId}, włączony={config.IsEnabled}"));
                    }
                    else
                    {
                        SetStatus(EngineStatusInfo.Ambient(
                            $"Tryb ambientowy ({trigger}), efekt WLED {config.EffectId}, włączony={config.IsEnabled}"));
                    }
                };
                stateWatcher.NormalModeRequested += () =>
                {
                    _ = RestoreAfterSystemWakeAsync(forceCaptureRestart: false);
                };
                stateWatcher.SystemResumeRequested += () =>
                {
                    _ = RestoreAfterSystemWakeAsync(forceCaptureRestart: true);
                };
                stateWatcher.SystemShutdownRequested += OnSystemShutdownRequested;

                InitializeProfileWatcher();
                ActivateDefaultProfile("połączenie z WLED");

                IsRunning = true;
                SetStatus(EngineStatusInfo.Running($"Połączono z WLED: {settings.EspIpAddress}. Przechwytywanie wyłączone."));
                return true;
            }
            catch (Exception ex)
            {
                IsRunning = false;
                SetStatus(EngineStatusInfo.Error($"Nie udało się połączyć z WLED: {ex.Message}"));
                return false;
            }
        }

        // Wywoływane przez SystemStateWatcher.SystemShutdownRequested (Shutdown/Restart/Logoff).
        // Windows daje aplikacji tylko kilka sekund na tę operację, więc gasimy diody i zamykamy
        // sieć maksymalnie szybko i synchronicznie - nie próbujemy przywracać żadnego stanu, bo
        // proces zaraz zginie wraz z końcem sesji Windows.
        private void OnSystemShutdownRequested()
        {
            Debug.WriteLine("[DIAG] OnSystemShutdownRequested - Windows zamyka sesję, gaszę WLED.");

            try
            {
                pipelineManager?.Stop();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] Wyjątek podczas Stop() pipeline przy shutdownie: {ex.Message}");
            }

            try
            {
                ledSender?.Close();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] Wyjątek podczas zamykania ledSender przy shutdownie: {ex.Message}");
            }

            IsRunning = false;
            SetStatus(EngineStatusInfo.Running("Zamknięto - system się wyłącza."));
        }

        public async Task<bool> StartCaptureAsync(IntPtr windowHandle)
        {
            if (windowHandle != IntPtr.Zero)
            {
                lastWindowHandle = windowHandle;
            }

            if (ledSender == null)
            {
                SetStatus(EngineStatusInfo.Error("Brak połączenia z WLED - nie można uruchomić przechwytywania."));
                return false;
            }

            if (IsCapturing)
            {
                SetStatus(EngineStatusInfo.Running("Przechwytywanie już aktywne."));
                return true;
            }

            SetStatus(EngineStatusInfo.Starting("Inicjalizacja przechwytywania..."));

            try
            {
                AppCapabilityAccessStatus borderlessAccess =
                    await GraphicsCaptureAccess.RequestAccessAsync(
                        GraphicsCaptureAccessKind.Borderless);

                bool canDisableCaptureBorder =
                    borderlessAccess == AppCapabilityAccessStatus.Allowed;

                Debug.WriteLine(
                    $"[DIAG] Borderless Capture: wynik zgody Windows = {borderlessAccess}.");

                GraphicsCaptureItem? item;
                IntPtr selectedMonitorHandle = IntPtr.Zero;

                if (settings.AutoStartWithDefaultMonitor)
                {
                    try
                    {
                        IntPtr hmonitor = IntPtr.Zero;

                        if (!string.IsNullOrWhiteSpace(settings.SelectedMonitorDeviceId))
                        {
                            hmonitor = MonitorCaptureHelper.FindMonitorHandleByDeviceName(settings.SelectedMonitorDeviceId);
                        }

                        if (hmonitor == IntPtr.Zero)
                        {
                            hmonitor = MonitorCaptureHelper.GetPrimaryMonitorHandle(windowHandle);
                        }

                        selectedMonitorHandle = hmonitor;
                        item = MonitorCaptureHelper.CreateItemForMonitor(hmonitor);
                        SetStatus(EngineStatusInfo.Starting("Automatycznie wybrano monitor."));
                    }
                    catch (Exception autoEx)
                    {
                        SetStatus(EngineStatusInfo.Starting($"Automatyczny wybór monitora nie powiódł się: {autoEx.Message}. Otwieram wybór ręczny..."));

                        var fallbackPicker = new GraphicsCapturePicker();
                        InitializeWithWindow.Initialize(fallbackPicker, windowHandle);
                        item = await fallbackPicker.PickSingleItemAsync();
                    }
                }
                else
                {
                    SetStatus(EngineStatusInfo.Starting("Oczekiwanie na wybór źródła przechwytywania..."));

                    var picker = new GraphicsCapturePicker();
                    InitializeWithWindow.Initialize(picker, windowHandle);
                    item = await picker.PickSingleItemAsync();
                }

                if (item == null)
                {
                    SetStatus(EngineStatusInfo.Running("Nie wybrano źródła - połączenie z WLED pozostaje aktywne."));
                    return false;
                }

                lastCapturedWidth = item.Size.Width;
                lastCapturedHeight = item.Size.Height;

                var zones = BuildZones(lastCapturedWidth, lastCapturedHeight);
                currentZones = zones;

                var newProcessor = new ImageProcessor(zones);
                newProcessor.SetSourceDimensions(lastCapturedWidth, lastCapturedHeight);
                ConfigureProcessorDynamics(newProcessor);
                ApplyProfileOrCalibration(newProcessor);
                imageProcessor = newProcessor;

                if (zones.Length != ledSender!.LedCount)
                {
                    ledSender.Reconfigure(zones.Length);
                }

                captureEngine?.Dispose();

                bool enableHdr = settings.HdrToneMappingMode switch
                {
                    HdrToneMappingMode.ForceHdr => true,
                    HdrToneMappingMode.Off => false,
                    _ => HdrDisplayDetector.IsMonitorHdr(selectedMonitorHandle)
                };

                (bool dsEnabled, int dsW, int dsH) = WgcCaptureEngine.GetDownscaleBounds(settings.GpuDownscaleQuality);
                if (!settings.EnableGpuDownscaling)
                {
                    dsEnabled = false;
                }

                captureEngine = new WgcCaptureEngine
                {
                    IsBorderRequired = !canDisableCaptureBorder,
                    EnableGpuDownscaling = dsEnabled,
                    DownscaleMaxWidth = dsW > 0 ? dsW : 640,
                    DownscaleMaxHeight = dsH > 0 ? dsH : 360,
                    MaxCaptureFps = settings.CaptureMaxFps,
                    EnableHdrCapture = enableHdr,
                    HdrAlgorithm = settings.HdrToneMappingAlgorithm,
                    HdrExposure = (float)Math.Clamp(settings.HdrExposure, 0.2, 4.0)
                };

                pipelineManager?.Dispose();
                pipelineManager = new PipelineManager(captureEngine, imageProcessor, ledSender, settings, zones.Length);
                pipelineManager.SetBlackBarDetectionEnabled(settings.EnableBlackBarDetection);
                pipelineManager.BlackBarInsetsChanged += OnBlackBarInsetsChanged;
                pipelineManager.Start();

                captureEngine.Start(item);

                IsCapturing = true;
                lastCanDisableCaptureBorder = canDisableCaptureBorder;
                RefreshRoomCanvasRuntime();

                profileWatcher?.ResetActiveProfile();

                SetStatus(EngineStatusInfo.Running($"Aktywne: {item.DisplayName} -> {settings.EspIpAddress}"));
                return true;
            }
            catch (Exception ex)
            {
                IsCapturing = false;
                SetStatus(EngineStatusInfo.Error($"Nie udało się uruchomić przechwytywania: {ex.Message}"));
                return false;
            }
        }

        public void StopCapture()
        {
            if (!IsCapturing) return;

            try
            {
                roomCanvasRuntime?.Stop();

                pipelineManager?.Dispose();
                pipelineManager = null;

                captureEngine?.Dispose();
                captureEngine = null;

                IsCapturing = false;
                SetStatus(EngineStatusInfo.Running("Przechwytywanie wstrzymane. Połączenie z WLED pozostaje aktywne."));
            }
            catch (Exception ex)
            {
                IsCapturing = false;
                SetStatus(EngineStatusInfo.Error($"Błąd podczas zatrzymywania przechwytywania: {ex.Message}"));
            }
        }

        public void ActivateProfile(AppProfile profile, string triggerSource)
        {
            if (profile is null)
            {
                return;
            }

            if (!IsRunning || ledSender is null)
            {
                Debug.WriteLine(
                    $"[DIAG] ActivateProfile pominięte dla '{profile.DisplayName}': brak połączenia z WLED.");

                return;
            }

            string profileName = string.IsNullOrWhiteSpace(profile.DisplayName)
                ? "Domyślny"
                : profile.DisplayName;

            try
            {
                if (profile.ActionType == ProfileActionType.StaticColor)
                {
                    _ = SetStaticColorWithTransitionAsync(
    profile.StaticColorR,
    profile.StaticColorG,
    profile.StaticColorB);

                    CurrentProfileName = profileName;
                    currentProfileId = profile.ProfileId;

                    SetStatus(EngineStatusInfo.Running(
                        $"Profil aktywny: {profileName} — stały kolor, źródło: {triggerSource}."));

                    ProfileChanged?.Invoke(CurrentProfileName);

                    Debug.WriteLine(
                        $"[DIAG] Aktywowano profil StaticColor '{profileName}', źródło: {triggerSource}.");

                    return;
                }

                if (profile.ActionType == ProfileActionType.WledEffect)
                {
                    _ = ActivateWledEffectAsync(
                        profile.WledEffectId,
                        profile.WledEffectSpeed,
                        profile.WledEffectIntensity,
                        profile.WledPaletteId,
                        (profile.WledPrimaryColorR,
                         profile.WledPrimaryColorG,
                         profile.WledPrimaryColorB),
                        (profile.WledSecondaryColorR,
                         profile.WledSecondaryColorG,
                         profile.WledSecondaryColorB),
                        profile.WledEffectBrightness);

                    pipelineManager?.NotifyDisplayModeChanged();

                    CurrentProfileName = profileName;
                    currentProfileId = profile.ProfileId;

                    SetStatus(EngineStatusInfo.Running(
                        $"Profil aktywny: {profileName} — efekt WLED, źródło: {triggerSource}."));

                    ProfileChanged?.Invoke(CurrentProfileName);

                    Debug.WriteLine(
                        $"[DIAG] Aktywowano profil WledEffect '{profileName}', źródło: {triggerSource}.");

                    return;
                }
                // NOWOŚĆ: aktywacja zapisanego w aplikacji webowej WLED presetu albo playlisty.
                // Wywołanie jest fire-and-forget (podobnie jak ActivateWledEffectAsync powyżej),
                // żeby ActivateProfile - wywoływane też synchronicznie z ProcessProfileWatcher -
                // nie blokowało się na żądaniu HTTP do urządzenia WLED.
                if (profile.ActionType == ProfileActionType.WledPreset)
                {
                    _ = wledPresetService.ActivatePresetAsync(settings.EspIpAddress, profile.WledPresetId);

                    pipelineManager?.NotifyDisplayModeChanged();
                    CurrentProfileName = profileName;
                    currentProfileId = profile.ProfileId;
                    SetStatus(EngineStatusInfo.Running(
                        $"Profil aktywny: {profileName} (preset WLED nr {profile.WledPresetId}), źródło: {triggerSource}."));
                    ProfileChanged?.Invoke(CurrentProfileName);
                    Debug.WriteLine(
                        $"[DIAG] Aktywowano profil WledPreset '{profileName}', preset={profile.WledPresetId}, źródło: {triggerSource}.");
                    return;
                }
                // ImageDsp: przywraca analizę obrazu tylko w już działającej sesji Video Sync.
                // Nie uruchamiamy tu StartCaptureAsync(), bo automatyczne profile nie mogą
                // wywoływać systemowego selektora monitora.
                if (!IsCapturing || currentZones is null || pipelineManager is null)
                {
                    CurrentProfileName = profileName;
                    currentProfileId = profile.ProfileId;

                    SetStatus(EngineStatusInfo.Running(
                        $"Profil „{profileName}” oczekuje na uruchomienie Video Sync."));

                    ProfileChanged?.Invoke(CurrentProfileName);

                    Debug.WriteLine(
                        $"[DIAG] Profil ImageDsp '{profileName}' oczekuje: Video Sync nie działa.");

                    return;
                }

                if (settings.ActiveDisplayMode != DisplayMode.VideoSync)
                {
                    _ = RestoreVideoSyncAfterProfileAsync(
                        pipelineManager,
                        profileName,
                        transitionToVideoSync: true);

                    Debug.WriteLine(
                        $"[DIAG] Profil ImageDsp '{profileName}' przywraca Video Sync.");
                }

                var newImageProcessor = new ImageProcessor(currentZones);

                if (imageProcessor is not null)
                {
                    newImageProcessor.SeedState(imageProcessor);
                }
                ConfigureProcessorDynamics(newImageProcessor);

                newImageProcessor.ApplyDspParameters(
                    profile.BrightnessPercent,
                    profile.SaturationBoost,
                    profile.SmoothingSpeedMs,
                    profile.BlackCutoffThreshold,
                    profile.ColorTemperatureKelvin,
                    profile.GammaValue);

                newImageProcessor.SetWallColorFromHex(
                    settings.WallColorHex,
                    settings.WallColorStrength);

                pipelineManager.ReplaceImageProcessor(newImageProcessor);
                imageProcessor = newImageProcessor;

                CurrentProfileName = profileName;
                currentProfileId = profile.ProfileId;

                SetStatus(EngineStatusInfo.Running(
                    $"Profil aktywny: {profileName}, źródło: {triggerSource}."));

                ProfileChanged?.Invoke(CurrentProfileName);

                Debug.WriteLine(
                    $"[DIAG] Aktywowano profil ImageDsp '{profileName}', źródło: {triggerSource}.");
            }
            catch (Exception ex)
            {
                SetStatus(EngineStatusInfo.Error(
                    $"Nie udało się zastosować profilu „{profileName}”: {ex.Message}"));

                Debug.WriteLine(
                    $"[DIAG] Błąd ActivateProfile dla '{profileName}': {ex}");
            }
        }

        public void PreviewProfile(AppProfile profile)
        {
            if (profile == null)
            {
                return;
            }

            if (currentZones == null || pipelineManager == null)
            {
                SetStatus(EngineStatusInfo.Stopped(
                    "Podgląd profilu jest dostępny po uruchomieniu Video Sync."));

                return;
            }

            isProfilePreviewActive = true;

            ActivateProfile(profile, "podgląd na żywo");
        }

        public void EndProfilePreview()
        {
            if (!isProfilePreviewActive)
            {
                return;
            }

            isProfilePreviewActive = false;

            profileWatcher?.ResetActiveProfile();

            Debug.WriteLine(
                "[DIAG] AppEngineHost: zakończono podgląd profilu; przywracam automatyczny wybór profilu.");
        }
        public void ActivateDefaultProfile(string triggerSource = "domyślny")
        {
            var defaultProfile = settings.DefaultProfile ?? new AppProfile
            {
                DisplayName = "Domyślny",
                IsBuiltInDefault = true,
                BrightnessPercent = 100,
                SaturationBoost = 1.0,
                SmoothingSpeedMs = 120,
                BlackCutoffThreshold = 8,
                ColorTemperatureKelvin = 6500,
                GammaValue = 2.2
            };

            if (pipelineManager != null)
            {
                ActivateProfile(defaultProfile, triggerSource);
            }
            else
            {
                CurrentProfileName = string.IsNullOrWhiteSpace(defaultProfile.DisplayName)
                    ? "Domyślny"
                    : defaultProfile.DisplayName;

                currentProfileId = defaultProfile.ProfileId;

                ProfileChanged?.Invoke(CurrentProfileName);
            }
        }

        public void ApplyGeometrySettings()
        {
            if (!IsCapturing || lastCapturedWidth == 0 || lastCapturedHeight == 0)
            {
                SetStatus(EngineStatusInfo.Stopped("Geometria zapisana. Zostanie zastosowana przy następnym starcie przechwytywania."));
                return;
            }

            try
            {
                var zones = BuildZones(lastCapturedWidth, lastCapturedHeight);
                currentZones = zones;

                int previousLedCount = ledSender?.LedCount ?? -1;

                var newProcessor = new ImageProcessor(zones);
                newProcessor.SetSourceDimensions(lastCapturedWidth, lastCapturedHeight);

                // FIX (ten sam mechanizm jak w OnBlackBarInsetsChanged) - zachowujemy
                // płynność EMA przy ręcznej zmianie geometrii, o ile liczba LED nie
                // zmieniła się (SeedState samo sprawdza zgodność długości tablic).
                if (imageProcessor is not null)
                {
                    newProcessor.SeedState(imageProcessor);
                }

                ConfigureProcessorDynamics(newProcessor);
                ApplyProfileOrCalibration(newProcessor);
                imageProcessor = newProcessor;

                if (zones.Length != previousLedCount)
                {
                    ledSender?.Reconfigure(zones.Length);

                    pipelineManager?.Dispose();
                    pipelineManager = new PipelineManager(captureEngine!, imageProcessor, ledSender!, settings, zones.Length);
                    pipelineManager.SetBlackBarDetectionEnabled(settings.EnableBlackBarDetection);
                    pipelineManager.BlackBarInsetsChanged += OnBlackBarInsetsChanged;
                    pipelineManager.Start();

                    SetStatus(EngineStatusInfo.Running($"Geometria została zastosowana na żywo. Nowa liczba diod: {zones.Length}."));
                }
                else
                {
                    pipelineManager?.ReplaceImageProcessor(newProcessor);
                    SetStatus(EngineStatusInfo.Running("Geometria została zastosowana na żywo."));
                }
            }
            catch (Exception ex)
            {
                SetStatus(EngineStatusInfo.Error($"Błąd podczas zastosowania geometrii: {ex.Message}"));
            }
        }

        private void ApplyProfileOrCalibration(ImageProcessor newProcessor)
        {
            if (!string.IsNullOrWhiteSpace(currentProfileId))
            {
                var activeProfile = settings.Profiles?.Find(p =>
                    string.Equals(p.ProfileId, currentProfileId, StringComparison.Ordinal));

                if (activeProfile != null)
                {
                    newProcessor.ApplyDspParameters(
                        activeProfile.BrightnessPercent,
                        activeProfile.SaturationBoost,
                        activeProfile.SmoothingSpeedMs,
                        activeProfile.BlackCutoffThreshold,
                        activeProfile.ColorTemperatureKelvin,
                        activeProfile.GammaValue);

                    newProcessor.SetWallColorFromHex(settings.WallColorHex, settings.WallColorStrength);
                    return;
                }
            }

            ApplyColorCalibrationToProcessor(newProcessor);
        }

        private CaptureZone[] BuildZones(
            int width,
            int height,
            BlackBarInsets insets = default)
        {
            return processorConfigurator.BuildZones(settings, width, height, insets);
        }

        private void OnBlackBarInsetsChanged(BlackBarInsets insets)
        {
            // Jeśli aktywny jest GPU Downscaling, przeliczamy wykryte czarne pasy z rozdzielczości
            // przeskalowanej z powrotem na natywną przestrzeń stref monitora.
            if (captureEngine is { IsGpuDownscalingActive: true, OutputWidth: > 0, OutputHeight: > 0 } &&
                lastCapturedWidth > 0 && lastCapturedHeight > 0)
            {
                double sx = lastCapturedWidth / (double)captureEngine.OutputWidth;
                double sy = lastCapturedHeight / (double)captureEngine.OutputHeight;
                insets = new BlackBarInsets(
                    (int)Math.Round(insets.Top * sy),
                    (int)Math.Round(insets.Bottom * sy),
                    (int)Math.Round(insets.Left * sx),
                    (int)Math.Round(insets.Right * sx));
            }

            currentInsets = insets;

            if (!IsCapturing || lastCapturedWidth == 0 || lastCapturedHeight == 0)
            {
                return;
            }

            try
            {
                var zones = BuildZones(lastCapturedWidth, lastCapturedHeight, currentInsets);
                currentZones = zones;

                var newProcessor = new ImageProcessor(zones);
                newProcessor.SetSourceDimensions(lastCapturedWidth, lastCapturedHeight);

                // FIX (migotanie): bez tego wywołania nowy processor startował z EMA
                // wyzerowanym do czerni (previousR/G/B = 0) przy KAŻDEJ zmianie wykrytych
                // insetów - nawet fałszywej, spowodowanej przejściową anomalią w detekcji
                // black barów - co dawało realny, widoczny skok do czerni i płynny powrót
                // (efekt "mrygnięcia"). SeedState kopiuje stan wygładzania ze starego
                // processora, więc zmiana geometrii stref nie przerywa płynności światła.
                if (imageProcessor is not null)
                {
                    newProcessor.SeedState(imageProcessor);
                }

                ConfigureProcessorDynamics(newProcessor);
                ApplyProfileOrCalibration(newProcessor);

                pipelineManager?.ReplaceImageProcessor(newProcessor);
                imageProcessor = newProcessor;
            }
            catch (Exception)
            {
            }
        }

        public void SetBlackBarDetectionEnabled(bool enabled)
        {
            blackBarDetector.IsEnabled = enabled;
            pipelineManager?.SetBlackBarDetectionEnabled(enabled);
        }
        public void SetBlackBarDetectionParameters(byte threshold, double minRatio)
        {
            blackBarDetector.BlackThreshold = threshold;
            blackBarDetector.MinBlackRatio = minRatio;
            pipelineManager?.SetBlackBarDetectionParameters(threshold, minRatio);
        }
        private void InitializeProfileWatcher()
        {
            Debug.WriteLine($"[DIAG] EvaluateActiveProfile wywołane o {DateTime.Now:HH:mm:ss.fff}");

            if (profileWatcher != null)
            {
                return;
            }

            var defaultProfile = settings.DefaultProfile ?? new AppProfile
            {
                DisplayName = "Domyślny",
                IsBuiltInDefault = true
            };

            profileWatcher = new ProcessProfileWatcher(defaultProfile, TimeSpan.FromMilliseconds(500));
            profileWatcher.SetProfiles(settings.Profiles);
            profileWatcher.OnProfileActivationRequested += OnProfileActivationRequested;
            profileWatcher.Start();
        }

        public void RefreshProfileList()
        {
            try
            {
                // ProcessProfileWatcher dostaje DefaultProfile w konstruktorze.
                // Samo SetProfiles() odświeża tylko profile przypisane do aplikacji,
                // ale nie aktualizuje fallbackProfile. Tworzymy watcher od nowa,
                // aby przejął aktualny settings.DefaultProfile.
                profileWatcher?.Dispose();
                profileWatcher = null;

                InitializeProfileWatcher();

                // Nie wymuszamy tu od razu profilu domyślnego na WLED.
                // Watcher oceni aktywne okno po swoim cyklu 500 ms + debounce.
                profileWatcher?.ResetActiveProfile();

                Debug.WriteLine(
                    "[DIAG] AppEngineHost: odświeżono profile oraz domyślny profil watchera.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[DIAG] AppEngineHost: błąd odświeżania profili: {ex}");
            }
        }

        private void OnProfileActivationRequested(
    object? sender,
    ProfileActivatedEventArgs e)
        {
            if (e?.Profile is null)
            {
                return;
            }

            if (isProfilePreviewActive)
            {
                Debug.WriteLine(
                    "[DIAG] Automatyczna zmiana profilu pominięta: trwa podgląd na żywo.");

                return;
            }

            if (isAmbientModeActive)
            {
                Debug.WriteLine(
                    "[DIAG] Automatyczna zmiana profilu pominięta: trwa tryb ambientowy.");

                return;
            }

            if (!IsRunning || ledSender is null)
            {
                Debug.WriteLine(
                    $"[DIAG] Automatyczna zmiana profilu '{e.Profile.DisplayName}' pominięta: brak WLED.");

                return;
            }

            ActivateProfile(e.Profile, e.TriggeringProcessName);
        }

        private void ApplyColorCalibrationToProcessor(ImageProcessor processor)
        {
            var profile = settings.DefaultProfile;
            if (profile == null)
            {
                return;
            }

            processor.ApplyColorCalibration(
                profile.BrightnessPercent,
                profile.SaturationBoost,
                profile.BlackCutoffThreshold,
                profile.ColorTemperatureKelvin,
                profile.GammaValue);

            processor.SetWallColorFromHex(settings.WallColorHex, settings.WallColorStrength);
        }

        public void ApplyLiveColorCalibration()
        {
            if (imageProcessor == null)
            {
                return;
            }

            ApplyColorCalibrationToProcessor(imageProcessor);

            if (string.Equals(CurrentProfileName, "Domyślny", StringComparison.OrdinalIgnoreCase))
            {
                ProfileChanged?.Invoke(CurrentProfileName);
            }
        }
        private void SaveAmbientDisplaySnapshot()
        {
            // Zapisujemy snapshot tylko przy pierwszym wejściu w stan ambientowy (np. Idle).
            // Późniejsze przejście Idle -> LockOrSleep nie może nadpisać pierwotnego trybu sprzed bezczynności.
            if (preAmbientSnapshot.HasValue)
            {
                return;
            }

            preAmbientPresetId = settings.ActiveWledPresetId;

            preAmbientSnapshot = new AmbientDisplaySnapshot(
                settings.ActiveDisplayMode,
                IsCapturing,
                settings.LastWledEffectId,
                settings.LastWledPaletteId,
                settings.LastWledSpeed,
                settings.LastWledIntensity,
                settings.LastWledBrightness,
                (settings.LastWledPrimaryColorR, settings.LastWledPrimaryColorG, settings.LastWledPrimaryColorB),
                (settings.LastWledSecondaryColorR, settings.LastWledSecondaryColorG, settings.LastWledSecondaryColorB),
                (settings.StaticColorR, settings.StaticColorG, settings.StaticColorB),
                settings.AudioReactiveMode,
                CloneAudioReactiveSettings(settings.AudioReactiveSettings ?? new AudioReactiveSettings()));
        }

        private async Task ActivateAmbientPresetWithRetryAsync(int presetId, long epoch)
        {
            const int maxAttempts = 2;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (!isAmbientModeActive || Interlocked.Read(ref ambientEpoch) != epoch)
                {
                    return;
                }

                try
                {
                    bool ok = await wledPresetService.ActivatePresetAsync(settings.EspIpAddress, presetId);
                    if (ok)
                    {
                        Debug.WriteLine($"[DIAG] Ambient: aktywowano preset WLED nr {presetId} (próba {attempt}/{maxAttempts}).");
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[DIAG] Ambient: błąd aktywacji presetu WLED nr {presetId} (próba {attempt}/{maxAttempts}): {ex.Message}");
                }

                if (attempt < maxAttempts)
                {
                    await Task.Delay(250);
                }
            }
        }

        private async Task<bool> RestartCaptureAfterWakeAsync(long expectedEpoch)
        {
            if (ledSender is null || !IsRunning)
            {
                return false;
            }

            const int maxAttempts = 4;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (Interlocked.Read(ref ambientEpoch) != expectedEpoch)
                {
                    return false;
                }

                try
                {
                    IntPtr hmonitor = IntPtr.Zero;
                    if (!string.IsNullOrWhiteSpace(settings.SelectedMonitorDeviceId))
                    {
                        hmonitor = MonitorCaptureHelper.FindMonitorHandleByDeviceName(settings.SelectedMonitorDeviceId);
                    }

                    if (hmonitor == IntPtr.Zero)
                    {
                        hmonitor = MonitorCaptureHelper.GetPrimaryMonitorHandle(lastWindowHandle);
                    }

                    if (hmonitor == IntPtr.Zero)
                    {
                        Debug.WriteLine($"[DIAG] Resume: brak dostępnego uchwytu monitora (próba {attempt}/{maxAttempts}).");
                        if (attempt < maxAttempts) await Task.Delay(1000);
                        continue;
                    }

                    GraphicsCaptureItem item = MonitorCaptureHelper.CreateItemForMonitor(hmonitor);

                    lastCapturedWidth = item.Size.Width;
                    lastCapturedHeight = item.Size.Height;

                    var zones = BuildZones(lastCapturedWidth, lastCapturedHeight);
                    currentZones = zones;

                    var newProcessor = new ImageProcessor(zones);
                    newProcessor.SetSourceDimensions(lastCapturedWidth, lastCapturedHeight);
                    ConfigureProcessorDynamics(newProcessor);
                    ApplyProfileOrCalibration(newProcessor);
                    imageProcessor = newProcessor;

                    if (zones.Length != ledSender.LedCount)
                    {
                        ledSender.Reconfigure(zones.Length);
                    }

                    pipelineManager?.Dispose();
                    pipelineManager = null;

                    captureEngine?.Dispose();
                    captureEngine = null;

                    bool enableHdr = settings.HdrToneMappingMode switch
                    {
                        HdrToneMappingMode.ForceHdr => true,
                        HdrToneMappingMode.Off => false,
                        _ => HdrDisplayDetector.IsMonitorHdr(hmonitor)
                    };

                    (bool dsEnabled, int dsW, int dsH) = WgcCaptureEngine.GetDownscaleBounds(settings.GpuDownscaleQuality);
                    if (!settings.EnableGpuDownscaling)
                    {
                        dsEnabled = false;
                    }

                    captureEngine = new WgcCaptureEngine
                    {
                        IsBorderRequired = !lastCanDisableCaptureBorder,
                        EnableGpuDownscaling = dsEnabled,
                        DownscaleMaxWidth = dsW > 0 ? dsW : 640,
                        DownscaleMaxHeight = dsH > 0 ? dsH : 360,
                        MaxCaptureFps = settings.CaptureMaxFps,
                        EnableHdrCapture = enableHdr,
                        HdrAlgorithm = settings.HdrToneMappingAlgorithm,
                        HdrExposure = (float)Math.Clamp(settings.HdrExposure, 0.2, 4.0)
                    };

                    pipelineManager = new PipelineManager(captureEngine, imageProcessor, ledSender, settings, zones.Length);
                    pipelineManager.SetBlackBarDetectionEnabled(settings.EnableBlackBarDetection);
                    pipelineManager.BlackBarInsetsChanged += OnBlackBarInsetsChanged;
                    pipelineManager.Start();

                    captureEngine.Start(item);
                    IsCapturing = true;

                    Debug.WriteLine($"[DIAG] Resume: pomyślnie odtworzono sesję WGC ({item.DisplayName}, {lastCapturedWidth}x{lastCapturedHeight}) w próbie {attempt}/{maxAttempts}.");
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[DIAG] Resume: błąd odtwarzania WGC (próba {attempt}/{maxAttempts}): {ex.Message}");
                    if (attempt < maxAttempts)
                    {
                        await Task.Delay(1000);
                    }
                }
            }

            return false;
        }

        public async Task<bool> RestorePreviousDisplayModeAsync()
        {
            if (preAmbientSnapshot is not AmbientDisplaySnapshot snapshot)
            {
                Debug.WriteLine(
                    "[DIAG] AppEngineHost: brak snapshotu trybu sprzed uśpienia/ambientu.");

                return false;
            }

            try
            {
                switch (snapshot.Mode)
                {
                    case DisplayMode.StaticColor:
                        await SetStaticColorWithTransitionAsync(
                            snapshot.StaticColor.R,
                            snapshot.StaticColor.G,
                            snapshot.StaticColor.B);

                        break;

                    case DisplayMode.AudioReactive:
                        await ApplyAudioReactiveModeAsync(
                            snapshot.AudioReactiveMode,
                            snapshot.AudioReactiveSettings);

                        break;

                    case DisplayMode.CustomEffects:
                        await ApplyCustomEffectsModeAsync();

                        break;

                    case DisplayMode.WledEffects:
                        if (preAmbientPresetId is int presetToRestore)
                        {
                            await ActivateWledPresetAsync(presetToRestore, setDisplayMode: true);
                        }
                        else
                        {
                            await ActivateWledEffectAsync(
                                snapshot.WledEffectId,
                                snapshot.WledSpeed,
                                snapshot.WledIntensity,
                                snapshot.WledPaletteId,
                                snapshot.WledPrimaryColor,
                                snapshot.WledSecondaryColor,
                                snapshot.WledBrightness);
                        }

                        break;

                    case DisplayMode.VideoSync:
                    default:
                        if (!IsCapturing || pipelineManager is null)
                        {
                            Debug.WriteLine(
                                "[DIAG] Resume: Video Sync nie może zostać przywrócony, " +
                                "ponieważ capture lub pipeline nie są aktywne.");

                            return false;
                        }

                        bool restored = await RestoreVideoSyncAfterWakeWithRetryAsync();
                        pipelineManager?.NotifyDisplayModeChanged();

                        if (!restored)
                        {
                            return false;
                        }

                        break;
                }

                Debug.WriteLine(
                    $"[DIAG] AppEngineHost: przywrócono tryb '{snapshot.Mode}' po wybudzeniu/odblokowaniu.");

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[DIAG] AppEngineHost: błąd podczas przywracania trybu po wybudzeniu: {ex}");

                return false;
            }
            finally
            {
                preAmbientSnapshot = null;
                preAmbientPresetId = null;
            }
        }

        private async Task RestoreAfterSystemWakeAsync(bool forceCaptureRestart = false)
        {
            await wakeRestoreGate.WaitAsync();
            long startEpoch = Interlocked.Read(ref ambientEpoch);

            try
            {
                if (!IsRunning)
                {
                    return;
                }

                bool shouldRestartCapture = forceCaptureRestart &&
                    (IsCapturing || (preAmbientSnapshot?.WasCapturing ?? false));

                if (shouldRestartCapture)
                {
                    await RestartCaptureAfterWakeAsync(startEpoch);
                }

                if (Interlocked.Read(ref ambientEpoch) != startEpoch)
                {
                    Debug.WriteLine("[DIAG] AppEngineHost: przerwano powrót po wybudzeniu — wykryto nową blokadę/uśpienie.");
                    return;
                }

                // 1. Odblokowuje przetwarzanie ramek WGC, ale nie steruje WLED.
                pipelineManager?.ExitAmbientMode();

                // 2. Wznawia Mapę Pokoju 2D (z restartem sesji WGC monitorów po uśpieniu).
                roomCanvasRuntime?.ResumeFromAmbient(lastCanDisableCaptureBorder, restartCaptures: forceCaptureRestart);

                // 3. Przywraca tryb sprzed uśpienia/blokady (VideoSync / StaticColor / Audio / CustomFX / WLED).
                bool restored = await RestorePreviousDisplayModeAsync();

                if (Interlocked.Read(ref ambientEpoch) != startEpoch)
                {
                    return;
                }

                if (!restored)
                {
                    Debug.WriteLine(
                        "[DIAG] AppEngineHost: nie przywrócono trybu po wybudzeniu/odblokowaniu (odblokowuję stan ambient).");
                }

                // 4. Zawsze odblokowujemy flagę ambientu, jeśli nie nadeszła nowa blokada —
                // zapobiega to trwałemu zacięciu w trybie ambientowym po chwilowym timeoucie Wi-Fi.
                isAmbientModeActive = false;

                if (IsCapturing && settings.ActiveDisplayMode == DisplayMode.VideoSync)
                {
                    profileWatcher?.ResetActiveProfile();
                }

                SetStatus(IsCapturing
                    ? EngineStatusInfo.Running("Przechwytywanie aktywne.")
                    : EngineStatusInfo.Running("Połączono z WLED, przechwytywanie wyłączone."));

                Debug.WriteLine(
                    $"[DIAG] AppEngineHost: zakończono przywracanie po wybudzeniu/odblokowaniu (forceCaptureRestart={forceCaptureRestart}).");
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[DIAG] AppEngineHost: błąd odtwarzania po wybudzeniu/odblokowaniu: {ex}");

                if (Interlocked.Read(ref ambientEpoch) == startEpoch)
                {
                    isAmbientModeActive = false;
                }
            }
            finally
            {
                wakeRestoreGate.Release();
            }
        }
        public async Task<bool> ActivateWledEffectAsync(
            int fxId,
            int speed,
            int intensity,
            int paletteId = 0,
            (byte R, byte G, byte B)? primaryColor = null,
            (byte R, byte G, byte B)? secondaryColor = null,
            int? brightness = null,
            int? custom1 = null,
            int? custom2 = null,
            int? custom3 = null,
            bool? check1 = null,
            bool? check2 = null,
            bool? check3 = null,
            CancellationToken cancellationToken = default)
        {
            if (ledSender == null) return false;

            settings.ActiveDisplayMode = DisplayMode.WledEffects;

            // Zastosowanie surowego efektu unieważnia wcześniej aktywowany preset.
            settings.ActiveWledPresetId = null;

            settings.LastWledEffectId = fxId;
            settings.LastWledPaletteId = paletteId;
            settings.LastWledSpeed = speed;
            settings.LastWledIntensity = intensity;
            settings.LastWledBrightness = brightness ?? settings.LastWledBrightness;
            settings.LastWledCustom1 = custom1 ?? settings.LastWledCustom1;
            settings.LastWledCustom2 = custom2 ?? settings.LastWledCustom2;
            settings.LastWledCustom3 = custom3 ?? settings.LastWledCustom3;
            settings.LastWledCheck1 = check1 ?? settings.LastWledCheck1;
            settings.LastWledCheck2 = check2 ?? settings.LastWledCheck2;
            settings.LastWledCheck3 = check3 ?? settings.LastWledCheck3;

            if (primaryColor.HasValue)
            {
                settings.LastWledPrimaryColorR = primaryColor.Value.R;
                settings.LastWledPrimaryColorG = primaryColor.Value.G;
                settings.LastWledPrimaryColorB = primaryColor.Value.B;
            }

            if (secondaryColor.HasValue)
            {
                settings.LastWledSecondaryColorR = secondaryColor.Value.R;
                settings.LastWledSecondaryColorG = secondaryColor.Value.G;
                settings.LastWledSecondaryColorB = secondaryColor.Value.B;
            }
            await ledSender.DisableRealtimeOverrideAsync(cancellationToken);

            int baseBrightness = brightness ?? settings.LastWledBrightness;

            int effectiveBrightness = ScaleWledBrightness(
                baseBrightness,
                settings.MasterBrightnessPercent);

            return await ledSender.SetEffectAsync(
                fxId,
                speed,
                intensity,
                paletteId,
                primaryColor,
                secondaryColor,
                effectiveBrightness,
                custom1,
                custom2,
                custom3,
                check1,
                check2,
                check3,
                cancellationToken);
        }
        // Aktywuje preset/playlistę zapisaną w WLED i zapamiętuje jej numer w ustawieniach
        // (ActiveWledPresetId), dzięki czemu autostart, wybudzenie i powrót z trybu ambient
        // mogą ją przywrócić zamiast ostatniego surowego efektu FX.
        // setDisplayMode = true (autostart, przywracanie): dodatkowo ustawia tryb WledEffects
        // i wyłącza realtime override, tak jak robi to ActivateWledEffectAsync.
        public async Task<bool> ActivateWledPresetAsync(
            int presetId,
            bool setDisplayMode = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (setDisplayMode)
                {
                    settings.ActiveDisplayMode = DisplayMode.WledEffects;

                    if (ledSender != null)
                    {
                        await ledSender.DisableRealtimeOverrideAsync(cancellationToken);
                    }
                }

                bool success = await wledPresetService.ActivatePresetAsync(settings.EspIpAddress, presetId);

                if (success)
                {
                    settings.ActiveWledPresetId = presetId;
                }

                return success;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] AppEngineHost: błąd aktywacji presetu WLED {presetId}: {ex}");
                return false;
            }
        }

        public async Task<bool> ActivateStaticColorAsync(
    byte red,
    byte green,
    byte blue,
    CancellationToken cancellationToken = default)
        {
            if (ledSender == null)
            {
                return false;
            }

            settings.ActiveDisplayMode = DisplayMode.StaticColor;
            settings.StaticColorR = red;
            settings.StaticColorG = green;
            settings.StaticColorB = blue;

            return await ledSender.SetEffectAsync(
                fxId: 0,
                speed: 0,
                intensity: 0,
                paletteId: 0,
                primaryColor: (red, green, blue),
                secondaryColor: (0, 0, 0),
                brightness: 255,
                cancellationToken: cancellationToken);
        }
        // Wariant wywoływany z UI (Dashboard) - przed przejściem do Static Color jawnie wyłącza
        // WLED realtime override, bo w tym miejscu WLED mógł wcześniej być w trybie efektu
        // sterowanego lokalnie na kontrolerze, a nie przez nasz strumień DDP. Sama logika
        // przejścia/ustawienia stanu jest scalona z ActivateProfile/CycleDisplayMode w jednej
        // metodzie kanonicznej (SetStaticColorWithTransitionAsync), żeby uniknąć duplikacji.
        public async Task<bool> ApplyStaticColorWithTransitionAsync(
    byte red,
    byte green,
    byte blue,
    CancellationToken cancellationToken = default)
        {
            bool realtimeOverrideDisabled =
                await DisableWledRealtimeOverrideAsync(cancellationToken);

            if (!realtimeOverrideDisabled)
            {
                Debug.WriteLine(
                    "[DIAG] Static Color: nie udało się wyłączyć realtime override.");
            }

            return await SetStaticColorWithTransitionAsync(red, green, blue, cancellationToken);
        }

        // Tryby wymagające silnika (Video Sync, Audio Reactive) działają w potoku przechwytywania.
        // Jeśli silnik jest zatrzymany, uruchamiamy go automatycznie przy wejściu w taki tryb.
        // Start jest możliwy tylko z włączonym "Automatycznie użyj głównego monitora" - inaczej
        // Windows wymagałby selektora monitora, którego nie wolno otwierać "w tle" (skrót
        // klawiszowy, scena). Bramka (SemaphoreSlim) chroni przed podwójnym startem, gdy
        // dwa żądania trafią do silnika niemal jednocześnie.
        private async Task<bool> EnsureCaptureForEngineModeAsync()
        {
            if (IsCapturing && pipelineManager is not null)
            {
                return true;
            }

            if (lastWindowHandle == IntPtr.Zero || ledSender is null)
            {
                SetStatus(EngineStatusInfo.Running(
                    "Silnik nie może wystartować automatycznie - brak połączenia z WLED."));

                return false;
            }

            if (!settings.AutoStartWithDefaultMonitor)
            {
                SetStatus(EngineStatusInfo.Running(
                    "Ten tryb wymaga uruchomionego silnika. Uruchom Ambilight ręcznie albo włącz " +
                    "w Ustawieniach opcję „Automatycznie użyj głównego monitora”."));

                return false;
            }

            await captureStartGate.WaitAsync();

            try
            {
                if (IsCapturing && pipelineManager is not null)
                {
                    return true;
                }

                Debug.WriteLine("[DIAG] Silnik zatrzymany - uruchamiam go automatycznie dla trybu wymagającego przechwytywania.");

                return await StartCaptureAsync(lastWindowHandle);
            }
            finally
            {
                captureStartGate.Release();
            }
        }

        public async Task<bool> ApplyVideoSyncWithTransitionAsync(
    CancellationToken cancellationToken = default)
        {
            if (!await EnsureCaptureForEngineModeAsync())
            {
                return false;
            }

            if (!IsCapturing || pipelineManager is null)
            {
                SetStatus(EngineStatusInfo.Running(
                    "Video Sync wymaga aktywnego przechwytywania ekranu."));

                return false;
            }

            if (Interlocked.Exchange(ref videoSyncTransitionInProgress, 1) != 0)
            {
                Debug.WriteLine(
                    "[DIAG] Video Sync: pominięto zduplikowane żądanie z interfejsu.");

                return true;
            }

            try
            {
                bool overrideDisabled =
                    await DisableWledRealtimeOverrideAsync(cancellationToken);

                if (!overrideDisabled)
                {
                    Debug.WriteLine(
                        "[DIAG] Video Sync: nie udało się wyłączyć realtime override.");
                }

                pipelineManager.TransitionToVideoSync();

                return true;
            }
            finally
            {
                Volatile.Write(ref videoSyncTransitionInProgress, 0);
            }
        }
        // Metoda kanoniczna dla przełączenia w Static Color: jeśli pipeline aktywnie przechwytuje
        // ekran, wykonuje płynne przejście (TransitionToStaticColor) bez przerywania strumienia
        // klatek; w przeciwnym razie ustawia kolor bezpośrednio przez ActivateStaticColorAsync.
        // Zastępuje wcześniejsze osobne ApplyStaticColorAsync/SetStaticColorWithTransitionAsync,
        // które miały identyczną logikę i różniły się tylko treścią logu diagnostycznego.
        public Task<bool> SetStaticColorWithTransitionAsync(
    byte red,
    byte green,
    byte blue,
    CancellationToken cancellationToken = default)
        {
            settings.ActiveDisplayMode = DisplayMode.StaticColor;
            settings.StaticColorR = red;
            settings.StaticColorG = green;
            settings.StaticColorB = blue;

            if (pipelineManager is not null && IsCapturing)
            {
                pipelineManager.TransitionToStaticColor(red, green, blue);

                Debug.WriteLine(
                    $"[DIAG] Static Color: płynne przejście pipeline do RGB({red}, {green}, {blue}).");

                return Task.FromResult(true);
            }

            return ActivateStaticColorAsync(red, green, blue, cancellationToken);
        }
        public async Task<bool> DisableWledRealtimeOverrideAsync(CancellationToken cancellationToken = default)
        {
            if (ledSender == null) return false;
            return await ledSender.DisableRealtimeOverrideAsync(cancellationToken);
        }

        /// <summary>
        /// Przekazuje sterowanie taśmą do WLED zgodnie z wybranym zachowaniem przy wyłączaniu
        /// aplikacji lub zamykaniu systemu Windows (powrót do ostatniego efektu, wybrany preset/efekt lub wyłączenie).
        /// </summary>
        public async Task ApplyShutdownWledBehaviorAsync(CancellationToken cancellationToken = default)
        {
            ShutdownWledBehavior behavior = settings.ShutdownWledBehavior;
            string primaryIp = (settings.EspIpAddress ?? string.Empty).Trim();
            int primaryLedCount = Math.Max(1, settings.LedCount);

            Stop();

            if (behavior == ShutdownWledBehavior.None)
            {
                return;
            }

            var targets = new List<(string Ip, int LedCount, bool IsPrimary)>();
            var seenIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(primaryIp) && seenIps.Add(primaryIp))
            {
                targets.Add((primaryIp, primaryLedCount, true));
            }

            if (settings.RoomCanvas?.Controllers is { Count: > 0 } controllers)
            {
                foreach (var controller in controllers)
                {
                    if (!controller.IsEnabled) continue;
                    string ip = (controller.IpAddress ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(ip) || !seenIps.Add(ip)) continue;

                    targets.Add((ip, Math.Max(1, controller.LedCount), false));
                }
            }

            if (targets.Count == 0)
            {
                return;
            }

            var tasks = new List<Task>(targets.Count);
            foreach (var target in targets)
            {
                tasks.Add(ApplyShutdownToControllerAsync(target.Ip, target.LedCount, target.IsPrimary, behavior, cancellationToken));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private async Task ApplyShutdownToControllerAsync(
            string ip,
            int ledCount,
            bool isPrimary,
            ShutdownWledBehavior behavior,
            CancellationToken cancellationToken)
        {
            try
            {
                using var shutdownSender = new WledDdpNetworkSender(ip, ledCount);

                if (behavior == ShutdownWledBehavior.TurnOffLeds)
                {
                    await shutdownSender.SetPowerAsync(false, cancellationToken).ConfigureAwait(false);
                    return;
                }

                // Zwalniamy tryb realtime na każdym kontrolerze, aby zarówno główny,
                // jak i dodatkowe sterowniki z Mapy Pokoju 2D natychmiast opuściły DDP.
                await shutdownSender.SetLiveOverrideAsync(false, cancellationToken).ConfigureAwait(false);
                await shutdownSender.DisableRealtimeOverrideAsync(cancellationToken).ConfigureAwait(false);

                if (!isPrimary)
                {
                    return;
                }

                switch (behavior)
                {
                    case ShutdownWledBehavior.ActivatePreset:
                        var presetService = new WledPresetService();
                        await presetService.ActivatePresetAsync(ip, Math.Max(1, settings.ShutdownWledPresetId), cancellationToken).ConfigureAwait(false);
                        break;

                    case ShutdownWledBehavior.ActivateEffect:
                        await shutdownSender.SetEffectAsync(
                            fxId: Math.Max(0, settings.ShutdownWledEffectId),
                            speed: settings.LastWledSpeed,
                            intensity: settings.LastWledIntensity,
                            paletteId: settings.LastWledPaletteId,
                            primaryColor: (settings.LastWledPrimaryColorR, settings.LastWledPrimaryColorG, settings.LastWledPrimaryColorB),
                            secondaryColor: (settings.LastWledSecondaryColorR, settings.LastWledSecondaryColorG, settings.LastWledSecondaryColorB),
                            brightness: settings.LastWledBrightness,
                            cancellationToken: cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SHUTDOWN] Błąd przekazania sterowania do WLED ({ip}): {ex.Message}");
            }
        }

        // Metoda kanoniczna dla przełączenia w Audio Reactive - analogiczna do
        // SetStaticColorWithTransitionAsync. Jeśli pipeline nie istnieje (silnik nigdy nie
        // uruchomiony/monitor nie wybrany), informuje o tym i nie przełącza trybu, bo
        // capture WASAPI bez działającego PipelineManager nie miałby dokąd wysłać ramek.
        public async Task<bool> ApplyAudioReactiveModeAsync(
            AudioReactiveMode mode,
            AudioReactiveSettings audioSettings,
            CancellationToken cancellationToken = default)
        {
            if (!await EnsureCaptureForEngineModeAsync())
            {
                return false;
            }

            if (pipelineManager is null)
            {
                SetStatus(EngineStatusInfo.Running(
                    "Audio Reactive wymaga wybrania monitora i uruchomienia silnika."));

                return false;
            }

            try
            {
                bool overrideDisabled = await DisableWledRealtimeOverrideAsync(cancellationToken);

                if (!overrideDisabled)
                {
                    Debug.WriteLine(
                        "[DIAG] Audio Reactive: nie udało się wyłączyć realtime override.");
                }

                settings.ActiveDisplayMode = DisplayMode.AudioReactive;
                settings.AudioReactiveMode = mode;
                settings.AudioReactiveSettings = audioSettings;

                pipelineManager.EnterAudioReactiveMode(mode, audioSettings);

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] Audio Reactive: aktywacja nie powiodła się: {ex.Message}");

                SetStatus(EngineStatusInfo.Error(
                    $"Nie udało się uruchomić Audio Reactive: {ex.Message}"));

                return false;
            }
        }

        // Aktualizuje tylko wybrany tryb efektu/pełną konfigurację bez ponownego przechodzenia
        // przez wyłączanie realtime override - używane, gdy Audio Reactive jest już aktywny i
        // użytkownik tylko zmienia efekt lub przesuwa slider w tym samym miejscu w UI.
        public void UpdateAudioReactiveParameters(
            AudioReactiveMode mode,
            AudioReactiveSettings audioSettings)
        {
            settings.AudioReactiveMode = mode;
            settings.AudioReactiveSettings = audioSettings;
            pipelineManager?.UpdateAudioReactiveParameters(mode, audioSettings);
        }

        public bool IsAudioReactiveModeActive => pipelineManager?.IsAudioReactiveModeActive ?? false;

        /// <summary>
        /// Zwraca ostatnią migawkę telemetrii Audio Reactive (widmo + kolory LED) lub null, gdy tryb audio nie jest aktywny.
        /// </summary>
        public (AudioSpectrumFrame Frame, RgbColor[] LedColors)? GetLatestAudioTelemetrySnapshot()
        {
            if (pipelineManager is null || !pipelineManager.IsAudioReactiveModeActive)
            {
                return null;
            }

            return pipelineManager.GetLatestAudioTelemetrySnapshot();
        }

        public async Task<bool> ApplyCustomEffectsModeAsync(CancellationToken cancellationToken = default)
        {
            if (!await EnsureCaptureForEngineModeAsync())
            {
                return false;
            }

            if (pipelineManager is null)
            {
                SetStatus(EngineStatusInfo.Running("Efekty C# wymagają wybrania monitora i uruchomienia silnika."));
                return false;
            }

            try
            {
                await DisableWledRealtimeOverrideAsync(cancellationToken);
                settings.ActiveDisplayMode = DisplayMode.CustomEffects;
                pipelineManager.EnterCustomEffectsMode();
                SetStatus(EngineStatusInfo.Running($"Efekty C# aktywne ({settings.CustomEffect})."));
                return true;
            }
            catch (Exception ex)
            {
                SetStatus(EngineStatusInfo.Error($"Nie udało się uruchomić Efektów C#: {ex.Message}"));
                return false;
            }
        }
        private async Task RestoreVideoSyncAfterProfileAsync(
    PipelineManager pipeline,
    string profileName,
    bool transitionToVideoSync = false)
        {
            try
            {
                bool realtimeOverrideDisabled =
                    await DisableWledRealtimeOverrideAsync();

                if (!realtimeOverrideDisabled)
                {
                    Debug.WriteLine(
                        $"[DIAG] Nie udało się wyłączyć realtime override przed powrotem do Video Sync: {profileName}.");
                }

                settings.ActiveDisplayMode = DisplayMode.VideoSync;

                if (transitionToVideoSync)
                {
                    pipeline.TransitionToVideoSync();
                }
                else
                {
                    pipeline.NotifyDisplayModeChanged();
                }

                Debug.WriteLine(
                    $"[DIAG] Video Sync przywrócony po profilu '{profileName}', " +
                    $"realtime override wyłączony={realtimeOverrideDisabled}.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[DIAG] Błąd przywracania Video Sync po profilu '{profileName}': {ex}");
            }
        }
        public async Task<bool> PreviewWledEffectAsync(
            int fxId,
            int speed,
            int intensity,
            int paletteId = 0,
            (byte R, byte G, byte B)? primaryColor = null,
            (byte R, byte G, byte B)? secondaryColor = null,
            int? brightness = null,
            int? custom1 = null,
            int? custom2 = null,
            int? custom3 = null,
            bool? check1 = null,
            bool? check2 = null,
            bool? check3 = null,
            CancellationToken cancellationToken = default)
        {
            if (ledSender == null) return false;

            return await ledSender.SetEffectAsync(
                fxId, speed, intensity, paletteId, primaryColor, secondaryColor, brightness,
                custom1, custom2, custom3, check1, check2, check3, cancellationToken);
        }
        public async System.Threading.Tasks.Task<bool> PreviewWledPresetAsync(
    int presetId,
    System.Threading.CancellationToken cancellationToken = default)
        {
            if (presetId <= 0)
            {
                return false;
            }

            return await wledPresetService.ActivatePresetAsync(settings.EspIpAddress, presetId, cancellationToken);
        }
        public async Task<List<string>> GetAvailableWledEffectsAsync()
        {
            if (ledSender != null)
            {
                return await ledSender.GetAvailableEffectsAsync();
            }

            try
            {
                using var probeSender = new WledDdpNetworkSender(settings.EspIpAddress, settings.LedCount);
                return await probeSender.GetAvailableEffectsAsync();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        public async Task<List<string>> GetAvailableWledPalettesAsync()
        {
            if (ledSender != null)
            {
                return await ledSender.GetAvailablePalettesAsync();
            }

            try
            {
                using var probeSender = new WledDdpNetworkSender(settings.EspIpAddress, settings.LedCount);
                return await probeSender.GetAvailablePalettesAsync();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        public async Task<List<WledEffectMetadata>> GetWledEffectMetadataAsync()
        {
            if (ledSender != null)
            {
                return await ledSender.GetEffectMetadataAsync();
            }

            try
            {
                using var probeSender = new WledDdpNetworkSender(settings.EspIpAddress, settings.LedCount);
                return await probeSender.GetEffectMetadataAsync();
            }
            catch (Exception)
            {
                return new List<WledEffectMetadata>();
            }
        }

        public double CaptureFps => pipelineManager?.CurrentCaptureFps ?? 0;
        public double SendFps => pipelineManager?.CurrentSendFps ?? 0;
        public bool IsBlackoutActive => isBlackoutActive;

        public RgbColor[] GetLatestLedColorsSnapshot() => pipelineManager?.GetLatestLedColorsSnapshot() ?? Array.Empty<RgbColor>();

        // FIX: teraz wywołuje ConfigureProcessorDynamics, żeby nowe parametry (peak-blend,
        // shadow boost, noise floor) trafiały do żywego procesora tak samo jak Attack/Decay/
        // Czułość/MinBrightness - jedna, spójna ścieżka konfiguracji.
        public void ApplyLiveSettings()
        {
            if (captureEngine is not null)
            {
                (bool dsEnabled, int dsW, int dsH) = WgcCaptureEngine.GetDownscaleBounds(settings.GpuDownscaleQuality);
                if (!settings.EnableGpuDownscaling)
                {
                    dsEnabled = false;
                }

                captureEngine.SetGpuDownscaling(dsEnabled, dsW > 0 ? dsW : 640, dsH > 0 ? dsH : 360);
                captureEngine.MaxCaptureFps = settings.CaptureMaxFps;
                captureEngine.HdrAlgorithm = settings.HdrToneMappingAlgorithm;
                captureEngine.HdrExposure = (float)Math.Clamp(settings.HdrExposure, 0.2, 4.0);
            }

            if (imageProcessor == null)
            {
                return;
            }

            ConfigureProcessorDynamics(imageProcessor);
        }

        // NOWOŚĆ: synchronizuje sesję "live" WLED w PipelineManagerze z aktualnie wybranym trybem
        // wyświetlania (Video Sync / Static Color / WLED Effects). Bezpieczne wywołanie nawet
        // gdy przechwytywanie nie jest aktywne - PipelineManager wtedy nic nie robi.
        public void NotifyDisplayModeChanged()
        {
            pipelineManager?.NotifyDisplayModeChanged();
        }
        private void SetStatus(EngineStatusInfo status)
        {
            CurrentStatus = status;
            StatusChanged?.Invoke(status);
        }
        private async Task<bool> RestoreVideoSyncAfterWakeWithRetryAsync()
        {
            const int maxAttempts = 6;
            TimeSpan retryDelay = TimeSpan.FromSeconds(1);

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    Debug.WriteLine(
                        $"[DIAG] Resume: próba {attempt}/{maxAttempts} przywrócenia Video Sync.");

                    bool restored = await ApplyVideoSyncWithTransitionAsync();

                    if (restored)
                    {
                        Debug.WriteLine(
                            $"[DIAG] Resume: Video Sync przywrócony w próbie {attempt}/{maxAttempts}.");

                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"[DIAG] Resume: próba {attempt}/{maxAttempts} nieudana: {ex.Message}");
                }

                if (attempt < maxAttempts)
                {
                    await Task.Delay(retryDelay);
                }
            }

            Debug.WriteLine(
                "[DIAG] Resume: nie udało się przywrócić Video Sync po wszystkich próbach.");

            return false;
        }
        /// <summary>
        /// Ustawia globalny końcowy mnożnik jasności 0–100%.
        /// Nie zmienia jasności profilu, statycznego koloru ani bazowej jasności efektu WLED.
        /// </summary>
        public async Task<bool> SetMasterBrightnessPercentAsync(
            int brightnessPercent,
            CancellationToken cancellationToken = default)
        {
            int normalizedBrightness = Math.Clamp(brightnessPercent, 0, 100);

            if (settings.MasterBrightnessPercent == normalizedBrightness)
            {
                return true;
            }

            settings.MasterBrightnessPercent = normalizedBrightness;

            try
            {
                switch (settings.ActiveDisplayMode)
                {
                    case DisplayMode.WledEffects:
                        if (ledSender is null)
                        {
                            return false;
                        }

                        int baseBrightness = settings.LastWledBrightness;
                        int effectiveBrightness = ScaleWledBrightness(
                            baseBrightness,
                            normalizedBrightness);

                        bool effectApplied = await ledSender.SetEffectAsync(
                            settings.LastWledEffectId,
                            settings.LastWledSpeed,
                            settings.LastWledIntensity,
                            settings.LastWledPaletteId,
                            (settings.LastWledPrimaryColorR,
                             settings.LastWledPrimaryColorG,
                             settings.LastWledPrimaryColorB),
                            (settings.LastWledSecondaryColorR,
                             settings.LastWledSecondaryColorG,
                             settings.LastWledSecondaryColorB),
                            effectiveBrightness,
                            settings.LastWledCustom1,
                            settings.LastWledCustom2,
                            settings.LastWledCustom3,
                            settings.LastWledCheck1,
                            settings.LastWledCheck2,
                            settings.LastWledCheck3,
                            cancellationToken);

                        if (!effectApplied)
                        {
                            Debug.WriteLine(
                                "[DIAG] Master Brightness: nie udało się zastosować jasności efektu WLED.");

                            return false;
                        }

                        break;

                    case DisplayMode.StaticColor:
                    case DisplayMode.VideoSync:
                        pipelineManager?.RefreshMasterBrightness();
                        break;
                }

                SetStatus(EngineStatusInfo.Running(
                    $"Jasność główna: {normalizedBrightness}%."));

                Debug.WriteLine(
                    $"[DIAG] Master Brightness: ustawiono {normalizedBrightness}%.");

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[DIAG] Master Brightness: błąd ustawiania {normalizedBrightness}%: {ex}");

                SetStatus(EngineStatusInfo.Error(
                    $"Nie udało się ustawić jasności głównej: {ex.Message}"));

                return false;
            }
        }

        /// <summary>
        /// Zwiększa Master Brightness o 5%. Z 0% przechodzi od razu na 5%.
        /// </summary>
        public Task<bool> IncreaseMasterBrightnessAsync(
            CancellationToken cancellationToken = default)
        {
            int current = settings.MasterBrightnessPercent;

            int target = current <= 0
                ? 5
                : Math.Min(100, current + 5);

            return SetMasterBrightnessPercentAsync(target, cancellationToken);
        }

        /// <summary>
        /// Zmniejsza Master Brightness o 5%, ale skrót nigdy nie schodzi poniżej 1%.
        /// Wartość 0% pozostaje dostępna tylko przez świadome ustawienie suwakiem.
        /// </summary>
        public Task<bool> DecreaseMasterBrightnessAsync(
            CancellationToken cancellationToken = default)
        {
            int current = settings.MasterBrightnessPercent;

            int target = current <= 1
                ? 1
                : Math.Max(1, current - 5);

            return SetMasterBrightnessPercentAsync(target, cancellationToken);
        }

        private static int ScaleWledBrightness(
            int baseBrightness,
            int masterBrightnessPercent)
        {
            int normalizedBase = Math.Clamp(baseBrightness, 0, 255);
            int normalizedMaster = Math.Clamp(masterBrightnessPercent, 0, 100);

            return (int)Math.Clamp(
                Math.Round(normalizedBase * normalizedMaster / 100.0),
                0,
                255);
        }
        /// <summary>
        /// Przelicza temperaturę barwową (Kelvin, zakres ok. 1000-12000K) na kolor RGB
        /// światła białego, zgodnie z klasycznym przybliżeniem promieniowania ciała czarnego
        /// (algorytm Tanner Helland). Wyniki są clampowane do 0-255 per kanał.
        /// </summary>
        private static (byte R, byte G, byte B) KelvinToRgb(float kelvin)
        {
            float temp = Math.Clamp(kelvin, 1000f, 12000f) / 100f;

            float red;
            float green;
            float blue;

            if (temp <= 66f)
            {
                red = 255f;
            }
            else
            {
                red = 329.698727446f * MathF.Pow(temp - 60f, -0.1332047592f);
            }

            if (temp <= 66f)
            {
                green = 99.4708025861f * MathF.Log(temp) - 161.1195681661f;
            }
            else
            {
                green = 288.1221695283f * MathF.Pow(temp - 60f, -0.0755148492f);
            }

            if (temp >= 66f)
            {
                blue = 255f;
            }
            else if (temp <= 19f)
            {
                blue = 0f;
            }
            else
            {
                blue = 138.5177312231f * MathF.Log(temp - 10f) - 305.0447927307f;
            }

            byte r = (byte)Math.Clamp(red, 0f, 255f);
            byte g = (byte)Math.Clamp(green, 0f, 255f);
            byte b = (byte)Math.Clamp(blue, 0f, 255f);

            return (r, g, b);
        }
        public void Stop()
        {
            try
            {
                lock (whitePresetTransitionLock)
                {
                    whitePresetTransitionCts?.Cancel();
                    whitePresetTransitionCts?.Dispose();
                    whitePresetTransitionCts = null;
                }
                isProfilePreviewActive = false;
                isAmbientModeActive = false;

                StopCapture();

                profileWatcher?.Dispose();
                profileWatcher = null;

                stateWatcher?.Dispose();
                stateWatcher = null;

                ledSender?.Close();
                ledSender?.Dispose();
                ledSender = null;

                imageProcessor = null;
                currentZones = null;

                IsRunning = false;
                CurrentProfileName = "Domyślny";
                currentProfileId = null;
                ProfileChanged?.Invoke(CurrentProfileName);

                SetStatus(EngineStatusInfo.Stopped("Ambilight został zatrzymany."));
            }
            catch (Exception ex)
            {
                IsRunning = false;
                SetStatus(EngineStatusInfo.Error(
                    $"Wystąpił błąd podczas zatrzymywania: {ex.Message}"));
            }
        }

        private AmbientDisplaySnapshot? preBlackoutSnapshot;
        private bool isBlackoutActive;

        /// <summary>
        /// Przełącza tryb wyświetlania w kolejności Video Sync -> Static Color -> WLED Effects -> Video Sync.
        /// Używane przez skrót globalny "mode.cycle". Reużywa istniejących ścieżek przejścia
        /// (ApplyVideoSyncWithTransitionAsync / SetStaticColorWithTransitionAsync / ActivateWledEffectAsync),
        /// żeby zachować tę samą płynność i logikę realtime override, co przy zmianie z UI.
        /// </summary>
        public async Task<bool> CycleDisplayModeAsync(CancellationToken cancellationToken = default)
        {
            if (!IsRunning)
            {
                Debug.WriteLine("[DIAG] CycleDisplayModeAsync: pominięto, brak połączenia z WLED.");
                return false;
            }

            try
            {
                switch (settings.ActiveDisplayMode)
                {
                    case DisplayMode.VideoSync:
                        bool switchedToStatic = await SetStaticColorWithTransitionAsync(
                            settings.StaticColorR,
                            settings.StaticColorG,
                            settings.StaticColorB,
                            cancellationToken);

                        Debug.WriteLine($"[DIAG] CycleDisplayModeAsync: VideoSync -> StaticColor ({switchedToStatic}).");
                        return switchedToStatic;

                    case DisplayMode.StaticColor:
                        var primaryColor = (settings.LastWledPrimaryColorR, settings.LastWledPrimaryColorG, settings.LastWledPrimaryColorB);
                        var secondaryColor = (settings.LastWledSecondaryColorR, settings.LastWledSecondaryColorG, settings.LastWledSecondaryColorB);

                        bool switchedToWled = await ActivateWledEffectAsync(
                            settings.LastWledEffectId,
                            settings.LastWledSpeed,
                            settings.LastWledIntensity,
                            settings.LastWledPaletteId,
                            primaryColor,
                            secondaryColor,
                            settings.LastWledBrightness,
                            settings.LastWledCustom1,
                            settings.LastWledCustom2,
                            settings.LastWledCustom3,
                            settings.LastWledCheck1,
                            settings.LastWledCheck2,
                            settings.LastWledCheck3,
                            cancellationToken);

                        pipelineManager?.NotifyDisplayModeChanged();

                        Debug.WriteLine($"[DIAG] CycleDisplayModeAsync: StaticColor -> WledEffects ({switchedToWled}).");
                        return switchedToWled;

                    case DisplayMode.WledEffects:
                    default:
                        if (!await EnsureCaptureForEngineModeAsync())
                        {
                            Debug.WriteLine("[DIAG] CycleDisplayModeAsync: WledEffects -> VideoSync pominięte (nie udało się uruchomić silnika).");
                            return false;
                        }

                        bool switchedToVideoSync = await ApplyVideoSyncWithTransitionAsync(cancellationToken);

                        Debug.WriteLine($"[DIAG] CycleDisplayModeAsync: WledEffects -> VideoSync ({switchedToVideoSync}).");
                        return switchedToVideoSync;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] CycleDisplayModeAsync: błąd przełączania trybu: {ex}");
                SetStatus(EngineStatusInfo.Error($"Nie udało się przełączyć trybu: {ex.Message}"));
                return false;
            }
        }

        /// <summary>
        /// Przełącza (toggle) tymczasowe wygaszenie LED do czerni, zachowując pełny stan poprzedniego
        /// trybu (Video Sync / Static Color / WLED Effects wraz z parametrami). Drugie wywołanie tego
        /// samego skrótu przywraca dokładnie ten stan - reużywa mechanizmu snapshotu z trybu ambientowego
        /// (SaveAmbientDisplaySnapshot / RestorePreviousDisplayModeAsync), zamiast trwale nadpisywać
        /// ActiveDisplayMode, żeby użytkownik nie musiał ręcznie przywracać trybu po Blackout.
        /// </summary>
        public async Task<bool> ToggleBlackoutAsync(CancellationToken cancellationToken = default)
        {
            if (!IsRunning || ledSender is null)
            {
                Debug.WriteLine("[DIAG] ToggleBlackoutAsync: pominięto, brak połączenia z WLED.");
                return false;
            }

            try
            {
                if (isBlackoutActive)
                {
                    if (preBlackoutSnapshot is not AmbientDisplaySnapshot snapshot)
                    {
                        isBlackoutActive = false;
                        Debug.WriteLine("[DIAG] ToggleBlackoutAsync: brak snapshotu, nie mogę przywrócić stanu.");
                        return false;
                    }

                    switch (snapshot.Mode)
                    {
                        case DisplayMode.StaticColor:
                            await ActivateStaticColorAsync(
                                snapshot.WledPrimaryColor.R,
                                snapshot.WledPrimaryColor.G,
                                snapshot.WledPrimaryColor.B,
                                cancellationToken);
                            break;

                        case DisplayMode.WledEffects:
                            await ActivateWledEffectAsync(
                                snapshot.WledEffectId,
                                snapshot.WledSpeed,
                                snapshot.WledIntensity,
                                snapshot.WledPaletteId,
                                snapshot.WledPrimaryColor,
                                snapshot.WledSecondaryColor,
                                snapshot.WledBrightness,
                                cancellationToken: cancellationToken);

                            pipelineManager?.NotifyDisplayModeChanged();
                            break;

                        case DisplayMode.VideoSync:
                        default:
                            if (IsCapturing && pipelineManager is not null)
                            {
                                await ApplyVideoSyncWithTransitionAsync(cancellationToken);
                            }
                            break;
                    }

                    isBlackoutActive = false;
                    preBlackoutSnapshot = null;

                    SetStatus(EngineStatusInfo.Running("Blackout wyłączony, przywrócono poprzedni tryb."));
                    Debug.WriteLine("[DIAG] ToggleBlackoutAsync: przywrócono stan sprzed wygaszenia.");
                    return true;
                }

                preBlackoutSnapshot = new AmbientDisplaySnapshot(
                    settings.ActiveDisplayMode,
                    IsCapturing,
                    settings.LastWledEffectId,
                    settings.LastWledPaletteId,
                    settings.LastWledSpeed,
                    settings.LastWledIntensity,
                    settings.LastWledBrightness,
                    (settings.LastWledPrimaryColorR, settings.LastWledPrimaryColorG, settings.LastWledPrimaryColorB),
                    (settings.LastWledSecondaryColorR, settings.LastWledSecondaryColorG, settings.LastWledSecondaryColorB),
                    (settings.StaticColorR, settings.StaticColorG, settings.StaticColorB),
                    settings.AudioReactiveMode,
                    CloneAudioReactiveSettings(settings.AudioReactiveSettings ?? new AudioReactiveSettings()));

                if (pipelineManager is not null && IsCapturing)
                {
                    pipelineManager.TransitionToStaticColor(0, 0, 0);
                }
                else
                {
                    await ledSender.SetEffectAsync(
                        fxId: 0,
                        speed: 0,
                        intensity: 0,
                        paletteId: 0,
                        primaryColor: (0, 0, 0),
                        secondaryColor: (0, 0, 0),
                        brightness: 0,
                        cancellationToken: cancellationToken);
                }

                isBlackoutActive = true;

                SetStatus(EngineStatusInfo.Running("Blackout aktywny — światło wygaszone."));
                Debug.WriteLine("[DIAG] ToggleBlackoutAsync: wygaszono LED, zapisano snapshot poprzedniego stanu.");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] ToggleBlackoutAsync: błąd: {ex}");
                SetStatus(EngineStatusInfo.Error($"Blackout nie powiódł się: {ex.Message}"));
                return false;
            }
        }

        /// <summary>
        /// Przełącza temperaturę światła białego (ColorTemperatureKelvin) aktywnego profilu w ustalonym
        /// cyklu: 2700K -> 4000K -> 5000K -> 6500K -> 9300K -> z powrotem do 2700K. Modyfikuje profil
        /// wskazywany przez currentProfileId (albo DefaultProfile, jeśli żaden nie jest aktywny) i od razu
        /// re-aplikuje go przez ActivateProfile, żeby zmiana była widoczna na żywo na diodach LED.
        /// </summary>
        public int CycleWhitePreset()
        {
            try
            {
                int currentIndex = Array.IndexOf(
                    WhitePresetKelvinCycle,
                    settings.LastWhitePresetKelvin);

                int nextIndex = currentIndex >= 0
                    ? (currentIndex + 1) % WhitePresetKelvinCycle.Length
                    : 0;

                int targetKelvin = WhitePresetKelvinCycle[nextIndex];

                settings.LastWhitePresetKelvin = targetKelvin;

                (byte r, byte g, byte b) = KelvinToRgb(targetKelvin);

                _ = SetStaticColorWithTransitionAsync(r, g, b);

                SetStatus(
                    EngineStatusInfo.Running(
                        $"Temperatura światła: {targetKelvin}K."));

                Debug.WriteLine(
                    $"[DIAG] CycleWhitePreset: -> {targetKelvin}K, RGB({r}, {g}, {b}), " +
                    "tryb Static Color.");

                return targetKelvin;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[DIAG] CycleWhitePreset: błąd: {ex}");

                return 0;
            }
        }
        private void StartWhitePresetTransition(int targetKelvin)
        {
            ImageProcessor? processor = imageProcessor;

            if (processor is null)
            {
                Debug.WriteLine(
                    "[DIAG] WhitePresetTransition: brak aktywnego ImageProcessor; " +
                    "preset zostanie zastosowany przy następnym uruchomieniu Video Sync.");

                currentWhitePresetTransitionKelvin = targetKelvin;
                return;
            }

            CancellationToken token;
            float startKelvin;

            lock (whitePresetTransitionLock)
            {
                whitePresetTransitionCts?.Cancel();
                whitePresetTransitionCts?.Dispose();

                whitePresetTransitionCts = new CancellationTokenSource();
                token = whitePresetTransitionCts.Token;

                // Odczytujemy faktyczną wartość z procesora, a nie tylko ustawienie profilu.
                // To pozwala płynnie przestawić kierunek nawet w środku poprzedniej animacji.
                startKelvin = processor.GetColorTemperatureKelvin();
                currentWhitePresetTransitionKelvin = startKelvin;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    const int frameCount =
                        WhitePresetTransitionDurationMs /
                        WhitePresetTransitionFrameIntervalMs;

                    for (int step = 1; step <= frameCount; step++)
                    {
                        token.ThrowIfCancellationRequested();

                        float linearProgress = step / (float)frameCount;

                        // Smoothstep: łagodne wejście i wyjście, bez mechanicznego skoku.
                        float progress = linearProgress * linearProgress *
                            (3f - 2f * linearProgress);

                        float interpolatedKelvin =
                            startKelvin +
                            (targetKelvin - startKelvin) * progress;

                        ImageProcessor? liveProcessor = imageProcessor;

                        if (liveProcessor is not null)
                        {
                            liveProcessor.SetColorTemperatureKelvin(
                                interpolatedKelvin);
                        }

                        currentWhitePresetTransitionKelvin =
                            interpolatedKelvin;

                        await Task.Delay(
                            WhitePresetTransitionFrameIntervalMs,
                            token).ConfigureAwait(false);
                    }

                    ImageProcessor? finalProcessor = imageProcessor;

                    if (finalProcessor is not null)
                    {
                        finalProcessor.SetColorTemperatureKelvin(targetKelvin);
                    }

                    currentWhitePresetTransitionKelvin = targetKelvin;

                    Debug.WriteLine(
                        $"[DIAG] WhitePresetTransition: zakończono przejście do {targetKelvin}K.");
                }
                catch (OperationCanceledException)
                {
                    // Użytkownik wybrał następny preset przed końcem poprzedniego przejścia.
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"[DIAG] WhitePresetTransition: błąd: {ex}");
                }
            }, CancellationToken.None);
        }
        // ============================================================================
        // PLIK: AmbilightEngine/AppEngineHost.cs
        // METODA: wstawić jako nowe publiczne metody, TUŻ PRZED "public void Dispose()"
        // (czyli zaraz po zamknięciu metody StartWhitePresetTransition).
        // Nie modyfikuje żadnej istniejącej metody - wyłącznie dodaje trzy nowe.
        // ============================================================================

        // Tworzy niezależną kopię AudioReactiveSettings do zapisu w scenie - jeśli scena
        // przechowywałaby tę SAMĄ referencję co settings.AudioReactiveSettings, późniejsza
        // zmiana suwaka na Dashboardzie (która mutuje settings.AudioReactiveSettings) niechcący
        // zmodyfikowałaby również już zapisaną scenę.
        private static AudioReactiveSettings CloneAudioReactiveSettings(AudioReactiveSettings source)
        {
            return new AudioReactiveSettings
            {
                Sensitivity = source.Sensitivity,
                Decay = source.Decay,
                BeatThreshold = source.BeatThreshold,
                PrimaryColorR = source.PrimaryColorR,
                PrimaryColorG = source.PrimaryColorG,
                PrimaryColorB = source.PrimaryColorB,
                SecondaryColorR = source.SecondaryColorR,
                SecondaryColorG = source.SecondaryColorG,
                SecondaryColorB = source.SecondaryColorB,
                BassColorR = source.BassColorR,
                BassColorG = source.BassColorG,
                BassColorB = source.BassColorB,
                MidColorR = source.MidColorR,
                MidColorG = source.MidColorG,
                MidColorB = source.MidColorB,
                TrebleColorR = source.TrebleColorR,
                TrebleColorG = source.TrebleColorG,
                TrebleColorB = source.TrebleColorB,
                StripOffsetPercent = source.StripOffsetPercent
            };
        }

        /// <summary>
        /// Zapisuje bieżący stan wyświetlania (tryb + parametry Static Color / WLED Effect +
        /// Master Brightness + opcjonalny preset bieli aktywnego profilu) jako nazwaną scenę
        /// Quick Palette. Nie modyfikuje samego wyświetlania - to czysty zrzut do settings.Scenes.
        /// </summary>
        public SceneProfile SaveCurrentScene(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Nazwa sceny nie może być pusta.", nameof(name));
            }

            // Preset bieli jest opcjonalny - odczytujemy go z aktualnie aktywnego profilu
            // (currentProfileId) lub z DefaultProfile, tą samą ścieżką co CycleWhitePreset,
            // żeby scena zapamiętała rzeczywistą temperaturę barwową w momencie zapisu.
            int? colorTemperatureKelvin = null;

            AppProfile? activeProfile = null;

            if (!string.IsNullOrWhiteSpace(currentProfileId))
            {
                activeProfile = settings.Profiles?.Find(profile =>
                    string.Equals(profile.ProfileId, currentProfileId, StringComparison.Ordinal));
            }

            activeProfile ??= settings.DefaultProfile;

            if (activeProfile is not null)
            {
                colorTemperatureKelvin = activeProfile.ColorTemperatureKelvin;
            }

            var scene = new SceneProfile
            {
                Name = name.Trim(),
                Mode = settings.ActiveDisplayMode,

                StaticColorR = settings.StaticColorR,
                StaticColorG = settings.StaticColorG,
                StaticColorB = settings.StaticColorB,

                AudioReactiveMode = settings.AudioReactiveMode,
                AudioReactiveSettings = CloneAudioReactiveSettings(settings.AudioReactiveSettings),

                WledEffectId = settings.LastWledEffectId,
                WledPaletteId = settings.LastWledPaletteId,
                WledSpeed = settings.LastWledSpeed,
                WledIntensity = settings.LastWledIntensity,
                WledBrightness = settings.LastWledBrightness,

                WledCustom1 = settings.LastWledCustom1,
                WledCustom2 = settings.LastWledCustom2,
                WledCustom3 = settings.LastWledCustom3,

                WledCheck1 = settings.LastWledCheck1,
                WledCheck2 = settings.LastWledCheck2,
                WledCheck3 = settings.LastWledCheck3,

                WledPrimaryColorR = settings.LastWledPrimaryColorR,
                WledPrimaryColorG = settings.LastWledPrimaryColorG,
                WledPrimaryColorB = settings.LastWledPrimaryColorB,

                WledSecondaryColorR = settings.LastWledSecondaryColorR,
                WledSecondaryColorG = settings.LastWledSecondaryColorG,
                WledSecondaryColorB = settings.LastWledSecondaryColorB,

                MasterBrightnessPercent = settings.MasterBrightnessPercent,
                ColorTemperatureKelvin = colorTemperatureKelvin
            };

            settings.Scenes.Add(scene);

            Debug.WriteLine(
                $"[DIAG] SaveCurrentScene: zapisano scenę '{scene.Name}' (tryb={scene.Mode}, " +
                $"masterBrightness={scene.MasterBrightnessPercent}%, kelvin={scene.ColorTemperatureKelvin?.ToString() ?? "brak"}).");

            return scene;
        }

        /// <summary>
        /// Usuwa zapisaną scenę Quick Palette po SceneId. Nie wpływa na bieżące wyświetlanie LED -
        /// wyłącznie na listę zapisanych scen w ustawieniach.
        /// </summary>
        public bool DeleteScene(string sceneId)
        {
            if (string.IsNullOrWhiteSpace(sceneId) || settings.Scenes is null)
            {
                return false;
            }

            int removedCount = settings.Scenes.RemoveAll(scene =>
                string.Equals(scene.SceneId, sceneId, StringComparison.Ordinal));

            if (removedCount > 0)
            {
                Debug.WriteLine($"[DIAG] DeleteScene: usunięto scenę o SceneId='{sceneId}'.");
                return true;
            }

            Debug.WriteLine($"[DIAG] DeleteScene: nie znaleziono sceny o SceneId='{sceneId}'.");
            return false;
        }

        /// <summary>
        /// Przywraca zapisaną scenę Quick Palette na diodach LED. Reużywa istniejących, płynnych
        /// ścieżek przejścia (ApplyVideoSyncWithTransitionAsync / SetStaticColorWithTransitionAsync /
        /// ActivateWledEffectAsync) - nie tworzy żadnego nowego mechanizmu wysyłania ramek ani DDP,
        /// żeby zachować spójność z fade w PipelineManager. Na końcu aplikuje Master Brightness
        /// zapisany w scenie oraz - jeśli scena go zawiera - preset temperatury bieli.
        /// </summary>
        public async Task<bool> ApplySceneAsync(
            SceneProfile scene,
            CancellationToken cancellationToken = default)
        {
            if (scene is null)
            {
                return false;
            }

            if (!IsRunning || ledSender is null)
            {
                Debug.WriteLine($"[DIAG] ApplySceneAsync: pominięto scenę '{scene.Name}', brak połączenia z WLED.");
                return false;
            }

            try
            {
                bool modeApplied;

                switch (scene.Mode)
                {
                    case DisplayMode.StaticColor:
                        modeApplied = await SetStaticColorWithTransitionAsync(
                            scene.StaticColorR,
                            scene.StaticColorG,
                            scene.StaticColorB,
                            cancellationToken);
                        break;

                    case DisplayMode.WledEffects:
                        modeApplied = await ActivateWledEffectAsync(
                            scene.WledEffectId,
                            scene.WledSpeed,
                            scene.WledIntensity,
                            scene.WledPaletteId,
                            (scene.WledPrimaryColorR, scene.WledPrimaryColorG, scene.WledPrimaryColorB),
                            (scene.WledSecondaryColorR, scene.WledSecondaryColorG, scene.WledSecondaryColorB),
                            scene.WledBrightness,
                            scene.WledCustom1,
                            scene.WledCustom2,
                            scene.WledCustom3,
                            scene.WledCheck1,
                            scene.WledCheck2,
                            scene.WledCheck3,
                            cancellationToken);

                        pipelineManager?.NotifyDisplayModeChanged();
                        break;

                    case DisplayMode.AudioReactive:
                        modeApplied = await ApplyAudioReactiveModeAsync(
                            scene.AudioReactiveMode,
                            scene.AudioReactiveSettings,
                            cancellationToken);
                        break;

                    case DisplayMode.VideoSync:
                    default:
                        if (!await EnsureCaptureForEngineModeAsync())
                        {
                            Debug.WriteLine(
                                $"[DIAG] ApplySceneAsync: scena '{scene.Name}' wymaga Video Sync, " +
                                "ale nie udało się uruchomić przechwytywania.");

                            return false;
                        }

                        modeApplied = await ApplyVideoSyncWithTransitionAsync(cancellationToken);
                        break;
                }

                if (!modeApplied)
                {
                    Debug.WriteLine($"[DIAG] ApplySceneAsync: nie udało się zastosować trybu dla sceny '{scene.Name}'.");
                    return false;
                }

                // Preset bieli jest opcjonalny - jeśli scena go nie zawiera, nie dotykamy
                // bieżącej temperatury barwowej aktywnego profilu.
                if (scene.ColorTemperatureKelvin.HasValue)
                {
                    settings.LastWhitePresetKelvin = scene.ColorTemperatureKelvin.Value;

                    (byte kelvinR, byte kelvinG, byte kelvinB) = KelvinToRgb(scene.ColorTemperatureKelvin.Value);

                    // Scena z zapisaną temperaturą bieli zawsze reprezentuje światło Static Color -
                    // ta sama konwersja Kelvin->RGB co CycleWhitePreset, żeby zachować spójność
                    // między obiema ścieżkami sterowania ciepłotą światła.
                    await SetStaticColorWithTransitionAsync(kelvinR, kelvinG, kelvinB, cancellationToken);

                    Debug.WriteLine(
                        $"[DIAG] ApplySceneAsync: preset bieli sceny '{scene.Name}' " +
                        $"-> {scene.ColorTemperatureKelvin.Value}K, RGB({kelvinR}, {kelvinG}, {kelvinB}).");
                }

                // Master Brightness zapisany w scenie jest stosowany na końcu, po ustawieniu trybu,
                // żeby SetMasterBrightnessPercentAsync operowało już na docelowym trybie wyświetlania.
                await SetMasterBrightnessPercentAsync(scene.MasterBrightnessPercent, cancellationToken);

                SetStatus(EngineStatusInfo.Running($"Scena aktywna: {scene.Name}."));

                Debug.WriteLine(
                    $"[DIAG] ApplySceneAsync: zastosowano scenę '{scene.Name}' " +
                    $"(tryb={scene.Mode}, masterBrightness={scene.MasterBrightnessPercent}%).");

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] ApplySceneAsync: błąd podczas stosowania sceny '{scene.Name}': {ex}");

                SetStatus(EngineStatusInfo.Error(
                    $"Nie udało się zastosować sceny „{scene.Name}”: {ex.Message}"));

                return false;
            }
        }

        public void RefreshRoomCanvasRuntime()
        {
            if (settings.RoomCanvas is null || !settings.RoomCanvas.Enabled || !IsCapturing)
            {
                roomCanvasRuntime?.Stop();
                return;
            }

            roomCanvasRuntime ??= new RoomCanvasRuntime(
                settings,
                GetLatestLedColorsSnapshot,
                () => IsBlackoutActive,
                () => pipelineManager is not null && pipelineManager.IsAudioReactiveModeActive
                    ? pipelineManager.GetLatestAudioTelemetrySnapshot().Frame
                    : null);

            roomCanvasRuntime.SetCalibrationSceneBypass(isCalibrationSceneBypassActive);
            roomCanvasRuntime.StartOrRefresh(lastCanDisableCaptureBorder);
        }

        public IReadOnlyDictionary<string, RgbColor[]> GetRoomCanvasLedColorsSnapshot()
        {
            if (roomCanvasRuntime is not null && roomCanvasRuntime.IsRunning)
            {
                return roomCanvasRuntime.GetLatestColorsSnapshot();
            }

            return new Dictionary<string, RgbColor[]>();
        }

        public void Dispose()
        {
            roomCanvasRuntime?.Dispose();
            roomCanvasRuntime = null;
            Stop();
        }


    }

}