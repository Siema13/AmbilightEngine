using System;
using System.Buffers;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Effects;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Pipeline
{
    // Kopia klatki przekazywana bezpiecznie między wątkiem producenta (Capture) i konsumenta (Processing+Output).
    // Bufor jest wynajmowany z ArrayPool i MUSI być zwrócony przez konsumenta po użyciu.
    internal readonly struct FrameEnvelope
    {
        public readonly byte[] RentedBuffer;
        public readonly int DataLength;
        public readonly int Stride;
        public readonly int Width;
        public readonly int Height;

        public FrameEnvelope(byte[] rentedBuffer, int dataLength, int stride, int width, int height)
        {
            RentedBuffer = rentedBuffer;
            DataLength = dataLength;
            Stride = stride;
            Width = width;
            Height = height;
        }
    }

    // Snapshot stanu wyświetlania sprzed wejścia w tryb ambientowy - potrzebny do
    // dokładnego przywrócenia (VideoSync / StaticColor / WledEffects z parametrami).
    internal readonly struct DisplayStateSnapshot
    {
        public readonly DisplayMode Mode;
        public readonly int WledEffectId;
        public readonly int WledPaletteId;
        public readonly int WledSpeed;
        public readonly int WledIntensity;
        public readonly int WledBrightness;
        public readonly (byte R, byte G, byte B) WledPrimaryColor;
        public readonly (byte R, byte G, byte B) WledSecondaryColor;

        public DisplayStateSnapshot(
            DisplayMode mode,
            int wledEffectId, int wledPaletteId, int wledSpeed, int wledIntensity, int wledBrightness,
            (byte R, byte G, byte B) wledPrimaryColor, (byte R, byte G, byte B) wledSecondaryColor)
        {
            Mode = mode;
            WledEffectId = wledEffectId;
            WledPaletteId = wledPaletteId;
            WledSpeed = wledSpeed;
            WledIntensity = wledIntensity;
            WledBrightness = wledBrightness;
            WledPrimaryColor = wledPrimaryColor;
            WledSecondaryColor = wledSecondaryColor;
        }
    }

    // Centralny orkiestrator potoku danych: Capture (Producer) -> Processing + Output (Consumer).
    // Wykorzystuje bezblokowy, bounded Channel (Single-Producer-Single-Consumer) zamiast lock/Monitor.
    // Jeśli konsument nie nadąża, najstarsze klatki są celowo odrzucane (DropOldest) - priorytetem jest
    // aktualność światła (low latency) nad kompletnością historii klatek.
    //
    // Tryb ambientowy (blokada ekranu / bezczynność) NIE wysyła już cyklicznie DDP - zamiast tego
    // jednorazowo wywołuje natywny efekt WLED przez JSON API (SetEffectAsync). Firmware WLED sam
    // podtrzymuje animację lokalnie, co eliminuje problem z timeoutem realtime i migotaniem.
    //
    // NOWOŚĆ: dla trybów opartych na strumieniu DDP (Video Sync, Static Color) zarządzana jest
    // dodatkowo trwała sesja "live" WLED (patrz UpdateRealtimeSession) - eliminuje to zależność
    // Video Sync od skonfigurowanego w WLED Realtime Timeout przy dłuższych przerwach w
    // dostarczaniu klatek z Windows Graphics Capture (np. całkowicie statyczny obraz na ekranie).
    public sealed class PipelineManager : IDisposable
    {
        private readonly ICaptureSource captureSource;
        private readonly IOutputDevice outputDevice;
        private readonly AmbilightSettings settings;
        private readonly Channel<FrameEnvelope> channel;
        private readonly CancellationTokenSource cts;
        private readonly Stopwatch fpsStopwatch = new Stopwatch();
        private readonly Stopwatch frameGapStopwatch = new Stopwatch();
        private const int StutterWarningThresholdMs = 150;

        // Liczba diod ustalona przy budowie potoku - przechowywana lokalnie, ponieważ
        // IOutputDevice (kontrakt ogólny) nie deklaruje właściwości LedCount.
        private readonly int ledCount;

        private readonly BlackBarDetectionService blackBarDetector = new BlackBarDetectionService();
        private BlackBarInsets lastReportedInsets = BlackBarInsets.None;

        public event Action<BlackBarInsets>? BlackBarInsetsChanged;

        private ImageProcessor imageProcessor;
        private Task? consumerTask;
        private volatile bool isRunning;
        private volatile bool isAmbientModeActive;
        private volatile bool isRealtimeSessionActive;
        private DisplayStateSnapshot? preAmbientSnapshot;
        private CancellationTokenSource? ambientEffectCts;
        private bool isDisposed;
        private readonly object transitionLock = new();
        private CancellationTokenSource? transitionCts;
        private RgbColor[]? lastSentFrame;
        private RgbColor[]? lastRawFrame;
        private RgbColor[]? masterBrightnessFrame;
        private RgbColor[]? pendingVideoSyncStartFrame;
        private volatile bool isTransitionActive;
        private volatile bool isWaitingForVideoSyncFrame;
        private long transitionGeneration;
        private const int TransitionDurationMs = 180;
        private const int TransitionFrameIntervalMs = 25;
        private long framesCaptured;
        private long framesSent;
        private long lastFrameTimestampTicks;
        private volatile bool isWatchdogTriggered;
        private NightScheduleFactors cachedNightFactors = NightScheduleFactors.Identity;
        public double CurrentCaptureFps { get; private set; }
        public double CurrentSendFps { get; private set; }
        public bool IsWatchdogTriggered => isWatchdogTriggered;
        public bool IsNightScheduleActive => cachedNightFactors.IsActive;
        public event Action<bool>? WatchdogStateChanged;

        // Podsystem audio-reaktywny - działa CAŁKOWICIE równolegle do głównego potoku
        // Capture->Process->Send (analogicznie do trybu ambientowego, patrz EnterAmbientMode),
        // ponieważ jego źródłem danych nie jest ekran, a dźwięk systemowy. Tworzone leniwie -
        // tylko gdy użytkownik faktycznie włączy tryb Audio Reactive, żeby capture WASAPI nie
        // zajmował zasobów u wszystkich, którzy z tej funkcji nie korzystają.
        private AudioCaptureService? audioCaptureService;
        private AudioAnalyzer? audioAnalyzer;
        private AudioReactiveEffectGenerator? audioEffectGenerator;
        private CancellationTokenSource? audioReactiveCts;
        private volatile bool isAudioReactiveModeActive;
        // FIX: inicjalizacja przez AudioSpectrumFrame.Silence(...), NIE domyślny default(struct).
        // AudioSpectrumFrame jest strukturą z polem Spectrum typu float[] - domyślna wartość
        // struktury zeruje to pole do null. Zanim WASAPI capture dostarczy pierwszą realną ramkę
        // (kilkadziesiąt milisekund po starcie), pętla wysyłki w EnterAudioReactiveMode już działa
        // i dla trybu SpectrumBar odwołuje się do audioFrame.Spectrum.Length - z null-em rzucało
        // to NullReferenceException, który ogólny catch w pętli Task.Run wyciszal (tylko log do
        // Debug.WriteLine) i trwale zatrzymywał wysyłkę ramek - efekt: "Audio Reactive nic nie robi".
        private AudioSpectrumFrame latestAudioFrame = AudioSpectrumFrame.Silence(AudioAnalyzer.SpectrumBinCount);
        private RgbColor[] latestAudioLedFrame = Array.Empty<RgbColor>();
        private readonly object audioFrameLock = new object();

        // Aktualny tryb generatora i pełna konfiguracja (czułość, decay, próg beatu, kolory) -
        // mutowalne w locie przez UpdateAudioReactiveParameters, dzięki czemu zmiana wyboru w UI
        // (np. VuMeter -> SpectrumBar, zmiana koloru, przesunięcie slidera czułości) nie wymaga
        // zatrzymania i ponownego uruchomienia capture WASAPI/analizatora. Pętla wysyłki w
        // EnterAudioReactiveMode odczytuje te pola przy każdej wysłanej ramce.
        private volatile AudioReactiveMode currentAudioMode = AudioReactiveMode.VuMeter;
        private AudioReactiveSettings currentAudioSettings = new AudioReactiveSettings();

        public bool IsAudioReactiveModeActive => isAudioReactiveModeActive;

        /// <summary>
        /// Zwraca migawkę ostatniej analizy widma audio oraz wyrenderowanej ramki LED (do podglądu na żywo w UI).
        /// </summary>
        public (AudioSpectrumFrame Frame, RgbColor[] LedColors) GetLatestAudioTelemetrySnapshot()
        {
            lock (audioFrameLock)
            {
                var copy = new RgbColor[latestAudioLedFrame.Length];
                Array.Copy(latestAudioLedFrame, copy, latestAudioLedFrame.Length);
                return (latestAudioFrame, copy);
            }
        }

        private CustomAmbientEffectGenerator? customEffectGenerator;
        private CustomDiyEffectRenderer? customDiyRenderer;
        private CancellationTokenSource? customEffectCts;
        private volatile bool isCustomEffectsModeActive;
        public bool IsCustomEffectsModeActive => isCustomEffectsModeActive;

        // Częstotliwość wysyłki ramek LED w trybie audio - niezależna od częstotliwości
        // analizy audio (ta zależy od rozmiaru bloku FFT i sample rate, zwykle >20/s).
        // 40ms (~25 FPS) jest płynne dla oka i nie przesyca sieci Wi-Fi/DDP.
        private const int AudioReactiveFrameIntervalMs = 40;

        public PipelineManager(ICaptureSource captureSource, ImageProcessor imageProcessor, IOutputDevice outputDevice, AmbilightSettings settings, int ledCount)
        {
            this.captureSource = captureSource ?? throw new ArgumentNullException(nameof(captureSource));
            this.imageProcessor = imageProcessor ?? throw new ArgumentNullException(nameof(imageProcessor));
            this.outputDevice = outputDevice ?? throw new ArgumentNullException(nameof(outputDevice));
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            this.ledCount = ledCount;

            var options = new BoundedChannelOptions(capacity: 2)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true,
                AllowSynchronousContinuations = false
            };
            channel = Channel.CreateBounded<FrameEnvelope>(options);
            cts = new CancellationTokenSource();
            blackBarDetector.BlackThreshold = settings.BlackBarThreshold;
            blackBarDetector.MinBlackRatio = settings.BlackBarMinRatio;
        }

        public void SetBlackBarDetectionEnabled(bool enabled)
        {
            blackBarDetector.IsEnabled = enabled;
            if (!enabled)
            {
                blackBarDetector.Reset();
                if (lastReportedInsets.HasAnyBar)
                {
                    lastReportedInsets = BlackBarInsets.None;
                    BlackBarInsetsChanged?.Invoke(BlackBarInsets.None);
                }
            }
        }

        public void SetBlackBarDetectionParameters(byte threshold, double minRatio)
        {
            blackBarDetector.BlackThreshold = threshold;
            blackBarDetector.MinBlackRatio = minRatio;
        }

        public void Start()
        {
            if (isRunning) return;
            isRunning = true;
            Interlocked.Exchange(ref lastFrameTimestampTicks, 0);
            isWatchdogTriggered = false;
            cachedNightFactors = NightScheduleEvaluator.Evaluate(settings, TimeOnly.FromDateTime(DateTime.Now));
            fpsStopwatch.Restart();

            outputDevice.Open();

            // NOWOŚĆ: włączamy trwałą sesję "live" WLED od razu, jeśli aktywny tryb korzysta
            // z ciągłego strumienia DDP (Video Sync / Static Color). W trybie WLED Effects
            // sesja live pozostaje wyłączona, żeby nie blokować natywnej animacji urządzenia.
            UpdateRealtimeSession(settings.ActiveDisplayMode != DisplayMode.WledEffects);

            captureSource.OnFrameCaptured += OnFrameCapturedFromCaptureThread;
            consumerTask = Task.Run(() => ConsumerLoopAsync(cts.Token));

            _ = Task.Run(FpsCounterLoopAsync);
        }

        public void Stop()
        {
            if (!isRunning) return;
            isRunning = false;

            ambientEffectCts?.Cancel();
            isAmbientModeActive = false;

            ExitAudioReactiveMode();
            ExitCustomEffectsMode();

            lock (transitionLock)
            {
                transitionCts?.Cancel();
                transitionCts?.Dispose();
                transitionCts = null;
                isTransitionActive = false;
            }

            // NOWOŚĆ: zwalniamy sesję "live" WLED synchronicznie (z krótkim oczekiwaniem),
            // żeby urządzenie na pewno wróciło do stanu domyślnego przed zamknięciem gniazda UDP.
            UpdateRealtimeSession(false, waitForCompletion: true);

            captureSource.OnFrameCaptured -= OnFrameCapturedFromCaptureThread;
            channel.Writer.TryComplete();

            try
            {
                consumerTask?.Wait(millisecondsTimeout: 2000);
            }
            catch (AggregateException)
            {
                // Konsument zakończył się przez OperationCanceledException - oczekiwane przy Stop().
            }
        }

        // Podmienia procesor obrazu "na żywo" (nowa geometria stref albo nowy profil DSP),
        // bez zatrzymywania przechwytywania ekranu ani konsumenta.
        public void ReplaceImageProcessor(ImageProcessor newProcessor)
        {
            if (newProcessor == null) throw new ArgumentNullException(nameof(newProcessor));
            Interlocked.Exchange(ref imageProcessor, newProcessor);
        }

        // NOWOŚĆ: wywoływane z warstwy UI/hosta po każdej zmianie trybu wyświetlania (Video Sync /
        // Static Color / WLED Effects) dokonanej podczas działania przechwytywania (bez Stop/Start),
        // aby sesja "live" WLED zawsze odpowiadała aktualnie wybranemu trybowi.
        public void NotifyDisplayModeChanged()
        {
            // Jeśli użytkownik przeszedł na jakikolwiek tryb inny niż Audio Reactive (WLED
            // Effects w szczególności - jedyna ścieżka, która wcześniej NIE wychodziła z Audio
            // Reactive przed tą poprawką), zatrzymujemy pętlę wysyłki audio. Warunek chroni
            // też wywołanie z EnterAudioReactiveMode (które samo ustawia ten tryb i też woła
            // tę metodę) - tam nie chcemy przerywać własnego włączenia.
            if (settings.ActiveDisplayMode != DisplayMode.AudioReactive)
            {
                ExitAudioReactiveMode();
            }

            if (settings.ActiveDisplayMode != DisplayMode.CustomEffects)
            {
                ExitCustomEffectsMode();
            }

            if (!isRunning || isAmbientModeActive)
            {
                return;
            }

            UpdateRealtimeSession(settings.ActiveDisplayMode != DisplayMode.WledEffects);
        }
        /// <summary>
        /// Wymusza natychmiastowe przesłanie ostatniej znanej ramki po zmianie Master Brightness.
        /// Dzięki temu zmiana suwaka jest widoczna od razu także przy statycznym obrazie,
        /// gdy Windows Graphics Capture nie dostarcza właśnie nowej klatki.
        /// </summary>
        public void RefreshMasterBrightness()
        {
            if (!isRunning || isAmbientModeActive)
            {
                return;
            }

            try
            {
                if (settings.ActiveDisplayMode == DisplayMode.StaticColor)
                {
                    SendStaticColorFrame();
                    return;
                }

                if (settings.ActiveDisplayMode == DisplayMode.VideoSync &&
                    lastRawFrame is { Length: var frameLength } &&
                    frameLength == ledCount)
                {
                    SendAndRememberFrame(lastRawFrame);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"[DIAG] PipelineManager: błąd odświeżenia Master Brightness: {ex.Message}");
            }
        }
        // Wchodzi w tryb ambientowy: zapisuje snapshot aktualnego stanu wyświetlania (przy pierwszym wejściu),
        // zatrzymuje wszystkie strumienie DDP (WGC, Audio Reactive, Custom Effects), zwalnia sesję live WLED,
        // a następnie aktywuje surowy efekt (gdy UsePreset == false). Gdy UsePreset == true, preset uruchamia
        // AppEngineHost sekwencyjnie po zwolnieniu sesji live — bez wyścigu z SetEffectAsync.
        public void EnterAmbientMode(AmbientEffectConfig config)
        {
            bool wasAlreadyAmbient = isAmbientModeActive;
            isAmbientModeActive = true;

            // Zatrzymujemy ewentualne pętle Audio Reactive / Custom Effects, żeby nie nadpisywały
            // presetu/efektu uśpienia ciągłymi ramkami DDP.
            ExitAudioReactiveMode();
            ExitCustomEffectsMode();

            if (!wasAlreadyAmbient)
            {
                preAmbientSnapshot = new DisplayStateSnapshot(
                    settings.ActiveDisplayMode,
                    settings.LastWledEffectId, settings.LastWledPaletteId,
                    settings.LastWledSpeed, settings.LastWledIntensity, settings.LastWledBrightness,
                    (settings.LastWledPrimaryColorR, settings.LastWledPrimaryColorG, settings.LastWledPrimaryColorB),
                    (settings.LastWledSecondaryColorR, settings.LastWledSecondaryColorG, settings.LastWledSecondaryColorB));
            }

            ambientEffectCts?.Cancel();
            ambientEffectCts?.Dispose();
            ambientEffectCts = new CancellationTokenSource();
            var token = ambientEffectCts.Token;

            // Zwalniamy sesję "live" WLED synchronicznie (z krótkim limitem), zanim WLED otrzyma
            // komendę presetu lub efektu — eliminuje to wyścig HTTP przy wejściu w uśpienie/blokadę.
            UpdateRealtimeSession(false, waitForCompletion: true);

            if (config == null || !config.IsEnabled)
            {
                if (settings.ActiveDisplayMode != DisplayMode.WledEffects)
                {
                    SendBlackFrame();
                }

                // UWAGA: NIE resetujemy isAmbientModeActive = false — musi pozostać true,
                // żeby kolejne klatki WGC nie zapaliły ponownie diod w trakcie blokady/uśpienia.
                return;
            }

            // Gdy skonfigurowano Preset/Playlistę WLED, AppEngineHost uruchamia go przez JSON API
            // zaraz po EnterAmbientMode — nie wysyłamy tu równoległego SetEffectAsync, żeby go nie nadpisać.
            if (config.UsePreset && config.PresetId > 0)
            {
                return;
            }

            if (outputDevice is WledDdpNetworkSender wledSender)
            {
                var primary = (config.PrimaryColorR, config.PrimaryColorG, config.PrimaryColorB);
                var secondary = (config.SecondaryColorR, config.SecondaryColorG, config.SecondaryColorB);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await wledSender.SetEffectAsync(
                            config.EffectId, config.Speed, config.Intensity, config.PaletteId,
                            primary, secondary, config.Brightness, cancellationToken: token);
                    }
                    catch (OperationCanceledException)
                    {
                        // Nowsze wejście/wyjście z ambientu anulowało to żądanie - oczekiwane.
                    }
                    catch (Exception)
                    {
                        // Błąd komunikacji z WLED przy wejściu w ambient nie może zabić silnika.
                    }
                }, token);
            }
        }

        // Wychodzi z trybu ambientowego i przywraca dokładnie ten tryb wyświetlania,
        // który był aktywny przed wejściem (VideoSync / StaticColor / WledEffects z parametrami).
        public void ExitAmbientMode()
        {
            if (!isAmbientModeActive)
            {
                return;
            }

            isAmbientModeActive = false;

            ambientEffectCts?.Cancel();

            // Pipeline wyłącznie kończy lokalne blokowanie ramek capture.
            // Przywrócenie Video Sync / Static Color / efektu WLED, sesji live i komend
            // JSON jest własnością AppEngineHost. Dwie równoległe ścieżki powodowały
            // anulowanie żądań WLED po Resume.
            preAmbientSnapshot = null;

            Debug.WriteLine(
                "[DIAG] PipelineManager: zakończono ambient; kontrola przywracania przekazana do AppEngineHost.");
        }

        // NOWOŚĆ: zarządza trwałą sesją "live" WLED (JSON API), niezależną od skonfigurowanego
        // w WLED Realtime Timeout. Zgodnie z dokumentacją WLED, ustawienie {"live":true} sprawia,
        // że urządzenie NIE wraca do lokalnego efektu, nawet jeśli przez dłuższą chwilę (np. przy
        // całkowicie statycznym obrazie z WGC) nie nadejdzie żaden kolejny pakiet DDP. Wywoływane
        // tylko dla trybów opartych na strumieniu DDP (Video Sync, Static Color) - w trybie WLED
        // Effects sesja live musi być wyłączona, aby nie blokować natywnej animacji.
        private void UpdateRealtimeSession(bool shouldBeActive, bool waitForCompletion = false)
        {
            if (outputDevice is not WledDdpNetworkSender wledSender)
            {
                return;
            }

            if (shouldBeActive == isRealtimeSessionActive)
            {
                return;
            }

            isRealtimeSessionActive = shouldBeActive;

            Task sessionTask = SetLiveOverrideSafeAsync(wledSender, shouldBeActive);

            if (waitForCompletion)
            {
                try
                {
                    sessionTask.Wait(TimeSpan.FromMilliseconds(800));
                }
                catch (Exception)
                {
                    // Best-effort: nie blokujemy zatrzymania silnika błędem komunikacji z WLED.
                }
            }
        }

        private static async Task SetLiveOverrideSafeAsync(WledDdpNetworkSender wledSender, bool enabled)
        {
            try
            {
                await wledSender.SetLiveOverrideAsync(enabled).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Błąd komunikacji z WLED przy zmianie sesji realtime nie może zabić silnika.
            }
        }

        private void SendBlackFrame()
        {
            try
            {
                var blackFrame = new RgbColor[ledCount];
                outputDevice.SendFrame(blackFrame);
            }
            catch (Exception)
            {
                // Best-effort clear frame, nie blokujemy przełączenia trybu przez błąd sprzętowy.
            }
        }

        // Wywoływane synchronicznie z wątku WGC (Capture Thread) przy każdej nowej klatce.
        // Musi być ultra-szybkie: kopiujemy dane do wynajętego bufora i natychmiast wracamy.
        private void OnFrameCapturedFromCaptureThread(ReadOnlySpan<byte> rawPixels, int width, int height, int stride)
        {
            if (!isRunning || isAmbientModeActive) return;

            // NOWOŚĆ: diagnostyka szarpania - mierzymy realny czas między dwoma kolejnymi
            // dostarczonymi klatkami z WGC. Jeśli przerwa jest podejrzanie długa (dłuższa
            // niż typowy pojedynczy klatka nawet przy 30 FPS), logujemy to w DIAG - pomaga
            // odróżnić, czy szarpanie pochodzi z samego przechwytywania (WGC/GPU/kompozytor),
            // czy dopiero z dalszej części pipeline (przetwarzanie obrazu, wysyłka DDP po Wi-Fi).
            if (frameGapStopwatch.IsRunning)
            {
                long gapMs = frameGapStopwatch.ElapsedMilliseconds;
                if (gapMs > StutterWarningThresholdMs)
                {
                    Debug.WriteLine(
                        $"[DIAG] PipelineManager: wykryto przerwę w dostarczaniu klatek z WGC: {gapMs} ms " +
                        $"(próg={StutterWarningThresholdMs} ms) - możliwe szarpanie po stronie przechwytywania.");
                }
            }
            frameGapStopwatch.Restart();
            Interlocked.Exchange(ref lastFrameTimestampTicks, Stopwatch.GetTimestamp());

            if (isWatchdogTriggered)
            {
                isWatchdogTriggered = false;
                WatchdogStateChanged?.Invoke(false);
                Debug.WriteLine("[DIAG] PipelineManager: Low-FPS Watchdog zakończony - wznowiono napływ klatek.");
            }

            Interlocked.Increment(ref framesCaptured);


            byte[] rentedBuffer = ArrayPool<byte>.Shared.Rent(rawPixels.Length);
            try
            {
                rawPixels.CopyTo(rentedBuffer);
                var envelope = new FrameEnvelope(rentedBuffer, rawPixels.Length, stride, width, height);

                if (!channel.Writer.TryWrite(envelope))
                {
                    ArrayPool<byte>.Shared.Return(rentedBuffer);
                }
            }
            catch (Exception)
            {
                ArrayPool<byte>.Shared.Return(rentedBuffer);
                // Celowo pochłaniamy wyjątek na wątku Capture - jedna zgubiona klatka nie może
                // zawiesić silnika WGC.
            }
        }

        private async Task ConsumerLoopAsync(CancellationToken token)
        {
            try
            {
                await foreach (FrameEnvelope envelope in channel.Reader.ReadAllAsync(token))
                {
                    try
                    {
                        if (isAmbientModeActive)
                        {
                            continue;
                        }

                        DisplayMode activeMode = settings.ActiveDisplayMode;

                        if (activeMode == DisplayMode.StaticColor)
                        {
                            if (!isTransitionActive)
                            {
                                SendStaticColorFrame();
                            }

                            Interlocked.Increment(ref framesSent);
                            continue;
                        }

                        if (activeMode == DisplayMode.WledEffects)
                        {
                            Interlocked.Increment(ref framesSent);
                            continue;
                        }

                        // FIX (root cause "biały stroboskop"): Audio Reactive ma WŁASNĄ, niezależną
                        // pętlę wysyłki klatek (Task.Run w EnterAudioReactiveMode, sterowaną analizą
                        // FFT/RMS). Bez tego warunku klatki z przechwytywania ekranu (WGC) - które
                        // nadal płyną przez ten kanał, bo capture nigdy nie jest zatrzymywane przy
                        // przełączeniu na Audio Reactive - byłyby JEDNOCZEŚNIE wysyłane do tego
                        // samego urządzenia DDP przez SendAndRememberFrame poniżej. Dwie niezależne
                        // pętle walczące o to samo urządzenie w losowej kolejności dawały efekt
                        // migającego, białego "stroboskopu" (kolor z jasnego fragmentu ekranu)
                        // nałożonego na kolory generowane przez AudioReactiveEffectGenerator.
                        if (activeMode == DisplayMode.AudioReactive || activeMode == DisplayMode.CustomEffects)
                        {
                            Interlocked.Increment(ref framesSent);
                            continue;
                        }

                        if (settings.EnableBlackBarDetection)
                        {
                            BlackBarInsets insets = blackBarDetector.Detect(
                                envelope.RentedBuffer,
                                envelope.Width,
                                envelope.Height,
                                envelope.Stride);

                            if (insets.Top != lastReportedInsets.Top ||
                                insets.Bottom != lastReportedInsets.Bottom ||
                                insets.Left != lastReportedInsets.Left ||
                                insets.Right != lastReportedInsets.Right)
                            {
                                lastReportedInsets = insets;
                                BlackBarInsetsChanged?.Invoke(insets);
                            }
                        }

                        ImageProcessor activeProcessor = Volatile.Read(ref imageProcessor);

                        ReadOnlySpan<RgbColor> processed = activeProcessor.ProcessFrame(
                            envelope.RentedBuffer.AsSpan(0, envelope.DataLength),
                            envelope.Stride,
                            envelope.Width,
                            envelope.Height);

                        // Ten warunek MUSI wystąpić przed isTransitionActive.
                        // To pierwsza klatka po wejściu w Video Sync, od której ma zacząć się fade.
                        if (isWaitingForVideoSyncFrame)
                        {
                            StartVideoSyncFrameTransition(processed);

                            Interlocked.Increment(ref framesSent);
                            continue;
                        }

                        // W trakcie fade ramki DDP wysyła tylko zadanie StartFrameTransition.
                        if (isTransitionActive)
                        {
                            Interlocked.Increment(ref framesSent);
                            continue;
                        }

                        SendAndRememberFrame(processed);
                        Interlocked.Increment(ref framesSent);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(
                            $"[DIAG] PipelineManager: błąd obsługi jednej klatki: {ex.Message}");
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(envelope.RentedBuffer);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normalne zakończenie potoku przy Stop().
            }
        }

        private void SendStaticColorFrame()
        {
            try
            {
                var color = new RgbColor(settings.StaticColorR, settings.StaticColorG, settings.StaticColorB);
                var frame = new RgbColor[ledCount];
                Array.Fill(frame, color);
                SendAndRememberFrame(frame);
            }
            catch (Exception)
            {
                // Blad wysylki stalego koloru nie moze zabic konsumenta.
            }
        }
        public void TransitionToStaticColor(byte red, byte green, byte blue)
        {
            // Jeśli Audio Reactive było aktywne, musimy je zatrzymać PRZED uruchomieniem
            // przejścia - inaczej pętla wysyłki audio (Task.Run w EnterAudioReactiveMode)
            // nadal wołałaby SendAndRememberFrame co 40ms, wchodząc w wyścig z tą klatką
            // przejściową i nadpisując ją losowo dopóki nikt jej explicite nie wyłączy.
            ExitAudioReactiveMode();

            settings.StaticColorR = red;
            settings.StaticColorG = green;
            settings.StaticColorB = blue;
            settings.ActiveDisplayMode = DisplayMode.StaticColor;

            NotifyDisplayModeChanged();

            var targetColor = new RgbColor(red, green, blue);
            var targetFrame = new RgbColor[ledCount];
            Array.Fill(targetFrame, targetColor);

            StartFrameTransition(targetFrame, () =>
            {
                Debug.WriteLine(
                    $"[DIAG] PipelineManager: zakończono płynne przejście do Static Color RGB({red}, {green}, {blue}).");
            });
        }

        public void TransitionToVideoSync()
        {
            // Patrz komentarz w TransitionToStaticColor - ten sam powód: pętla audio musi
            // przestać wysyłać ramki, zanim zaczniemy przejście do strumienia Video Sync.
            ExitAudioReactiveMode();

            lock (transitionLock)
            {
                transitionCts?.Cancel();
                transitionCts?.Dispose();
                transitionCts = null;

                Interlocked.Increment(ref transitionGeneration);

                pendingVideoSyncStartFrame = GetLastFrameOrBlack();
                isWaitingForVideoSyncFrame = true;
                isTransitionActive = true;
            }

            settings.ActiveDisplayMode = DisplayMode.VideoSync;
            NotifyDisplayModeChanged();

            Debug.WriteLine(
                "[DIAG] PipelineManager: oczekiwanie na pierwszą klatkę Video Sync do rozpoczęcia przejścia.");
        }
        // Wchodzi w tryb Audio Reactive: uruchamia capture WASAPI loopback (jeśli jeszcze nie
        // działa), analizator FFT i cykliczne wysyłanie ramek LED w rytm dźwięku systemowego.
        // Podobnie jak Static Color/Video Sync, ustawia ActiveDisplayMode i utrzymuje sesję
        // "live" WLED aktywną, bo audio też jest strumieniem DDP (tak jak Video Sync/Static Color).
        public void EnterAudioReactiveMode(AudioReactiveMode mode, AudioReactiveSettings audioSettings)
        {
            if (isAudioReactiveModeActive)
            {
                // Tryb już aktywny - to jest tylko zmiana parametrów (np. wybór innego efektu
                // w UI), nie pełny restart. Unikamy zatrzymywania capture WASAPI, żeby nie
                // wprowadzać słyszalnych/widocznych przerw przy przełączaniu efektów.
                UpdateAudioReactiveParameters(mode, audioSettings);
                return;
            }

            settings.ActiveDisplayMode = DisplayMode.AudioReactive;
            NotifyDisplayModeChanged();

            audioReactiveCts?.Cancel();
            audioReactiveCts?.Dispose();
            audioReactiveCts = new CancellationTokenSource();
            var token = audioReactiveCts.Token;

            audioAnalyzer ??= new AudioAnalyzer();
            audioEffectGenerator ??= new AudioReactiveEffectGenerator(ledCount);

            if (audioCaptureService is null)
            {
                audioCaptureService = new AudioCaptureService();
                audioCaptureService.SamplesAvailable += (samples, count, format) =>
                    audioAnalyzer!.OnSamplesAvailable(samples, count, format);
                audioCaptureService.CaptureFailed += ex =>
                    Debug.WriteLine($"[DIAG] AudioReactive: capture WASAPI nie powiódł się: {ex?.Message}");
            }

            audioAnalyzer.FrameAnalyzed += OnAudioFrameAnalyzed;

            currentAudioMode = mode;
            lock (audioFrameLock)
            {
                currentAudioSettings = audioSettings;
            }
            audioAnalyzer.SetLiveParameters(audioSettings);

            isAudioReactiveModeActive = true;
            audioCaptureService.Start();
            UpdateRealtimeSession(true);

            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        AudioSpectrumFrame frameSnapshot;
                        AudioReactiveMode modeSnapshot;
                        AudioReactiveSettings settingsSnapshot;
                        lock (audioFrameLock)
                        {
                            frameSnapshot = latestAudioFrame;
                            settingsSnapshot = currentAudioSettings;
                        }

                        modeSnapshot = currentAudioMode;

                        RgbColor[] ledFrame = audioEffectGenerator!.GenerateFrame(frameSnapshot, modeSnapshot, settingsSnapshot);
                        lock (audioFrameLock)
                        {
                            if (latestAudioLedFrame.Length != ledFrame.Length)
                            {
                                latestAudioLedFrame = new RgbColor[ledFrame.Length];
                            }
                            Array.Copy(ledFrame, latestAudioLedFrame, ledFrame.Length);
                        }
                        SendAndRememberFrame(ledFrame);

                        await Task.Delay(AudioReactiveFrameIntervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Oczekiwane zakończenie przy ExitAudioReactiveMode/Dispose - wychodzimy
                        // z pętli całkowicie (jedyny akceptowalny "koniec na dobre").
                        break;
                    }
                    catch (Exception ex)
                    {
                        // FIX: try/catch jest teraz WEWNĄTRZ pętli while, nie wokół niej - pojedyncza
                        // niespodziewana klatka z wyjątkiem (np. przyszły błąd w generatorze efektu)
                        // już nie zabija trwale całej wysyłki Audio Reactive na cichym błędzie. Krótkie
                        // opóźnienie zapobiega "busy loop" logowania w razie błędu powtarzającego się
                        // w każdej iteracji.
                        Debug.WriteLine($"[DIAG] AudioReactive: błąd w pętli wysyłki ramek (kontynuuję): {ex.Message}");

                        try
                        {
                            await Task.Delay(AudioReactiveFrameIntervalMs, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }
            }, token);

            Debug.WriteLine($"[DIAG] PipelineManager: uruchomiono Audio Reactive, tryb={mode}.");
        }

        // Aktualizuje tryb efektu i/lub pełną konfigurację (kolory, czułość, decay, próg
        // beatu) bez restartu capture WASAPI - wywoływane gdy użytkownik zmienia wybór w UI
        // (np. przesuwa slider) podczas gdy Audio Reactive jest już aktywny.
        public void UpdateAudioReactiveParameters(AudioReactiveMode mode, AudioReactiveSettings audioSettings)
        {
            currentAudioMode = mode;

            lock (audioFrameLock)
            {
                currentAudioSettings = audioSettings;
            }

            // Sensitivity/BeatThreshold oraz wzmocnienia i granice pasm żyją wewnątrz AudioAnalyzer
            // (nie w PipelineManager), bo to on wykonuje analizę RMS/FFT/beat na własnym wątku
            // NAudio - muszą być propagowane osobnym wywołaniem, nie tylko zapisane w
            // currentAudioSettings.
            audioAnalyzer?.SetLiveParameters(audioSettings);
        }

        // Publiczny getter aktualnego stanu Audio Reactive - używany przez UI (DashboardPage)
        // do odczytania "na żywo" ostatnio ustawionych parametrów (np. po powrocie na stronę
        // Dashboard, gdy tryb był już aktywny wcześniej w tej sesji aplikacji).
        public AudioReactiveSettings GetCurrentAudioReactiveSettings()
        {
            lock (audioFrameLock)
            {
                return currentAudioSettings;
            }
        }

        // Wywoływane na wewnętrznym wątku audio NAudio - musi być szybkie, tylko zapisuje
        // najnowszy wynik analizy; faktyczne generowanie i wysyłka ramki dzieje się w pętli
        // Task.Run z EnterAudioReactiveMode, w stałym, przewidywalnym tempie.
        private void OnAudioFrameAnalyzed(AudioSpectrumFrame frame)
        {
            lock (audioFrameLock)
            {
                latestAudioFrame = frame;
            }
        }

        public void ExitAudioReactiveMode()
        {
            if (!isAudioReactiveModeActive) return;

            isAudioReactiveModeActive = false;

            audioReactiveCts?.Cancel();
            audioCaptureService?.Stop();

            if (audioAnalyzer is not null)
            {
                audioAnalyzer.FrameAnalyzed -= OnAudioFrameAnalyzed;
            }

            Debug.WriteLine("[DIAG] PipelineManager: zatrzymano Audio Reactive.");
        }

        public void EnterCustomEffectsMode()
        {
            if (isCustomEffectsModeActive)
            {
                return;
            }

            ExitAudioReactiveMode();
            settings.ActiveDisplayMode = DisplayMode.CustomEffects;
            NotifyDisplayModeChanged();

            customEffectCts?.Cancel();
            customEffectCts?.Dispose();
            customEffectCts = new CancellationTokenSource();
            CancellationToken token = customEffectCts.Token;

            customEffectGenerator ??= new CustomAmbientEffectGenerator(ledCount);
            customDiyRenderer ??= new CustomDiyEffectRenderer(ledCount);
            isCustomEffectsModeActive = true;
            UpdateRealtimeSession(true);

            _ = Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        double dt = sw.Elapsed.TotalSeconds;
                        sw.Restart();

                        RgbColor[] frame;
                        if (settings.UseDiyStudioEffect && settings.ActiveDiyEffectConfig is { Frames.Count: > 0 } diyCfg)
                        {
                            frame = customDiyRenderer.RenderFrame(diyCfg, dt);
                        }
                        else
                        {
                            var primary = new RgbColor(settings.CustomEffectPrimaryR, settings.CustomEffectPrimaryG, settings.CustomEffectPrimaryB);
                            var secondary = new RgbColor(settings.CustomEffectSecondaryR, settings.CustomEffectSecondaryG, settings.CustomEffectSecondaryB);

                            frame = customEffectGenerator.GenerateFrame(
                                settings.CustomEffect,
                                dt,
                                settings.CustomEffectSpeed,
                                settings.CustomEffectIntensity,
                                primary,
                                secondary,
                                settings.CustomEffectSpread,
                                settings.CustomEffectReverse);
                        }

                        SendAndRememberFrame(frame);
                        await Task.Delay(16, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[DIAG] CustomEffects: błąd klatki ({ex.Message})");
                        try { await Task.Delay(32, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                    }
                }
            }, token);

            Debug.WriteLine($"[DIAG] PipelineManager: uruchomiono Efekty C# ({settings.CustomEffect}).");
        }

        public void ExitCustomEffectsMode()
        {
            if (!isCustomEffectsModeActive) return;

            isCustomEffectsModeActive = false;
            customEffectCts?.Cancel();
            Debug.WriteLine("[DIAG] PipelineManager: zatrzymano Efekty C#.");
        }

        private void StartVideoSyncFrameTransition(ReadOnlySpan<RgbColor> firstVideoSyncFrame)

        {
            Debug.WriteLine(
    "[DIAG] PipelineManager: odebrano pierwszą klatkę Video Sync; uruchamiam fade.");
            RgbColor[] startFrame;
            RgbColor[] targetFrame;

            lock (transitionLock)
            {
                if (!isWaitingForVideoSyncFrame)
                {
                    return;
                }

                isWaitingForVideoSyncFrame = false;
                startFrame = pendingVideoSyncStartFrame is { Length: var length } && length == ledCount
                    ? (RgbColor[])pendingVideoSyncStartFrame.Clone()
                    : GetLastFrameOrBlack();

                pendingVideoSyncStartFrame = null;
                targetFrame = firstVideoSyncFrame.ToArray();
            }

            StartFrameTransition(targetFrame, onCompleted: () =>
            {
                Debug.WriteLine(
                    "[DIAG] PipelineManager: zakończono płynne przejście do Video Sync.");
            }, startFrame);
        }
        private void StartFrameTransition(
    RgbColor[] targetFrame,
    Action onCompleted,
    RgbColor[]? explicitStartFrame = null)
        {
            if (!isRunning || targetFrame.Length != ledCount)
            {
                return;
            }
            Debug.WriteLine(
    $"[DIAG] FADE START: mode={settings.ActiveDisplayMode}, " +
    $"duration={TransitionDurationMs} ms, leds={ledCount}.");
            RgbColor[] startFrame;
            CancellationToken token;
            long generation;

            lock (transitionLock)
            {
                transitionCts?.Cancel();
                transitionCts?.Dispose();

                transitionCts = new CancellationTokenSource();
                token = transitionCts.Token;

                generation = Interlocked.Increment(ref transitionGeneration);
                startFrame = explicitStartFrame ?? GetLastFrameOrBlack();

                isWaitingForVideoSyncFrame = false;
                isTransitionActive = true;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    const int frameCount = TransitionDurationMs / TransitionFrameIntervalMs;
                    var interpolatedFrame = new RgbColor[ledCount];

                    for (int step = 1; step <= frameCount; step++)
                    {
                        token.ThrowIfCancellationRequested();

                        double linearProgress = step / (double)frameCount;

                        // Ease-out: start łagodny, końcówka stabilna; ogranicza widoczne skoki.
                        double progress = 1.0 - Math.Pow(1.0 - linearProgress, 3.0);

                        InterpolateFrames(startFrame, targetFrame, interpolatedFrame, progress);
                        SendAndRememberFrame(interpolatedFrame);

                        await Task.Delay(TransitionFrameIntervalMs, token)
                            .ConfigureAwait(false);
                    }

                    if (!token.IsCancellationRequested &&
                        Volatile.Read(ref transitionGeneration) == generation)
                    {
                        onCompleted();
                        Debug.WriteLine("[DIAG] FADE END.");
                    }
                }
                catch (OperationCanceledException)
                {
                    // Zostało rozpoczęte nowsze przejście.
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"[DIAG] PipelineManager: błąd płynnego przejścia: {ex.Message}");
                }
                finally
                {
                    if (!token.IsCancellationRequested &&
                        Volatile.Read(ref transitionGeneration) == generation)
                    {
                        lock (transitionLock)
                        {
                            if (Volatile.Read(ref transitionGeneration) == generation)
                            {
                                isTransitionActive = false;
                            }
                        }
                    }
                }
            }, CancellationToken.None);
        }

        private RgbColor[] GetLastFrameOrBlack()
        {
            if (lastSentFrame is { Length: var length } && length == ledCount)
            {
                return (RgbColor[])lastSentFrame.Clone();
            }

            return new RgbColor[ledCount];
        }

        /// <summary>
        /// Zwraca kopię ostatnio wysłanej ramki LED (do podglądu na żywo w UI i Web UI).
        /// </summary>
        public RgbColor[] GetLatestLedColorsSnapshot() => GetLastFrameOrBlack();
        private ReadOnlySpan<RgbColor> ApplyMasterBrightness(
    ReadOnlySpan<RgbColor> sourceFrame)
        {
            int brightnessPercent = settings.MasterBrightnessPercent;
            NightScheduleFactors night = cachedNightFactors;

            if (brightnessPercent >= 100 && !night.IsActive)
            {
                return sourceFrame;
            }

            if (masterBrightnessFrame is null ||
                masterBrightnessFrame.Length != sourceFrame.Length)
            {
                masterBrightnessFrame = new RgbColor[sourceFrame.Length];
            }

            float baseMultiplier = (brightnessPercent / 100f) * night.BrightnessScale;
            float mulR = baseMultiplier * night.RedScale;
            float mulG = baseMultiplier * night.GreenScale;
            float mulB = baseMultiplier * night.BlueScale;

            for (int index = 0; index < sourceFrame.Length; index++)
            {
                RgbColor color = sourceFrame[index];

                masterBrightnessFrame[index] = new RgbColor(
                    (byte)Math.Clamp(
                        MathF.Round(color.R * mulR),
                        0f,
                        255f),
                    (byte)Math.Clamp(
                        MathF.Round(color.G * mulG),
                        0f,
                        255f),
                    (byte)Math.Clamp(
                        MathF.Round(color.B * mulB),
                        0f,
                        255f));
            }

            return masterBrightnessFrame;
        }
        private void SendAndRememberFrame(ReadOnlySpan<RgbColor> frame)
        {
            if (frame.Length == ledCount)
            {
                if (lastRawFrame is null || lastRawFrame.Length != ledCount)
                {
                    lastRawFrame = new RgbColor[ledCount];
                }

                frame.CopyTo(lastRawFrame);
            }

            ReadOnlySpan<RgbColor> masterBrightnessAdjustedFrame =
                ApplyMasterBrightness(frame);

            outputDevice.SendFrame(masterBrightnessAdjustedFrame);

            if (lastSentFrame is null || lastSentFrame.Length != ledCount)
            {
                lastSentFrame = new RgbColor[ledCount];
            }

            // Zapamiętujemy realnie wysłaną ramkę, aby kolejne fade'y zaczynały się
            // z faktycznego koloru widocznego na LED, także przy Master Brightness < 100%.
            masterBrightnessAdjustedFrame.CopyTo(lastSentFrame);
        }

        private static void InterpolateFrames(
            ReadOnlySpan<RgbColor> start,
            ReadOnlySpan<RgbColor> target,
            Span<RgbColor> destination,
            double progress)
        {
            for (int index = 0; index < destination.Length; index++)
            {
                RgbColor from = start[index];
                RgbColor to = target[index];

                destination[index] = new RgbColor(
                    (byte)Math.Round(from.R + (to.R - from.R) * progress),
                    (byte)Math.Round(from.G + (to.G - from.G) * progress),
                    (byte)Math.Round(from.B + (to.B - from.B) * progress));
            }
        }
        private async Task FpsCounterLoopAsync()
        {
            try
            {
                while (isRunning)
                {
                    await Task.Delay(250, cts.Token);

                    cachedNightFactors = NightScheduleEvaluator.Evaluate(settings, TimeOnly.FromDateTime(DateTime.Now));
                    EvaluateLowFpsWatchdog();

                    double elapsedSeconds = fpsStopwatch.Elapsed.TotalSeconds;
                    if (elapsedSeconds < 1.0) continue;

                    CurrentCaptureFps = Interlocked.Exchange(ref framesCaptured, 0) / elapsedSeconds;
                    CurrentSendFps = Interlocked.Exchange(ref framesSent, 0) / elapsedSeconds;
                    fpsStopwatch.Restart();
                }
            }
            catch (OperationCanceledException)
            {
                // Oczekiwane zamknięcie przy Dispose().
            }
        }

        private void EvaluateLowFpsWatchdog()
        {
            if (!settings.EnableLowFpsWatchdog ||
                settings.ActiveDisplayMode != DisplayMode.VideoSync ||
                isAmbientModeActive ||
                isAudioReactiveModeActive)
            {
                if (isWatchdogTriggered)
                {
                    isWatchdogTriggered = false;
                    WatchdogStateChanged?.Invoke(false);
                }

                return;
            }

            long lastTicks = Interlocked.Read(ref lastFrameTimestampTicks);
            if (lastTicks <= 0)
            {
                return;
            }

            double gapMs = (Stopwatch.GetTimestamp() - lastTicks) * 1000.0 / Stopwatch.Frequency;
            int thresholdMs = Math.Clamp(settings.LowFpsWatchdogThresholdMs, 300, 15000);

            if (gapMs >= thresholdMs && !isWatchdogTriggered)
            {
                isWatchdogTriggered = true;
                WatchdogStateChanged?.Invoke(true);
                Debug.WriteLine(
                    $"[DIAG] PipelineManager: Low-FPS Watchdog aktywowany (przerwa={gapMs:F0} ms, próg={thresholdMs} ms, akcja={settings.LowFpsWatchdogAction}).");

                if (settings.LowFpsWatchdogAction == LowFpsWatchdogAction.FadeOut)
                {
                    StartFrameTransition(new RgbColor[ledCount], () =>
                    {
                        Debug.WriteLine("[DIAG] PipelineManager: Low-FPS Watchdog płynnie wygasił LED.");
                    });
                }
            }
        }

        public void Dispose()
        {
            if (isDisposed) return;
            isDisposed = true;

            Stop();
            ambientEffectCts?.Dispose();

            ExitAudioReactiveMode();
            audioReactiveCts?.Dispose();
            audioCaptureService?.Dispose();

            ExitCustomEffectsMode();
            customEffectCts?.Dispose();

            lock (transitionLock)
            {
                transitionCts?.Cancel();
                transitionCts?.Dispose();
                transitionCts = null;
            }

            cts.Cancel();
            cts.Dispose();

            try
            {
                outputDevice.Close();
            }
            catch (Exception)
            {
                // Urządzenie mogło już być niedostępne - ignorujemy.
            }
        }
    }
}