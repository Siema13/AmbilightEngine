using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.ColorCalibration;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using Windows.Graphics.Capture;

namespace AmbilightEngine.Core.Pipeline
{
    /// <summary>
    /// Silnik uruchomieniowy dla Mapy Pokoju 2D (Multi-Monitor + Multi-WLED).
    /// Przechwytuje równolegle wszystkie aktywne monitory na mapie i wysyła zmapowane ramki DDP
    /// do wszystkich aktywnych kontrolerów WLED (z obsługą Video Sync, Audio Reactive, C# FX i Static Color).
    /// </summary>
    public sealed class RoomCanvasRuntime : IDisposable
    {
        private readonly AmbilightSettings settings;
        private readonly Func<RgbColor[]> getPrimaryStripSnapshot;
        private readonly Func<bool> getIsBlackout;
        private readonly Func<AudioSpectrumFrame?>? getLatestAudioFrame;
        private readonly MultiWledDdpManager ddpManager = new();

        private readonly object stateLock = new();
        private readonly Dictionary<string, WgcCaptureEngine> monitorCaptures = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, MonitorFrameGrid> monitorGrids = new(StringComparer.Ordinal);

        private List<ResolvedLedPoint> cachedPoints = new();
        private Dictionary<string, RgbColor[]> latestSnapshot = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (float[] R, float[] G, float[] B)> temporalSmoothState = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (int LedCount, AudioReactiveEffectGenerator Generator)> audioShapeGenerators = new(StringComparer.Ordinal);
        private readonly SixAxisColorCalibrator sixAxisCalibrator = new();
        private CancellationTokenSource? loopCts;
        private Task? loopTask;
        private volatile bool isPausedForAmbient;
        private volatile bool calibrationSceneBypass;
        private bool disposed;

        // Cache tablic LUT dla potoku VideoSync (przebudowywane wyłącznie po zmianie parametrów).
        private double cachedGammaValue = double.NaN;
        private float[] gammaLut = ImageProcessor.BuildGammaLut(2.2f);
        private double cachedShadowBoost = double.NaN;
        private float[] shadowBoostLut = ImageProcessor.BuildShadowBoostLut(1.0f);
        private string cachedChannelKey = string.Empty;
        private byte[] channelLutR = ImageProcessor.BuildChannelLut(1f, 1f, 0f, false);
        private byte[] channelLutG = ImageProcessor.BuildChannelLut(1f, 1f, 0f, false);
        private byte[] channelLutB = ImageProcessor.BuildChannelLut(1f, 1f, 0f, false);
        private int cachedKelvin = int.MinValue;
        private float tempFactorR = 1f, tempFactorG = 1f, tempFactorB = 1f;
        private string cachedSixAxisKey = string.Empty;
        private string cachedWallKey = string.Empty;
        private bool wallCompEnabled;
        private float wallCompR = 1f, wallCompG = 1f, wallCompB = 1f;

        public void SetCalibrationSceneBypass(bool active)
        {
            calibrationSceneBypass = active;
        }

        public bool IsRunning => loopCts is not null && !loopCts.IsCancellationRequested;
        public bool IsPausedForAmbient => isPausedForAmbient;

        public RoomCanvasRuntime(
            AmbilightSettings settings,
            Func<RgbColor[]> getPrimaryStripSnapshot,
            Func<bool> getIsBlackout)
            : this(settings, getPrimaryStripSnapshot, getIsBlackout, null)
        {
        }

        public RoomCanvasRuntime(
            AmbilightSettings settings,
            Func<RgbColor[]> getPrimaryStripSnapshot,
            Func<bool> getIsBlackout,
            Func<AudioSpectrumFrame?>? getLatestAudioFrame)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            this.getPrimaryStripSnapshot = getPrimaryStripSnapshot ?? throw new ArgumentNullException(nameof(getPrimaryStripSnapshot));
            this.getIsBlackout = getIsBlackout ?? throw new ArgumentNullException(nameof(getIsBlackout));
            this.getLatestAudioFrame = getLatestAudioFrame;
        }

        public void StartOrRefresh(bool canDisableCaptureBorder)
        {
            lock (stateLock)
            {
                if (disposed) return;

                RoomCanvasConfig cfg = settings.RoomCanvas ?? new RoomCanvasConfig();
                if (!cfg.Enabled)
                {
                    StopInternal();
                    return;
                }

                cachedPoints = RoomLedLayoutGenerator.GeneratePoints(cfg);
                ddpManager.SyncControllers(cfg.Controllers);
                SyncMonitorCapturesInternal(cfg.Monitors, canDisableCaptureBorder);

                if (loopCts is null || loopCts.IsCancellationRequested)
                {
                    loopCts = new CancellationTokenSource();
                    CancellationToken ct = loopCts.Token;
                    loopTask = Task.Run(() => RenderLoopAsync(ct), ct);
                }
            }
        }

