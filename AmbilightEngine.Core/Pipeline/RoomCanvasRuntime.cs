using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Capture;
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
        private CancellationTokenSource? loopCts;
        private Task? loopTask;
        private volatile bool isPausedForAmbient;
        private bool disposed;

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
                // VideoSync — mapowanie 2D z wielu monitorów + wygładzanie czasowe (EMA / Phase / Attack-Decay)
                // i przestrzenne (WallDistanceBlend), żeby dodatkowe taśmy nie migotały na każdy piksel.
                frames = RoomColorMapper.MapVideoSyncFrames(
                    cfg,
                    points,
                    monitorGrids,
                    saturationBoost: settings.DefaultProfile?.SaturationBoost ?? 1.0,
                    masterBrightnessPercent: settings.MasterBrightnessPercent);

                ApplyRoomSmoothing(frames);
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

        private void ApplyRoomSmoothing(Dictionary<string, RgbColor[]> frames)
        {
            float baseSmooth = Math.Clamp(settings.SmoothingFactor, 0f, 0.96f);
            float phaseSmooth = (float)Math.Clamp(settings.PhaseSmoothingStrength, 0.0, 0.95);
            float combinedHold = Math.Clamp(1.0f - (1.0f - baseSmooth) * (1.0f - phaseSmooth * 0.85f), 0f, 0.97f);
            float attackBase = (float)Math.Clamp(settings.MotionAttackSpeed, 0.05, 1.0);
            float decayBase = (float)Math.Clamp(settings.MotionDecaySpeed, 0.05, 1.0);
            float alphaUp = Math.Clamp((1.0f - combinedHold) * attackBase, 0.03f, 1.0f);
            float alphaDown = Math.Clamp((1.0f - combinedHold) * decayBase, 0.03f, 1.0f);
            float spatialBlend = (float)Math.Clamp(settings.WallDistanceBlend, 0.0, 1.0) * 0.30f;

            foreach (var kv in frames)
            {
                RgbColor[] buf = kv.Value;
                int len = buf.Length;
                if (len == 0) continue;

                // 1. Wygładzanie przestrzenne sąsiednich diod (gdy włączony WallDistanceBlend)
                if (spatialBlend > 0.01f && len >= 3)
                {
                    var tmp = new RgbColor[len];
                    for (int i = 0; i < len; i++)
                    {
                        RgbColor prev = buf[Math.Max(0, i - 1)];
                        RgbColor cur = buf[i];
                        RgbColor next = buf[Math.Min(len - 1, i + 1)];
                        float centerW = 1.0f - 2.0f * spatialBlend;
                        tmp[i] = new RgbColor(
                            (byte)Math.Clamp((int)MathF.Round(cur.R * centerW + (prev.R + next.R) * spatialBlend), 0, 255),
                            (byte)Math.Clamp((int)MathF.Round(cur.G * centerW + (prev.G + next.G) * spatialBlend), 0, 255),
                            (byte)Math.Clamp((int)MathF.Round(cur.B * centerW + (prev.B + next.B) * spatialBlend), 0, 255));
                    }
                    Array.Copy(tmp, buf, len);
                }

                // 2. Wygładzanie czasowe EMA + Attack/Decay
                if (!temporalSmoothState.TryGetValue(kv.Key, out var st) || st.R.Length != len)
                {
                    st = (new float[len], new float[len], new float[len]);
                    for (int i = 0; i < len; i++)
                    {
                        st.R[i] = buf[i].R;
                        st.G[i] = buf[i].G;
                        st.B[i] = buf[i].B;
                    }
                    temporalSmoothState[kv.Key] = st;
                    continue;
                }

                for (int i = 0; i < len; i++)
                {
                    float curLum = 0.299f * st.R[i] + 0.587f * st.G[i] + 0.114f * st.B[i];
                    float tgtLum = 0.299f * buf[i].R + 0.587f * buf[i].G + 0.114f * buf[i].B;
                    float a = tgtLum >= curLum ? alphaUp : alphaDown;

                    st.R[i] += (buf[i].R - st.R[i]) * a;
                    st.G[i] += (buf[i].G - st.G[i]) * a;
                    st.B[i] += (buf[i].B - st.B[i]) * a;

                    buf[i] = new RgbColor(
                        (byte)Math.Clamp((int)MathF.Round(st.R[i]), 0, 255),
                        (byte)Math.Clamp((int)MathF.Round(st.G[i]), 0, 255),
                        (byte)Math.Clamp((int)MathF.Round(st.B[i]), 0, 255));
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