        public void Stop()
        {
            lock (stateLock)
            {
                isPausedForAmbient = false;
                StopInternal();
            }
        }

        /// <summary>
        /// Wstrzymuje wysyłkę ramek DDP na czas uśpienia/blokady/bezczynności i zwalnia tryb realtime
        /// na wszystkich dodatkowych sterownikach WLED, aby przeszły na swoje własne presety WLED.
        /// </summary>
        public void PauseForAmbient()
        {
            isPausedForAmbient = true;
            _ = ddpManager.ReleaseRealtimeAllAsync();
        }

        /// <summary>
        /// Wznawia pracę Mapy Pokoju 2D po wybudzeniu/odblokowaniu. Gdy <paramref name="restartCaptures"/>
        /// ma wartość true (po uśpieniu systemu), odtwarza sesje WGC wszystkich monitorów.
        /// </summary>
        public void ResumeFromAmbient(bool canDisableCaptureBorder, bool restartCaptures = false)
        {
            lock (stateLock)
            {
                if (disposed) return;

                isPausedForAmbient = false;

                RoomCanvasConfig cfg = settings.RoomCanvas ?? new RoomCanvasConfig();
                if (!cfg.Enabled)
                {
                    StopInternal();
                    return;
                }

                if (restartCaptures)
                {
                    foreach (WgcCaptureEngine eng in monitorCaptures.Values)
                    {
                        try { eng.Dispose(); } catch { }
                    }
                    monitorCaptures.Clear();
                    monitorGrids.Clear();
                    temporalSmoothState.Clear();
                }

                cachedPoints = RoomLedLayoutGenerator.GeneratePoints(cfg);
                ddpManager.SyncControllers(cfg.Controllers);
                SyncMonitorCapturesInternal(cfg.Monitors, canDisableCaptureBorder);

                if (loopCts is null || loopCts.IsCancellationRequested)
                {
                    loopCts = new CancellationTokenSource();
                    CancellationToken ct = loopCts.Token;
                    loopTask = Task.Run(() => RenderLoopAsync(ct), ct);
                }
            }
        }

        public IReadOnlyDictionary<string, RgbColor[]> GetLatestColorsSnapshot()
        {
            lock (stateLock)
            {
                var copy = new Dictionary<string, RgbColor[]>(latestSnapshot.Count, StringComparer.Ordinal);
                foreach (var kv in latestSnapshot)
                {
                    var arr = new RgbColor[kv.Value.Length];
                    Array.Copy(kv.Value, arr, kv.Value.Length);
                    copy[kv.Key] = arr;
                }
                return copy;
            }
        }

        private void SyncMonitorCapturesInternal(IReadOnlyList<RoomMonitorItem> monitors, bool canDisableCaptureBorder)
        {
            var wantedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (RoomMonitorItem mon in monitors)
            {
                if (!mon.IsEnabled || string.IsNullOrWhiteSpace(mon.DeviceName)) continue;
                wantedIds.Add(mon.Id);

                if (monitorCaptures.ContainsKey(mon.Id))
                {
                    continue;
                }

                try
                {
                    IntPtr hmon = MonitorCaptureHelper.FindMonitorHandleByDeviceName(mon.DeviceName);
                    if (hmon == IntPtr.Zero) continue;

                    GraphicsCaptureItem item = MonitorCaptureHelper.CreateItemForMonitor(hmon);
                    var grid = new MonitorFrameGrid(24, 14);
                    monitorGrids[mon.Id] = grid;

                    bool enableHdr = settings.HdrToneMappingMode switch
                    {
                        HdrToneMappingMode.ForceHdr => true,
                        HdrToneMappingMode.Off => false,
                        _ => HdrDisplayDetector.IsMonitorHdr(hmon)
                    };

                    var engine = new WgcCaptureEngine
                    {
                        IsBorderRequired = !canDisableCaptureBorder,
                        EnableGpuDownscaling = true,
                        DownscaleMaxWidth = 320,
                        DownscaleMaxHeight = 180,
                        MaxCaptureFps = settings.CaptureMaxFps > 0 ? Math.Min(settings.CaptureMaxFps, 60) : 60,
                        EnableHdrCapture = enableHdr,
                        HdrAlgorithm = settings.HdrToneMappingAlgorithm,
                        HdrExposure = (float)Math.Clamp(settings.HdrExposure, 0.2, 4.0)
                    };

                    string monitorKey = mon.Id;
                    engine.OnFrameCaptured += (rawPixels, width, height, stride) =>
                    {
                        if (monitorGrids.TryGetValue(monitorKey, out MonitorFrameGrid? targetGrid))
                        {
                            targetGrid.ExtractFromBgra32(rawPixels, width, height, stride);
                        }
                    };

                    engine.Start(item);
                    monitorCaptures[mon.Id] = engine;
                }
                catch
                {
                    // Ignoruj odłączony lub niedostępny monitor — pozostałe pracują dalej
                }
            }

            // Zatrzymaj i usuń monitory, które zostały wyłączone lub usunięte
            var toRemove = monitorCaptures.Keys.Where(id => !wantedIds.Contains(id)).ToList();
            foreach (string id in toRemove)
            {
                monitorCaptures[id].Dispose();
                monitorCaptures.Remove(id);
                monitorGrids.TryRemove(id, out _);
            }
        }

        private async Task RenderLoopAsync(CancellationToken ct)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20)); // ~50 FPS
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    StepFrame();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void StepFrame()
        {
            if (isPausedForAmbient)
            {
                return;
            }

            RoomCanvasConfig cfg;
            List<ResolvedLedPoint> points;

            lock (stateLock)
            {
                if (disposed) return;
                cfg = settings.RoomCanvas ?? new RoomCanvasConfig();
                if (!cfg.Enabled) return;
                points = cachedPoints;
            }

            if (getIsBlackout())
            {
                ddpManager.SendBlackoutAll();
                lock (stateLock)
                {
                    latestSnapshot = RoomColorMapper.AllocateControllerBuffers(cfg);
                }
                return;
            }

            Dictionary<string, RgbColor[]> frames;
            DisplayMode mode = settings.ActiveDisplayMode;

            if (mode == DisplayMode.StaticColor)
            {
                double bScale = Math.Clamp(settings.MasterBrightnessPercent, 0, 100) / 100.0;
                var col = new RgbColor(
                    (byte)Math.Round(settings.StaticColorR * bScale),
                    (byte)Math.Round(settings.StaticColorG * bScale),
                    (byte)Math.Round(settings.StaticColorB * bScale));
                frames = RoomColorMapper.MapStaticColor(cfg, col);
            }
            else if (mode == DisplayMode.AudioReactive)
            {
                AudioSpectrumFrame? audioFrame = getLatestAudioFrame?.Invoke();
                if (audioFrame.HasValue)
                {
                    frames = MapAudioReactivePerShape(cfg, audioFrame.Value);
                }
                else
                {
                    RgbColor[] strip = getPrimaryStripSnapshot();
                    frames = RoomColorMapper.MapSpatial2DEffectColors(cfg, points, strip);
                }
            }
            else if (mode == DisplayMode.CustomEffects)
            {
                RgbColor[] strip = getPrimaryStripSnapshot();
                frames = RoomColorMapper.MapSpatial2DEffectColors(cfg, points, strip);
            }
            else
            {
                // VideoSync — próbkujemy surowe kolory 2D z monitorów, a następnie przepuszczamy
                // przez pełny potok obrazu i kalibracji identyczny z ImageProcessor (jasność profilu,
                // nasycenie, temperatura K, próg czerni, gamma, cienie, szum, czułość, łuna czerni,
                // WallDistanceBlend, wygładzanie czasowe EMA/liniowe + fazowe, 6-osiowe HSV, LUT kanałów,
                // macierz 3x3, kolor ściany, minimalna jasność, MasterBrightness oraz tryb nocny).
                frames = RoomColorMapper.MapVideoSyncFrames(
                    cfg,
                    points,
                    monitorGrids,
                    saturationBoost: 1.0,
                    masterBrightnessPercent: 100);

                NightScheduleFactors night = NightScheduleEvaluator.Evaluate(settings, TimeOnly.FromDateTime(DateTime.Now));
                ApplyVideoSyncImagePipeline(frames, night);
            }

            // Wysyłaj do dodatkowych kontrolerów (oraz głównego, jeśli jego IP różni się lub gdy chcemy pełne sterowanie Multi-WLED)
            string primaryIp = (settings.EspIpAddress ?? string.Empty).Trim();
            var toSend = new Dictionary<string, RgbColor[]>(StringComparer.Ordinal);
            foreach (WledControllerItem ctrl in cfg.Controllers)
            {
                if (!ctrl.IsEnabled) continue;
                if (!frames.TryGetValue(ctrl.Id, out RgbColor[]? buf)) continue;

                // W trybie VideoSync unikamy kolizji dwóch strumieni DDP na to samo IP co główny PipelineManager:
                // jeśli użytkownik ma osobny kontroler (inne IP) LUB gdy to dodatkowy kontroler, wysyłamy z MultiWledDdpManager.
                // Jeśli kontroler ma to samo IP co główny WLED, wysyłamy go tylko gdy nie ma aktywnego głównego strumienia albo w trybie Multi-WLED.
                bool isSameAsPrimaryIp = !string.IsNullOrEmpty(primaryIp) &&
                    string.Equals((ctrl.IpAddress ?? string.Empty).Trim(), primaryIp, StringComparison.OrdinalIgnoreCase);

                if (!isSameAsPrimaryIp)
                {
                    toSend[ctrl.Id] = buf;
                }
            }

            if (toSend.Count > 0)
            {
                ddpManager.SendAllFrames(toSend);
            }

            lock (stateLock)
            {
                latestSnapshot = frames;
            }
        }

        /// <summary>
        /// Generuje niezależny, poprawnie wyskalowany efekt Audio Reactive dla każdego kształtu/lampy LED
        /// (np. pionowej lampy WS2814 obok monitora), zamiast próbkować jedną kolumnę X z obwodowej taśmy monitora.
        /// </summary>
        internal Dictionary<string, RgbColor[]> MapAudioReactivePerShape(
            RoomCanvasConfig cfg,
            AudioSpectrumFrame audioFrame)
        {
            var buffers = RoomColorMapper.AllocateControllerBuffers(cfg);
            AudioReactiveMode audioMode = settings.AudioReactiveMode;
            AudioReactiveSettings audioSettings = settings.AudioReactiveSettings ?? new AudioReactiveSettings();

            NightScheduleFactors night = NightScheduleEvaluator.Evaluate(settings, TimeOnly.FromDateTime(DateTime.Now));
            double masterScale = Math.Clamp(settings.MasterBrightnessPercent, 0, 100) / 100.0;
            double brightnessScale = masterScale * (night.IsActive ? night.BrightnessScale : 1.0);
            double rScale = brightnessScale * (night.IsActive ? night.RedScale : 1.0);
            double gScale = brightnessScale * (night.IsActive ? night.GreenScale : 1.0);
            double bScale = brightnessScale * (night.IsActive ? night.BlueScale : 1.0);

            var activeShapeIds = new HashSet<string>(StringComparer.Ordinal);
            AudioReactiveSettings linearSettings = CloneAudioSettingsWithoutWrapOffset(audioSettings);

            foreach (LedShapeItem shape in cfg.Shapes)
            {
                if (!shape.IsEnabled || shape.LedCount <= 0) continue;
                if (!buffers.TryGetValue(shape.ControllerId ?? string.Empty, out RgbColor[]? target)) continue;

                activeShapeIds.Add(shape.Id);

                if (!audioShapeGenerators.TryGetValue(shape.Id, out var entry) || entry.LedCount != shape.LedCount)
                {
                    entry = (shape.LedCount, new AudioReactiveEffectGenerator(shape.LedCount));
                    audioShapeGenerators[shape.Id] = entry;
                }

                // Na kształtach liniowych (np. pionowa lampa boczna WS2814) nie zawijamy początku paska
                // o bazowy offset monitora (+16%), żeby VU meter / pasek nie dzielił się w połowie lampy.
                AudioReactiveSettings effectiveSettings = shape.ShapeType == LedShapeType.Rectangle
                    ? audioSettings
                    : linearSettings;

                RgbColor[] generated = entry.Generator.GenerateFrame(audioFrame, audioMode, effectiveSettings);
                int startIdx = Math.Max(0, shape.StartLedIndex);
                int count = Math.Min(generated.Length, Math.Max(0, target.Length - startIdx));

                for (int i = 0; i < count; i++)
                {
                    int srcIdx = shape.ReverseDirection ? (count - 1 - i) : i;
                    RgbColor c = generated[srcIdx];
                    target[startIdx + i] = new RgbColor(
                        (byte)Math.Clamp((int)Math.Round(c.R * rScale), 0, 255),
                        (byte)Math.Clamp((int)Math.Round(c.G * gScale), 0, 255),
                        (byte)Math.Clamp((int)Math.Round(c.B * bScale), 0, 255));
                }
            }

            // Usuń generatory dla skasowanych/wyłączonych kształtów
            var stale = audioShapeGenerators.Keys.Where(id => !activeShapeIds.Contains(id)).ToList();
            foreach (string id in stale)
            {
                audioShapeGenerators.Remove(id);
            }

            return buffers;
        }

        private static AudioReactiveSettings CloneAudioSettingsWithoutWrapOffset(AudioReactiveSettings source)
        {
            // Anuluje bazowe przesunięcie 16% z AudioReactiveEffectGenerator.PostProcessFrame,
            // przeznaczone wyłącznie dla obwodowej taśmy monitora (środek dołu).
            const int DefaultBaseOffsetPercent = 16;

            AudioReactiveSettings copy = source.Clone();
            copy.StripOffsetPercent = -DefaultBaseOffsetPercent;
            return copy;
        }

        private void RefreshColorPipelineCaches(AppProfile profile)
        {
            double gamma = Math.Clamp(profile.GammaValue, 1.0, 4.0);
            if (Math.Abs(gamma - cachedGammaValue) > 0.0001)
            {
                gammaLut = ImageProcessor.BuildGammaLut((float)gamma);
                cachedGammaValue = gamma;
            }

            double shadow = Math.Clamp(settings.ShadowBoostStrength, 1.0, 4.0);
            if (Math.Abs(shadow - cachedShadowBoost) > 0.0001)
            {
                shadowBoostLut = ImageProcessor.BuildShadowBoostLut((float)shadow);
                cachedShadowBoost = shadow;
            }

            int kelvin = Math.Clamp(profile.ColorTemperatureKelvin, 1000, 12000);
            if (kelvin != cachedKelvin)
            {
                (float rn, float gn, float bn) = ImageProcessor.KelvinToRgb(6500f);
                (float rt, float gt, float bt) = ImageProcessor.KelvinToRgb(kelvin);
                tempFactorR = rn <= 0f ? 1f : rt / rn;
                tempFactorG = gn <= 0f ? 1f : gt / gn;
                tempFactorB = bn <= 0f ? 1f : bt / bn;
                cachedKelvin = kelvin;
            }

            bool ws2812Curve = settings.UseWs2812CurveCompensation;
            string chKey = FormattableString.Invariant(
                $"{ws2812Curve}|{settings.ChannelGainR:F3},{settings.ChannelGammaR:F3},{settings.ChannelOffsetR:F3}|{settings.ChannelGainG:F3},{settings.ChannelGammaG:F3},{settings.ChannelOffsetG:F3}|{settings.ChannelGainB:F3},{settings.ChannelGammaB:F3},{settings.ChannelOffsetB:F3}");
            if (!string.Equals(chKey, cachedChannelKey, StringComparison.Ordinal))
            {
                channelLutR = ImageProcessor.BuildChannelLut(
                    (float)Math.Clamp(settings.ChannelGainR, 0.2, 2.0),
                    (float)Math.Clamp(settings.ChannelGammaR, 0.3, 3.0),
                    (float)Math.Clamp(settings.ChannelOffsetR, -0.2, 0.2),
                    ws2812Curve);
                channelLutG = ImageProcessor.BuildChannelLut(
                    (float)Math.Clamp(settings.ChannelGainG, 0.2, 2.0),
                    (float)Math.Clamp(settings.ChannelGammaG, 0.3, 3.0),
                    (float)Math.Clamp(settings.ChannelOffsetG, -0.2, 0.2),
                    ws2812Curve);
                channelLutB = ImageProcessor.BuildChannelLut(
                    (float)Math.Clamp(settings.ChannelGainB, 0.2, 2.0),
                    (float)Math.Clamp(settings.ChannelGammaB, 0.3, 3.0),
                    (float)Math.Clamp(settings.ChannelOffsetB, -0.2, 0.2),
                    ws2812Curve);
                cachedChannelKey = chKey;
            }

            string saKey = FormattableString.Invariant(
                $"{settings.SixAxisRedHue:F2},{settings.SixAxisRedSat:F2}|{settings.SixAxisYellowHue:F2},{settings.SixAxisYellowSat:F2}|{settings.SixAxisGreenHue:F2},{settings.SixAxisGreenSat:F2}|{settings.SixAxisCyanHue:F2},{settings.SixAxisCyanSat:F2}|{settings.SixAxisBlueHue:F2},{settings.SixAxisBlueSat:F2}|{settings.SixAxisMagentaHue:F2},{settings.SixAxisMagentaSat:F2}");
            if (!string.Equals(saKey, cachedSixAxisKey, StringComparison.Ordinal))
            {
                sixAxisCalibrator.Configure(
                    (float)settings.SixAxisRedHue, (float)settings.SixAxisRedSat,
                    (float)settings.SixAxisYellowHue, (float)settings.SixAxisYellowSat,
                    (float)settings.SixAxisGreenHue, (float)settings.SixAxisGreenSat,
                    (float)settings.SixAxisCyanHue, (float)settings.SixAxisCyanSat,
                    (float)settings.SixAxisBlueHue, (float)settings.SixAxisBlueSat,
                    (float)settings.SixAxisMagentaHue, (float)settings.SixAxisMagentaSat);
                cachedSixAxisKey = saKey;
            }

            string wallKey = FormattableString.Invariant($"{settings.WallColorHex}|{settings.WallColorStrength:F3}");
            if (!string.Equals(wallKey, cachedWallKey, StringComparison.Ordinal))
            {
                wallCompEnabled = false;
                wallCompR = wallCompG = wallCompB = 1f;
                float strength = Math.Clamp(settings.WallColorStrength, 0f, 1f);
                string hex = (settings.WallColorHex ?? string.Empty).Trim().TrimStart('#');
                if (strength >= 0.001f && hex.Length == 6)
                {
                    try
                    {
                        byte wr = Convert.ToByte(hex[0..2], 16);
                        byte wg = Convert.ToByte(hex[2..4], 16);
                        byte wb = Convert.ToByte(hex[4..6], 16);
                        wallCompR = Math.Max(0.05f, 1.0f + strength * (1.0f - wr / 128.0f));
                        wallCompG = Math.Max(0.05f, 1.0f + strength * (1.0f - wg / 128.0f));
                        wallCompB = Math.Max(0.05f, 1.0f + strength * (1.0f - wb / 128.0f));
                        wallCompEnabled = true;
                    }
                    catch
                    {
                        wallCompEnabled = false;
                    }
                }
                cachedWallKey = wallKey;
            }
        }

        /// <summary>
        /// Przepuszcza ramki VideoSync wszystkich kontrolerów z Mapy Pokoju 2D przez pełny potok
        /// ustawień obrazu i kalibracji zgodny z <see cref="ImageProcessor"/>.
        /// </summary>
        internal void ApplyVideoSyncImagePipeline(Dictionary<string, RgbColor[]> frames, NightScheduleFactors night)
        {
            AppProfile profile = settings.DefaultProfile ?? new AppProfile();
            RefreshColorPipelineCaches(profile);

            bool bypass = calibrationSceneBypass;
            float noiseFloor = settings.NoiseFloor;
            float shadowBoost = (float)Math.Clamp(settings.ShadowBoostStrength, 1.0, 4.0);
            float sensitivity = (float)Math.Clamp(settings.ColorSensitivity, 0.1, 6.0);
            int blackCutoff = Math.Clamp(profile.BlackCutoffThreshold, 0, 255);
            float saturation = (float)Math.Clamp(profile.SaturationBoost, 0.0, 3.0);
            float profileBrightness = Math.Clamp(profile.BrightnessPercent, 0, 100) / 100f;
            float minBrightnessFloor = Math.Clamp((int)settings.MinimumBrightnessFloor, 0, 255);
            bool glowEnabled = !bypass && settings.BlackBehavior == BlackBehavior.Glow;
            float glowBrightPct = Math.Clamp(settings.BlackGlowBrightnessPercent, 0, 100);
            float gammaVal = (float)Math.Clamp(profile.GammaValue, 1.0, 4.0);

            bool useLinear = settings.SmoothingAlgorithm == SmoothingAlgorithm.Linear;
            float baseSmooth = Math.Clamp(settings.SmoothingFactor, 0f, 0.96f);
            float phaseSmooth = (float)Math.Clamp(settings.PhaseSmoothingStrength, 0.0, 0.95);
            float combinedHold = Math.Clamp(1.0f - (1.0f - baseSmooth) * (1.0f - phaseSmooth * 0.85f), 0f, 0.97f);
            float attackBase = (float)Math.Clamp(settings.MotionAttackSpeed, 0.05, 5.0);
            float decayBase = (float)Math.Clamp(settings.MotionDecaySpeed, 0.05, 5.0);
            float alphaUp = bypass ? 0.55f : Math.Clamp((1.0f - combinedHold) * attackBase, 0.03f, 1.0f);
            float alphaDown = bypass ? 0.55f : Math.Clamp((1.0f - combinedHold) * decayBase, 0.03f, 1.0f);
            float spatialBlend = bypass ? 0f : (float)Math.Clamp(settings.WallDistanceBlend, 0.0, 1.0) * 0.28f;

            float cmRR = (float)Math.Clamp(settings.ColorMatrixRR, -0.5, 1.5);
            float cmRG = (float)Math.Clamp(settings.ColorMatrixRG, -0.5, 1.5);
            float cmRB = (float)Math.Clamp(settings.ColorMatrixRB, -0.5, 1.5);
            float cmGR = (float)Math.Clamp(settings.ColorMatrixGR, -0.5, 1.5);
            float cmGG = (float)Math.Clamp(settings.ColorMatrixGG, -0.5, 1.5);
            float cmGB = (float)Math.Clamp(settings.ColorMatrixGB, -0.5, 1.5);
            float cmBR = (float)Math.Clamp(settings.ColorMatrixBR, -0.5, 1.5);
            float cmBG = (float)Math.Clamp(settings.ColorMatrixBG, -0.5, 1.5);
            float cmBB = (float)Math.Clamp(settings.ColorMatrixBB, -0.5, 1.5);
            const float eps = 0.001f;
            bool hasCustomMatrix =
                MathF.Abs(cmRR - 1f) > eps || MathF.Abs(cmRG) > eps || MathF.Abs(cmRB) > eps ||
                MathF.Abs(cmGR) > eps || MathF.Abs(cmGG - 1f) > eps || MathF.Abs(cmGB) > eps ||
                MathF.Abs(cmBR) > eps || MathF.Abs(cmBG) > eps || MathF.Abs(cmBB - 1f) > eps;

            float masterScale = Math.Clamp(settings.MasterBrightnessPercent, 0, 100) / 100f;
            float nightMulR = masterScale * (night.IsActive ? night.BrightnessScale * night.RedScale : 1f);
            float nightMulG = masterScale * (night.IsActive ? night.BrightnessScale * night.GreenScale : 1f);
            float nightMulB = masterScale * (night.IsActive ? night.BrightnessScale * night.BlueScale : 1f);

            foreach (var kv in frames)
            {
                RgbColor[] buf = kv.Value;
                int len = buf.Length;
                if (len == 0) continue;

                var stageR = new float[len];
                var stageG = new float[len];
                var stageB = new float[len];
                bool anyLit = false;

                // Etap 1: NoiseFloor -> ShadowBoost -> Czułość & Temperatura K -> Próg czerni -> Nasycenie
                for (int i = 0; i < len; i++)
                {
                    float r = buf[i].R;
                    float g = buf[i].G;
                    float b = buf[i].B;

                    if (bypass)
                    {
                        float refLum = 0.299f * r + 0.587f * g + 0.114f * b;
                        if (refLum < 1.5f)
                        {
                            r = g = b = 0f;
                        }
                        else
                        {
                            anyLit = true;
                        }
                    }
                    else
                    {
                        if (noiseFloor > 0f)
                        {
                            if (r < noiseFloor) r *= r / noiseFloor;
                            if (g < noiseFloor) g *= g / noiseFloor;
                            if (b < noiseFloor) b *= b / noiseFloor;
                        }

                        if (shadowBoost > 1.0f)
                        {
                            r = shadowBoostLut[(byte)Math.Clamp(MathF.Round(r), 0f, 255f)];
                            g = shadowBoostLut[(byte)Math.Clamp(MathF.Round(g), 0f, 255f)];
                            b = shadowBoostLut[(byte)Math.Clamp(MathF.Round(b), 0f, 255f)];
                        }

                        r = Math.Clamp(r * sensitivity * tempFactorR, 0f, 255f);
                        g = Math.Clamp(g * sensitivity * tempFactorG, 0f, 255f);
                        b = Math.Clamp(b * sensitivity * tempFactorB, 0f, 255f);

                        float lum = 0.299f * r + 0.587f * g + 0.114f * b;
                        if (lum < blackCutoff)
                        {
                            r = g = b = 0f;
                        }
                        else
                        {
                            anyLit = true;
                            if (MathF.Abs(saturation - 1.0f) > 0.001f)
                            {
                                r = Math.Clamp(lum + (r - lum) * saturation, 0f, 255f);
                                g = Math.Clamp(lum + (g - lum) * saturation, 0f, 255f);
                                b = Math.Clamp(lum + (b - lum) * saturation, 0f, 255f);
                            }
                        }
                    }

                    stageR[i] = r;
                    stageG[i] = g;
                    stageB[i] = b;
                }

                // Łuna czerni (bias lighting), gdy wszystkie diody kontrolera są poniżej progu czerni
                if (glowEnabled && !anyLit)
                {
                    float level = 255f * MathF.Pow(glowBrightPct / 100f, 1.0f / gammaVal);
                    float gr = settings.BlackGlowColorR / 255f * level;
                    float gg = settings.BlackGlowColorG / 255f * level;
                    float gb = settings.BlackGlowColorB / 255f * level;
                    for (int i = 0; i < len; i++)
                    {
                        stageR[i] = gr;
                        stageG[i] = gg;
                        stageB[i] = gb;
                    }
                }

                // Wygładzanie przestrzenne sąsiednich diod (WallDistanceBlend)
                if (spatialBlend > 0.005f && len >= 3)
                {
                    var tmpR = new float[len];
                    var tmpG = new float[len];
                    var tmpB = new float[len];
                    float centerW = 1.0f - 2.0f * spatialBlend;
                    for (int i = 0; i < len; i++)
                    {
                        int p = Math.Max(0, i - 1);
                        int n = Math.Min(len - 1, i + 1);
                        tmpR[i] = stageR[i] * centerW + (stageR[p] + stageR[n]) * spatialBlend;
                        tmpG[i] = stageG[i] * centerW + (stageG[p] + stageG[n]) * spatialBlend;
                        tmpB[i] = stageB[i] * centerW + (stageB[p] + stageB[n]) * spatialBlend;
                    }
                    stageR = tmpR;
                    stageG = tmpG;
                    stageB = tmpB;
                }

                // Wygładzanie czasowe (EMA lub Liniowe) + Attack/Decay
                if (!temporalSmoothState.TryGetValue(kv.Key, out var st) || st.R.Length != len)
                {
                    st = (new float[len], new float[len], new float[len]);
                    Array.Copy(stageR, st.R, len);
                    Array.Copy(stageG, st.G, len);
                    Array.Copy(stageB, st.B, len);
                    temporalSmoothState[kv.Key] = st;
                }
                else
                {
                    for (int i = 0; i < len; i++)
                    {
                        float curLum = 0.299f * st.R[i] + 0.587f * st.G[i] + 0.114f * st.B[i];
                        float tgtLum = 0.299f * stageR[i] + 0.587f * stageG[i] + 0.114f * stageB[i];
                        float rate = tgtLum >= curLum ? alphaUp : alphaDown;

                        if (useLinear && !bypass)
                        {
                            float maxStep = rate * 255f;
                            st.R[i] += Math.Clamp(stageR[i] - st.R[i], -maxStep, maxStep);
                            st.G[i] += Math.Clamp(stageG[i] - st.G[i], -maxStep, maxStep);
                            st.B[i] += Math.Clamp(stageB[i] - st.B[i], -maxStep, maxStep);
                        }
                        else
                        {
                            st.R[i] += (stageR[i] - st.R[i]) * rate;
                            st.G[i] += (stageG[i] - st.G[i]) * rate;
                            st.B[i] += (stageB[i] - st.B[i]) * rate;
                        }
                    }
                }

                // Etap 2: Jasność profilu -> Gamma -> 6-osiowe HSV -> LUT kanałów -> Macierz 3x3 -> Ściana -> Min jasność -> Master/Noc
                float effBrightness = bypass ? 1.0f : profileBrightness;
                for (int i = 0; i < len; i++)
                {
                    float fr = Math.Clamp(st.R[i] * effBrightness, 0f, 255f);
                    float fg = Math.Clamp(st.G[i] * effBrightness, 0f, 255f);
                    float fb = Math.Clamp(st.B[i] * effBrightness, 0f, 255f);

                    fr = gammaLut[(byte)Math.Clamp(MathF.Round(fr), 0f, 255f)];
                    fg = gammaLut[(byte)Math.Clamp(MathF.Round(fg), 0f, 255f)];
                    fb = gammaLut[(byte)Math.Clamp(MathF.Round(fb), 0f, 255f)];

                    sixAxisCalibrator.Apply(ref fr, ref fg, ref fb);

                    fr = channelLutR[(byte)Math.Clamp(MathF.Round(fr), 0f, 255f)];
                    fg = channelLutG[(byte)Math.Clamp(MathF.Round(fg), 0f, 255f)];
                    fb = channelLutB[(byte)Math.Clamp(MathF.Round(fb), 0f, 255f)];

                    if (hasCustomMatrix)
                    {
                        float mr = Math.Clamp(fr * cmRR + fg * cmRG + fb * cmRB, 0f, 255f);
                        float mg = Math.Clamp(fr * cmGR + fg * cmGG + fb * cmGB, 0f, 255f);
                        float mb = Math.Clamp(fr * cmBR + fg * cmBG + fb * cmBB, 0f, 255f);
                        fr = mr;
                        fg = mg;
                        fb = mb;
                    }

                    if (!bypass && wallCompEnabled)
                    {
                        fr = Math.Clamp(fr * wallCompR, 0f, 255f);
                        fg = Math.Clamp(fg * wallCompG, 0f, 255f);
                        fb = Math.Clamp(fb * wallCompB, 0f, 255f);
                    }

                    if (!bypass && minBrightnessFloor > 0f)
                    {
                        float peak = MathF.Max(fr, MathF.Max(fg, fb));
                        if (peak > 0f && peak < minBrightnessFloor)
                        {
                            float scale = minBrightnessFloor / peak;
                            fr = Math.Clamp(fr * scale, 0f, 255f);
                            fg = Math.Clamp(fg * scale, 0f, 255f);
                            fb = Math.Clamp(fb * scale, 0f, 255f);
                        }
                    }

                    fr = Math.Clamp(fr * nightMulR, 0f, 255f);
                    fg = Math.Clamp(fg * nightMulG, 0f, 255f);
                    fb = Math.Clamp(fb * nightMulB, 0f, 255f);

                    buf[i] = new RgbColor(
                        (byte)Math.Clamp(MathF.Round(fr), 0f, 255f),
                        (byte)Math.Clamp(MathF.Round(fg), 0f, 255f),
                        (byte)Math.Clamp(MathF.Round(fb), 0f, 255f));
                }
            }
        }

        private void StopInternal()
        {
            try
            {
                loopCts?.Cancel();
            }
            catch { }
            loopCts?.Dispose();
            loopCts = null;
            loopTask = null;

            foreach (WgcCaptureEngine eng in monitorCaptures.Values)
            {
                try { eng.Dispose(); } catch { }
            }
            monitorCaptures.Clear();
            monitorGrids.Clear();
        }

        public void Dispose()
        {
            lock (stateLock)
            {
                if (disposed) return;
                disposed = true;
                StopInternal();
                ddpManager.Dispose();
            }
        }
    }
}
