using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Effects;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using AmbilightEngine.Core.Web;
using Microsoft.UI.Dispatching;
using WinRT.Interop;

namespace AmbilightEngine.Services;

/// <summary>
/// Most łączący serwer WebControlServer z MainWindow, AppEngineHost i AmbilightSettings.
/// </summary>
public sealed class WebControlBridge : IAsyncDisposable, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly MainWindow mainWindow;
    private readonly DispatcherQueue dispatcherQueue;
    private WebControlServer? server;
    private List<string>? cachedWledEffects;
    private List<WledPresetInfo>? cachedWledPresets;
    private List<WledDiscoveredDevice>? cachedMdnsDevices;

    public bool IsRunning => server?.IsRunning ?? false;

    public WebControlBridge(MainWindow mainWindow)
    {
        this.mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
        dispatcherQueue = DispatcherQueue.GetForCurrentThread();
    }

    public void Start()
    {
        AmbilightSettings s = mainWindow.Settings;
        if (!s.WebControlEnabled) return;

        server = new WebControlServer(
            s.WebControlPort,
            s.WebControlAllowLan,
            GetStateJsonAsync,
            GetLiveJsonAsync,
            HandleActionAsync);
        server.Start();
    }

    public async Task StopAsync()
    {
        if (server is not null)
        {
            await server.StopAsync().ConfigureAwait(false);
            server = null;
        }
    }

    private Task<string> GetLiveJsonAsync(CancellationToken ct)
    {
        return RunOnUiAsync(() =>
        {
            RgbColor[] leds = mainWindow.EngineHost.GetLatestLedColorsSnapshot();
            var ledHex = new string[leds.Length];
            for (int i = 0; i < leds.Length; i++)
            {
                ledHex[i] = $"#{leds[i].R:X2}{leds[i].G:X2}{leds[i].B:X2}";
            }

            var payload = new
            {
                isRunning = mainWindow.EngineHost.IsRunning,
                isBlackout = mainWindow.EngineHost.IsBlackoutActive,
                fps = Math.Round(mainWindow.EngineHost.SendFps > 0 ? mainWindow.EngineHost.SendFps : mainWindow.EngineHost.CaptureFps, 1),
                leds = ledHex
            };
            return JsonSerializer.Serialize(payload, JsonOptions);
        });
    }

    private async Task<string> GetStateJsonAsync(CancellationToken ct)
    {
        if (cachedWledEffects is null || cachedWledEffects.Count == 0)
        {
            try
            {
                cachedWledEffects = await mainWindow.EngineHost.GetAvailableWledEffectsAsync().ConfigureAwait(false);
            }
            catch
            {
                cachedWledEffects = new List<string>();
            }
        }

        if (cachedWledPresets is null)
        {
            try
            {
                string ip = mainWindow.Settings.EspIpAddress;
                cachedWledPresets = string.IsNullOrWhiteSpace(ip)
                    ? new List<WledPresetInfo>()
                    : await new WledPresetService().GetPresetsAsync(ip).ConfigureAwait(false);
            }
            catch
            {
                cachedWledPresets = new List<WledPresetInfo>();
            }
        }

        return await RunOnUiAsync(() => BuildStateJson()).ConfigureAwait(false);
    }

    private string BuildStateJson()
    {
        AmbilightSettings s = mainWindow.Settings;
        RgbColor[] leds = mainWindow.EngineHost.GetLatestLedColorsSnapshot();
        var ledHex = new string[leds.Length];
        for (int i = 0; i < leds.Length; i++)
        {
            ledHex[i] = $"#{leds[i].R:X2}{leds[i].G:X2}{leds[i].B:X2}";
        }

        List<MonitorDescriptor> monitors = MonitorCaptureHelper.GetAllMonitors();
        AudioReactiveSettings a = s.AudioReactiveSettings ?? new AudioReactiveSettings();
        (double reaction, double punch, double bassFocus) = AudioStudioHelpers.ExtractMacroSliders(a);

        var payload = new
        {
            isRunning = mainWindow.EngineHost.IsRunning,
            isBlackout = mainWindow.EngineHost.IsBlackoutActive,
            fps = Math.Round(mainWindow.EngineHost.SendFps > 0 ? mainWindow.EngineHost.SendFps : mainWindow.EngineHost.CaptureFps, 1),
            activeMode = s.ActiveDisplayMode.ToString(),
            masterBrightness = s.MasterBrightnessPercent,
            staticColorHex = $"#{s.StaticColorR:X2}{s.StaticColorG:X2}{s.StaticColorB:X2}",
            wledEffectId = s.LastWledEffectId,
            wledEffects = cachedWledEffects ?? new List<string>(),
            wledPresets = (cachedWledPresets ?? new List<WledPresetInfo>())
                .Select(p => new { id = p.PresetId, name = p.DisplayLabel }).ToList(),
            wledDevices = (cachedMdnsDevices ?? new List<WledDiscoveredDevice>())
                .Select(d => new { name = d.DisplayTitle, ip = d.IpAddress }).ToList(),
            wledParams = new
            {
                speed = s.LastWledSpeed,
                intensity = s.LastWledIntensity,
                brightness = s.LastWledBrightness,
                activePresetId = s.ActiveWledPresetId
            },
            diyPresets = s.CustomEffectPresets.Select(p => p.Name).ToList(),
            scenes = s.Scenes.Select(sc => new { id = sc.SceneId, name = sc.Name }).ToList(),
            monitors = monitors.Select(m => new { id = m.DeviceName, label = m.DisplayLabel }).ToList(),
            leds = ledHex,
            image = new
            {
                selectedMonitorDeviceId = s.SelectedMonitorDeviceId,
                hdrToneMappingMode = (int)s.HdrToneMappingMode,
                hdrToneMappingAlgorithm = (int)s.HdrToneMappingAlgorithm,
                hdrExposure = s.HdrExposure,
                enableBlackBarDetection = s.EnableBlackBarDetection,
                blackBarThreshold = s.BlackBarThreshold,
                blackBarMinRatio = s.BlackBarMinRatio,
                captureMaxFps = s.CaptureMaxFps,
                gpuDownscaleQuality = s.EnableGpuDownscaling ? (int)s.GpuDownscaleQuality : 0,
                samplingDepth = s.SamplingDepth,
                edgeFeatherPixels = s.EdgeFeatherPixels,
                pixelSkipStep = s.PixelSkipStep,
                saturationBoost = s.DefaultProfile.SaturationBoost,
                gammaValue = s.DefaultProfile.GammaValue,
                colorTemperatureKelvin = s.DefaultProfile.ColorTemperatureKelvin,
                channelGainR = s.ChannelGainR,
                channelGainG = s.ChannelGainG,
                channelGainB = s.ChannelGainB,
                zonePeakWeight = s.ZonePeakWeight,
                shadowBoostStrength = s.ShadowBoostStrength,
                blackCutoffThreshold = s.DefaultProfile.BlackCutoffThreshold,
                noiseFloor = s.NoiseFloor,
                smoothingAlgorithm = (int)s.SmoothingAlgorithm,
                blackBehavior = (int)s.BlackBehavior,
                blackGlowHex = $"#{s.BlackGlowColorR:X2}{s.BlackGlowColorG:X2}{s.BlackGlowColorB:X2}",
                blackGlowBrightnessPercent = s.BlackGlowBrightnessPercent,
                smoothingSpeedMs = s.DefaultProfile.SmoothingSpeedMs,
                smoothingFactor = s.SmoothingFactor,
                phaseSmoothingStrength = s.PhaseSmoothingStrength,
                motionAttackSpeed = s.MotionAttackSpeed,
                motionDecaySpeed = s.MotionDecaySpeed,
                colorSensitivity = s.ColorSensitivity,
                minimumBrightnessFloor = s.MinimumBrightnessFloor,
                wallColorEnabled = !string.IsNullOrWhiteSpace(s.WallColorHex),
                wallColorHex = string.IsNullOrWhiteSpace(s.WallColorHex) ? "#FFFFFF" : s.WallColorHex,
                wallColorStrength = s.WallColorStrength,
                wallDistanceBlend = s.WallDistanceBlend,
                enableLowFpsWatchdog = s.EnableLowFpsWatchdog,
                lowFpsWatchdogAction = (int)s.LowFpsWatchdogAction,
                lowFpsWatchdogThresholdMs = s.LowFpsWatchdogThresholdMs
            },
            night = new
            {
                enabled = s.EnableNightSchedule,
                startHour = s.NightScheduleStartHour,
                endHour = s.NightScheduleEndHour,
                brightness = s.NightModeBrightnessPercent
            },
            audio = new
            {
                mode = (int)s.AudioReactiveMode,
                direction = (int)a.Direction,
                offset = a.StripOffsetPercent,
                macroReaction = (int)Math.Round(reaction),
                macroPunch = (int)Math.Round(punch),
                macroBass = (int)Math.Round(bassFocus),
                sensitivity = a.Sensitivity,
                decay = a.Decay,
                beatThreshold = a.BeatThreshold,
                bassGain = a.BassGain,
                midGain = a.MidGain,
                trebleGain = a.TrebleGain
            },
            wled = new
            {
                ip = s.EspIpAddress,
                shutdownBehavior = (int)s.ShutdownWledBehavior,
                shutdownPresetId = s.ShutdownWledPresetId,
                shutdownEffectId = s.ShutdownWledEffectId,
                idleMode = (int)s.IdleMode,
                idleTimeoutMinutes = s.IdleTimeoutMinutes
            },
            mqtt = new
            {
                enabled = s.MqttEnabled,
                host = s.MqttHost,
                port = s.MqttPort,
                username = s.MqttUsername,
                topicPrefix = s.MqttTopicPrefix,
                discoveryEnabled = s.MqttDiscoveryEnabled,
                discoveryPrefix = s.MqttDiscoveryPrefix,
                isConnected = mainWindow.MqttService?.IsConnected ?? false
            },
            general = new
            {
                startWithWindows = s.StartWithWindows,
                startMinimizedToTray = s.StartMinimizedToTray,
                closeToTray = s.CloseToTray,
                osdEnabled = s.OsdEnabled,
                autoStartAmbilight = s.AutoStartAmbilight
            },
            audioScenarios = AudioStudioHelpers.GetBuiltInScenarios()
                .Select(sc => new { id = sc.Id, title = sc.Title })
                .ToList()
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private async Task<string> HandleActionAsync(string body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return await RunOnUiAsync(BuildStateJson).ConfigureAwait(false);
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        string type = root.TryGetProperty("type", out JsonElement tProp) ? (tProp.GetString() ?? string.Empty) : string.Empty;

        await RunOnUiTaskAsync(async () =>
        {
            AmbilightSettings s = mainWindow.Settings;
            AppEngineHost host = mainWindow.EngineHost;
            IntPtr hwnd = WindowNative.GetWindowHandle(mainWindow);

            switch (type)
            {
                case "togglePower":
                    if (host.IsRunning)
                    {
                        host.StopCapture();
                    }
                    else
                    {
                        await host.StartCaptureAsync(hwnd);
                    }
                    break;

                case "toggleBlackout":
                    await host.ToggleBlackoutAsync();
                    break;

                case "setBrightness":
                    if (root.TryGetProperty("value", out JsonElement brProp))
                    {
                        int val = Math.Clamp(brProp.GetInt32(), 0, 100);
                        await host.SetMasterBrightnessPercentAsync(val);
                    }
                    break;

                case "setMode":
                    if (root.TryGetProperty("mode", out JsonElement modeProp) &&
                        Enum.TryParse<DisplayMode>(modeProp.GetString(), out DisplayMode dm))
                    {
                        if (!host.IsRunning) await host.StartCaptureAsync(hwnd);
                        switch (dm)
                        {
                            case DisplayMode.VideoSync:
                                await host.ApplyVideoSyncWithTransitionAsync();
                                break;
                            case DisplayMode.StaticColor:
                                await host.ApplyStaticColorWithTransitionAsync(s.StaticColorR, s.StaticColorG, s.StaticColorB);
                                break;
                            case DisplayMode.AudioReactive:
                                await host.ApplyAudioReactiveModeAsync(s.AudioReactiveMode, s.AudioReactiveSettings);
                                break;
                            case DisplayMode.CustomEffects:
                                await host.ApplyCustomEffectsModeAsync();
                                break;
                            case DisplayMode.WledEffects:
                                await host.ActivateWledEffectAsync(
                                    fxId: s.LastWledEffectId,
                                    speed: s.LastWledSpeed,
                                    intensity: s.LastWledIntensity,
                                    paletteId: s.LastWledPaletteId,
                                    primaryColor: (s.LastWledPrimaryColorR, s.LastWledPrimaryColorG, s.LastWledPrimaryColorB),
                                    secondaryColor: (s.LastWledSecondaryColorR, s.LastWledSecondaryColorG, s.LastWledSecondaryColorB),
                                    brightness: s.LastWledBrightness);
                                break;
                        }
                    }
                    break;

                case "applyScene":
                    if (root.TryGetProperty("id", out JsonElement scIdProp))
                    {
                        string? scId = scIdProp.GetString();
                        SceneProfile? scene = s.Scenes.FirstOrDefault(x => x.SceneId == scId);
                        if (scene is not null)
                        {
                            await host.ApplySceneAsync(scene);
                        }
                    }
                    break;

                case "applyImagePreset":
                    if (root.TryGetProperty("preset", out JsonElement presetProp))
                    {
                        string? p = presetProp.GetString();
                        if (p == "game")
                        {
                            s.SmoothingFactor = 0.14f;
                            s.MotionAttackSpeed = 0.90;
                            s.MotionDecaySpeed = 0.60;
                            s.EnableBlackBarDetection = false;
                            host.SetBlackBarDetectionEnabled(false);
                        }
                        else if (p == "movie")
                        {
                            s.SmoothingFactor = 0.45f;
                            s.MotionAttackSpeed = 0.45;
                            s.MotionDecaySpeed = 0.25;
                            s.EnableBlackBarDetection = true;
                            host.SetBlackBarDetectionEnabled(true);
                        }
                        host.ApplyLiveSettings();
                    }
                    break;

                case "setImageSettings":
                    await ApplyImageSettingsPatchAsync(root, s, host, hwnd);
                    break;

                case "setNightSchedule":
                    if (root.TryGetProperty("enabled", out JsonElement ne)) s.EnableNightSchedule = ne.GetBoolean();
                    if (root.TryGetProperty("startHour", out JsonElement ns)) s.NightScheduleStartHour = Math.Clamp(ns.GetInt32(), 0, 23);
                    if (root.TryGetProperty("endHour", out JsonElement nee)) s.NightScheduleEndHour = Math.Clamp(nee.GetInt32(), 0, 23);
                    if (root.TryGetProperty("brightness", out JsonElement nb)) s.NightModeBrightnessPercent = Math.Clamp(nb.GetInt32(), 5, 100);
                    host.ApplyLiveSettings();
                    break;

                case "setAudioMode":
                    if (root.TryGetProperty("mode", out JsonElement am))
                    {
                        s.AudioReactiveMode = (AudioReactiveMode)Math.Clamp(am.GetInt32(), 0, 20);
                        await ApplyOrUpdateAudioAsync(host, s, hwnd);
                    }
                    break;

                case "setAudioDirection":
                    if (root.TryGetProperty("direction", out JsonElement ad))
                    {
                        s.AudioReactiveSettings.Direction = (AudioEffectDirection)Math.Clamp(ad.GetInt32(), 0, 3);
                        await ApplyOrUpdateAudioAsync(host, s, hwnd);
                    }
                    break;

                case "setAudioOffset":
                    if (root.TryGetProperty("offset", out JsonElement ao))
                    {
                        s.AudioReactiveSettings.StripOffsetPercent = Math.Clamp(ao.GetInt32(), 0, 100);
                        await ApplyOrUpdateAudioAsync(host, s, hwnd);
                    }
                    break;

                case "applyAudioScenario":
                    if (root.TryGetProperty("id", out JsonElement asc))
                    {
                        AudioScenarioProfile? prof = AudioStudioHelpers.GetBuiltInScenarios()
                            .FirstOrDefault(x => x.Id == asc.GetString());
                        if (prof is not null)
                        {
                            s.AudioReactiveMode = prof.Mode;
                            prof.ApplyPreset(s.AudioReactiveSettings);
                            await ApplyOrUpdateAudioAsync(host, s, hwnd);
                        }
                    }
                    break;

                case "applyAudioPalette":
                    if (root.TryGetProperty("palette", out JsonElement ap) && ap.GetString() is { } palTag)
                    {
                        AudioStudioHelpers.ApplyColorPalette(s.AudioReactiveSettings, palTag);
                        await ApplyOrUpdateAudioAsync(host, s, hwnd);
                    }
                    break;

                case "setAudioMacro":
                    {
                        double r = root.TryGetProperty("reaction", out JsonElement mr) ? mr.GetDouble() : 50;
                        double p = root.TryGetProperty("punch", out JsonElement mp) ? mp.GetDouble() : 50;
                        double b = root.TryGetProperty("bassFocus", out JsonElement mb) ? mb.GetDouble() : 50;
                        AudioStudioHelpers.ApplyMacroSliders(s.AudioReactiveSettings, r, p, b);
                        await ApplyOrUpdateAudioAsync(host, s, hwnd);
                    }
                    break;

                case "setStaticColor":
                    if (root.TryGetProperty("hex", out JsonElement hexProp) && TryParseHex(hexProp.GetString(), out byte sr, out byte sg, out byte sb))
                    {
                        s.StaticColorR = sr;
                        s.StaticColorG = sg;
                        s.StaticColorB = sb;
                        if (!host.IsRunning) await host.StartCaptureAsync(hwnd);
                        await host.ApplyStaticColorWithTransitionAsync(sr, sg, sb);
                    }
                    break;

                case "setWhiteKelvin":
                    if (root.TryGetProperty("kelvin", out JsonElement kp))
                    {
                        int k = Math.Clamp(kp.GetInt32(), 2000, 10000);
                        s.LastWhitePresetKelvin = k;
                        (byte wr, byte wg, byte wb) = KelvinToRgb(k);
                        s.StaticColorR = wr;
                        s.StaticColorG = wg;
                        s.StaticColorB = wb;
                        if (!host.IsRunning) await host.StartCaptureAsync(hwnd);
                        await host.ApplyStaticColorWithTransitionAsync(wr, wg, wb);
                    }
                    break;

                case "setCustomEffect":
                    if (root.TryGetProperty("builtin", out JsonElement cb))
                    {
                        s.UseDiyStudioEffect = false;
                        s.CustomEffect = (CustomAmbientEffect)Math.Clamp(cb.GetInt32(), 0, 3);
                        if (!host.IsRunning) await host.StartCaptureAsync(hwnd);
                        await host.ApplyCustomEffectsModeAsync();
                    }
                    break;

                case "setDiyPreset":
                    if (root.TryGetProperty("name", out JsonElement dp))
                    {
                        string? name = dp.GetString();
                        CustomEffectPreset? found = s.CustomEffectPresets.FirstOrDefault(x => x.Name == name);
                        if (found is not null)
                        {
                            if (found.IsDiyStudioPreset && found.DiyConfig is not null)
                            {
                                s.UseDiyStudioEffect = true;
                                s.ActiveDiyEffectConfig = found.DiyConfig;
                            }
                            else
                            {
                                s.UseDiyStudioEffect = false;
                                s.CustomEffect = found.Effect;
                            }
                            if (!host.IsRunning) await host.StartCaptureAsync(hwnd);
                            await host.ApplyCustomEffectsModeAsync();
                        }
                    }
                    break;

                case "setWledEffect":
                    if (root.TryGetProperty("effectId", out JsonElement we))
                    {
                        int effId = Math.Max(0, we.GetInt32());
                        s.LastWledEffectId = effId;
                        await host.ActivateWledEffectAsync(
                            fxId: effId,
                            speed: s.LastWledSpeed,
                            intensity: s.LastWledIntensity,
                            paletteId: s.LastWledPaletteId,
                            primaryColor: (s.LastWledPrimaryColorR, s.LastWledPrimaryColorG, s.LastWledPrimaryColorB),
                            secondaryColor: (s.LastWledSecondaryColorR, s.LastWledSecondaryColorG, s.LastWledSecondaryColorB),
                            brightness: s.LastWledBrightness);
                    }
                    break;

                case "setWledParams":
                    if (root.TryGetProperty("speed", out JsonElement wsp)) s.LastWledSpeed = Math.Clamp(ReadInt(wsp), 0, 255);
                    if (root.TryGetProperty("intensity", out JsonElement win)) s.LastWledIntensity = Math.Clamp(ReadInt(win), 0, 255);
                    if (root.TryGetProperty("brightness", out JsonElement wbr)) s.LastWledBrightness = Math.Clamp(ReadInt(wbr), 1, 255);
                    await host.ActivateWledEffectAsync(
                        fxId: s.LastWledEffectId,
                        speed: s.LastWledSpeed,
                        intensity: s.LastWledIntensity,
                        paletteId: s.LastWledPaletteId,
                        primaryColor: (s.LastWledPrimaryColorR, s.LastWledPrimaryColorG, s.LastWledPrimaryColorB),
                        secondaryColor: (s.LastWledSecondaryColorR, s.LastWledSecondaryColorG, s.LastWledSecondaryColorB),
                        brightness: s.LastWledBrightness);
                    break;

                case "setWledPreset":
                    if (root.TryGetProperty("presetId", out JsonElement wpr))
                    {
                        int presetId = Math.Max(1, ReadInt(wpr));
                        s.ActiveWledPresetId = presetId;
                        await host.ActivateWledPresetAsync(presetId);
                    }
                    break;

                case "setAudioParams":
                    if (root.TryGetProperty("sensitivity", out JsonElement asens)) s.AudioReactiveSettings.Sensitivity = (float)Math.Clamp(asens.GetDouble(), 0.2, 4.0);
                    if (root.TryGetProperty("decay", out JsonElement adec)) s.AudioReactiveSettings.Decay = (float)Math.Clamp(adec.GetDouble(), 0.5, 0.99);
                    if (root.TryGetProperty("beatThreshold", out JsonElement abeat)) s.AudioReactiveSettings.BeatThreshold = (float)Math.Clamp(abeat.GetDouble(), 0.05, 0.8);
                    if (root.TryGetProperty("bassGain", out JsonElement abass)) s.AudioReactiveSettings.BassGain = (float)Math.Clamp(abass.GetDouble(), 0.2, 3.0);
                    if (root.TryGetProperty("midGain", out JsonElement amid)) s.AudioReactiveSettings.MidGain = (float)Math.Clamp(amid.GetDouble(), 0.2, 3.0);
                    if (root.TryGetProperty("trebleGain", out JsonElement atreb)) s.AudioReactiveSettings.TrebleGain = (float)Math.Clamp(atreb.GetDouble(), 0.2, 3.0);
                    await ApplyOrUpdateAudioAsync(host, s, hwnd);
                    break;

                case "resetImageDefaults":
                    s.DefaultProfile.BrightnessPercent = 100;
                    s.DefaultProfile.SaturationBoost = 1.0;
                    s.DefaultProfile.ColorTemperatureKelvin = 6500;
                    s.DefaultProfile.BlackCutoffThreshold = 8;
                    s.DefaultProfile.GammaValue = 2.2;
                    s.EdgeFeatherPixels = 2;
                    s.ChannelGainR = 1.0;
                    s.ChannelGainG = 1.0;
                    s.ChannelGainB = 1.0;
                    s.PhaseSmoothingStrength = 0.25;
                    s.WallColorHex = null;
                    s.WallColorStrength = 0f;
                    s.WallDistanceBlend = 0.0;
                    s.EnableLowFpsWatchdog = true;
                    s.LowFpsWatchdogAction = 0;
                    s.LowFpsWatchdogThresholdMs = 2000;
                    host.ApplyLiveSettings();
                    host.ApplyGeometrySettings();
                    host.ApplyLiveColorCalibration();
                    break;

                case "saveDefaultProfile":
                    s.DefaultProfile ??= new AppProfile();
                    s.DefaultProfile.DisplayName = "Domyślny";
                    s.DefaultProfile.IsBuiltInDefault = true;
                    s.DefaultProfile.ActionType = ProfileActionType.ImageDsp;
                    s.DefaultProfile.BrightnessPercent = Math.Clamp(s.MasterBrightnessPercent, 5, 100);
                    host.ApplyLiveSettings();
                    break;

                case "saveScene":
                    {
                        string sceneName = root.TryGetProperty("name", out JsonElement sn) ? (sn.GetString() ?? string.Empty).Trim() : string.Empty;
                        string? sceneId = root.TryGetProperty("id", out JsonElement sid) ? sid.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(sceneName))
                        {
                            SceneProfile? existing = !string.IsNullOrWhiteSpace(sceneId)
                                ? s.Scenes.FirstOrDefault(x => x.SceneId == sceneId)
                                : s.Scenes.FirstOrDefault(x => string.Equals(x.Name, sceneName, StringComparison.OrdinalIgnoreCase));
                            SceneProfile target = existing ?? new SceneProfile { Name = sceneName };
                            target.Name = sceneName;
                            target.Mode = s.ActiveDisplayMode;
                            target.MasterBrightnessPercent = s.MasterBrightnessPercent;
                            target.StaticColorR = s.StaticColorR;
                            target.StaticColorG = s.StaticColorG;
                            target.StaticColorB = s.StaticColorB;
                            target.AudioReactiveMode = s.AudioReactiveMode;
                            target.WledEffectId = s.LastWledEffectId;
                            target.WledPaletteId = s.LastWledPaletteId;
                            target.WledSpeed = s.LastWledSpeed;
                            target.WledIntensity = s.LastWledIntensity;
                            target.WledBrightness = s.LastWledBrightness;
                            if (existing is null) s.Scenes.Add(target);
                        }
                    }
                    break;

                case "deleteScene":
                    if (root.TryGetProperty("id", out JsonElement delSid))
                    {
                        string? idToRemove = delSid.GetString();
                        SceneProfile? toRemove = s.Scenes.FirstOrDefault(x => x.SceneId == idToRemove);
                        if (toRemove is not null && s.Scenes.Count > 1)
                        {
                            s.Scenes.Remove(toRemove);
                        }
                    }
                    break;

                case "setWledSettings":
                    if (root.TryGetProperty("ip", out JsonElement wip))
                    {
                        string nextIp = (wip.GetString() ?? string.Empty).Trim();
                        if (!string.IsNullOrWhiteSpace(nextIp))
                        {
                            s.EspIpAddress = nextIp;
                            cachedWledEffects = null;
                            cachedWledPresets = null;
                        }
                    }
                    if (root.TryGetProperty("shutdownBehavior", out JsonElement shBeh)) s.ShutdownWledBehavior = (ShutdownWledBehavior)Math.Clamp(ReadInt(shBeh), 0, 3);
                    if (root.TryGetProperty("shutdownPresetId", out JsonElement shPr)) s.ShutdownWledPresetId = Math.Max(1, ReadInt(shPr));
                    if (root.TryGetProperty("shutdownEffectId", out JsonElement shEff)) s.ShutdownWledEffectId = Math.Max(0, ReadInt(shEff));
                    if (root.TryGetProperty("idleMode", out JsonElement im)) s.IdleMode = (AmbientLightMode)Math.Clamp(ReadInt(im), 0, 10);
                    if (root.TryGetProperty("idleTimeoutMinutes", out JsonElement it)) s.IdleTimeoutMinutes = Math.Clamp(ReadInt(it), 1, 180);
                    host.ApplyLiveSettings();
                    break;

                case "scanWledMdns":
                    try
                    {
                        using var discovery = new WledMdnsDiscoveryService();
                        IReadOnlyList<WledDiscoveredDevice> found = await discovery.DiscoverAsync(TimeSpan.FromSeconds(2.5), cancellationToken: ct);
                        cachedMdnsDevices = found.ToList();
                    }
                    catch
                    {
                        cachedMdnsDevices = new List<WledDiscoveredDevice>();
                    }
                    break;

                case "refreshWledLists":
                    cachedWledEffects = null;
                    cachedWledPresets = null;
                    break;

                case "setMqttSettings":
                    if (root.TryGetProperty("enabled", out JsonElement mqe)) s.MqttEnabled = mqe.GetBoolean();
                    if (root.TryGetProperty("host", out JsonElement mqh)) s.MqttHost = (mqh.GetString() ?? "127.0.0.1").Trim();
                    if (root.TryGetProperty("port", out JsonElement mqp)) s.MqttPort = Math.Clamp(ReadInt(mqp), 1, 65535);
                    if (root.TryGetProperty("username", out JsonElement mqu)) s.MqttUsername = (mqu.GetString() ?? string.Empty).Trim();
                    if (root.TryGetProperty("password", out JsonElement mqpw) && !string.IsNullOrEmpty(mqpw.GetString())) s.MqttPassword = mqpw.GetString()!;
                    if (root.TryGetProperty("topicPrefix", out JsonElement mqt)) s.MqttTopicPrefix = (mqt.GetString() ?? "ambilight").Trim();
                    if (root.TryGetProperty("discoveryEnabled", out JsonElement mqde)) s.MqttDiscoveryEnabled = mqde.GetBoolean();
                    if (root.TryGetProperty("discoveryPrefix", out JsonElement mqdp)) s.MqttDiscoveryPrefix = (mqdp.GetString() ?? "homeassistant").Trim();
                    mainWindow.SettingsService.Save(s);
                    await mainWindow.ReloadMqttServiceAsync();
                    break;

                case "setGeneralSettings":
                    if (root.TryGetProperty("startWithWindows", out JsonElement gsw)) s.StartWithWindows = gsw.GetBoolean();
                    if (root.TryGetProperty("startMinimizedToTray", out JsonElement gsm)) s.StartMinimizedToTray = gsm.GetBoolean();
                    if (root.TryGetProperty("closeToTray", out JsonElement gct)) s.CloseToTray = gct.GetBoolean();
                    if (root.TryGetProperty("osdEnabled", out JsonElement gop)) s.OsdEnabled = gop.GetBoolean();
                    if (root.TryGetProperty("autoStartAmbilight", out JsonElement gas)) s.AutoStartAmbilight = gas.GetBoolean();
                    break;
            }

            mainWindow.SettingsService.Save(s);
        }).ConfigureAwait(false);

        return await RunOnUiAsync(BuildStateJson).ConfigureAwait(false);
    }

    private static async Task ApplyOrUpdateAudioAsync(AppEngineHost host, AmbilightSettings s, IntPtr hwnd)
    {
        if (!host.IsRunning) await host.StartCaptureAsync(hwnd);
        if (host.IsAudioReactiveModeActive)
        {
            host.UpdateAudioReactiveParameters(s.AudioReactiveMode, s.AudioReactiveSettings);
        }
        else
        {
            await host.ApplyAudioReactiveModeAsync(s.AudioReactiveMode, s.AudioReactiveSettings);
        }
    }

    private static int ReadInt(JsonElement el)
        => el.ValueKind == JsonValueKind.Number ? (int)Math.Round(el.GetDouble()) : 0;

    private static async Task ApplyImageSettingsPatchAsync(JsonElement root, AmbilightSettings s, AppEngineHost host, IntPtr hwnd)
    {
        bool geometryChanged = false;
        bool colorCalibChanged = false;
        bool monitorChanged = false;

        if (root.TryGetProperty("selectedMonitorDeviceId", out JsonElement mon))
        {
            string nextMon = mon.GetString() ?? string.Empty;
            if (!string.Equals(s.SelectedMonitorDeviceId, nextMon, StringComparison.Ordinal))
            {
                s.SelectedMonitorDeviceId = nextMon;
                monitorChanged = true;
            }
        }
        if (root.TryGetProperty("hdrToneMappingMode", out JsonElement hm))
            s.HdrToneMappingMode = (HdrToneMappingMode)Math.Clamp(ReadInt(hm), 0, 2);
        if (root.TryGetProperty("hdrToneMappingAlgorithm", out JsonElement ha))
            s.HdrToneMappingAlgorithm = (HdrToneMappingAlgorithm)Math.Clamp(ReadInt(ha), 0, 1);
        if (root.TryGetProperty("hdrExposure", out JsonElement he))
            s.HdrExposure = Math.Clamp(he.GetDouble(), 0.2, 4.0);
        if (root.TryGetProperty("enableBlackBarDetection", out JsonElement bb))
        {
            s.EnableBlackBarDetection = bb.GetBoolean();
            host.SetBlackBarDetectionEnabled(s.EnableBlackBarDetection);
        }
        if (root.TryGetProperty("blackBarThreshold", out JsonElement bbt))
        {
            s.BlackBarThreshold = (byte)Math.Clamp(ReadInt(bbt), 5, 60);
            host.SetBlackBarDetectionParameters(s.BlackBarThreshold, s.BlackBarMinRatio);
        }
        if (root.TryGetProperty("blackBarMinRatio", out JsonElement bbr))
        {
            s.BlackBarMinRatio = Math.Clamp(bbr.GetDouble(), 0.5, 0.99);
            host.SetBlackBarDetectionParameters(s.BlackBarThreshold, s.BlackBarMinRatio);
        }
        if (root.TryGetProperty("captureMaxFps", out JsonElement fps))
            s.CaptureMaxFps = Math.Clamp(ReadInt(fps), 0, 240);
        if (root.TryGetProperty("gpuDownscaleQuality", out JsonElement gq))
        {
            int q = Math.Clamp(ReadInt(gq), 0, 3);
            s.EnableGpuDownscaling = q > 0;
            s.GpuDownscaleQuality = (GpuDownscaleQuality)q;
        }
        if (root.TryGetProperty("saturationBoost", out JsonElement sat))
            s.DefaultProfile.SaturationBoost = Math.Clamp(sat.GetDouble(), 0.2, 2.5);
        if (root.TryGetProperty("gammaValue", out JsonElement gam))
            s.DefaultProfile.GammaValue = Math.Clamp(gam.GetDouble(), 1.0, 3.5);
        if (root.TryGetProperty("colorTemperatureKelvin", out JsonElement ctk))
            s.DefaultProfile.ColorTemperatureKelvin = Math.Clamp(ReadInt(ctk), 2500, 10000);
        if (root.TryGetProperty("zonePeakWeight", out JsonElement zpw))
            s.ZonePeakWeight = Math.Clamp(zpw.GetDouble(), 0.0, 1.0);
        if (root.TryGetProperty("shadowBoostStrength", out JsonElement sbs))
            s.ShadowBoostStrength = Math.Clamp(sbs.GetDouble(), 1.0, 4.0);
        if (root.TryGetProperty("blackCutoffThreshold", out JsonElement bct))
            s.DefaultProfile.BlackCutoffThreshold = Math.Clamp(ReadInt(bct), 0, 50);
        if (root.TryGetProperty("noiseFloor", out JsonElement nf))
            s.NoiseFloor = (byte)Math.Clamp(ReadInt(nf), 0, 40);
        if (root.TryGetProperty("smoothingAlgorithm", out JsonElement sa))
            s.SmoothingAlgorithm = (SmoothingAlgorithm)Math.Clamp(ReadInt(sa), 0, 1);
        if (root.TryGetProperty("blackBehavior", out JsonElement bh))
            s.BlackBehavior = (BlackBehavior)Math.Clamp(ReadInt(bh), 0, 1);
        if (root.TryGetProperty("blackGlowHex", out JsonElement bgHex) && TryParseHex(bgHex.GetString(), out byte br, out byte bg, out byte bbCol))
        {
            s.BlackGlowColorR = br;
            s.BlackGlowColorG = bg;
            s.BlackGlowColorB = bbCol;
        }
        if (root.TryGetProperty("blackGlowBrightnessPercent", out JsonElement bgb))
            s.BlackGlowBrightnessPercent = Math.Clamp(ReadInt(bgb), 1, 30);
        if (root.TryGetProperty("smoothingSpeedMs", out JsonElement ssm))
            s.DefaultProfile.SmoothingSpeedMs = Math.Clamp(ReadInt(ssm), 0, 500);
        if (root.TryGetProperty("samplingDepth", out JsonElement sd))
        {
            s.SamplingDepth = Math.Clamp(ReadInt(sd), 16, 300);
            geometryChanged = true;
        }
        if (root.TryGetProperty("edgeFeatherPixels", out JsonElement efp))
        {
            s.EdgeFeatherPixels = Math.Clamp(ReadInt(efp), 0, 40);
            geometryChanged = true;
        }
        if (root.TryGetProperty("pixelSkipStep", out JsonElement ps))
        {
            s.PixelSkipStep = Math.Clamp(ReadInt(ps), 1, 16);
            geometryChanged = true;
        }
        if (root.TryGetProperty("channelGainR", out JsonElement cgr))
            s.ChannelGainR = Math.Clamp(cgr.GetDouble(), 0.2, 2.0);
        if (root.TryGetProperty("channelGainG", out JsonElement cgg))
            s.ChannelGainG = Math.Clamp(cgg.GetDouble(), 0.2, 2.0);
        if (root.TryGetProperty("channelGainB", out JsonElement cgb))
            s.ChannelGainB = Math.Clamp(cgb.GetDouble(), 0.2, 2.0);
        if (root.TryGetProperty("phaseSmoothingStrength", out JsonElement pss))
            s.PhaseSmoothingStrength = Math.Clamp(pss.GetDouble(), 0.0, 1.0);
        if (root.TryGetProperty("enableLowFpsWatchdog", out JsonElement lfw))
            s.EnableLowFpsWatchdog = lfw.GetBoolean();
        if (root.TryGetProperty("lowFpsWatchdogAction", out JsonElement lfwa))
            s.LowFpsWatchdogAction = (LowFpsWatchdogAction)Math.Clamp(ReadInt(lfwa), 0, 1);
        if (root.TryGetProperty("lowFpsWatchdogThresholdMs", out JsonElement lfwt))
            s.LowFpsWatchdogThresholdMs = Math.Clamp(ReadInt(lfwt), 500, 10000);
        if (root.TryGetProperty("smoothingFactor", out JsonElement sf))
            s.SmoothingFactor = (float)Math.Clamp(sf.GetDouble(), 0.0, 0.98);
        if (root.TryGetProperty("motionAttackSpeed", out JsonElement ma))
            s.MotionAttackSpeed = Math.Clamp(ma.GetDouble(), 0.05, 1.0);
        if (root.TryGetProperty("motionDecaySpeed", out JsonElement md))
            s.MotionDecaySpeed = Math.Clamp(md.GetDouble(), 0.05, 1.0);
        if (root.TryGetProperty("colorSensitivity", out JsonElement cs))
            s.ColorSensitivity = Math.Clamp(cs.GetDouble(), 0.2, 3.0);
        if (root.TryGetProperty("minimumBrightnessFloor", out JsonElement mf))
            s.MinimumBrightnessFloor = (byte)Math.Clamp(ReadInt(mf), 0, 100);
        if (root.TryGetProperty("wallColorEnabled", out JsonElement wce))
        {
            if (!wce.GetBoolean())
            {
                s.WallColorHex = null;
                s.WallColorStrength = 0f;
            }
            else if (string.IsNullOrWhiteSpace(s.WallColorHex))
            {
                s.WallColorHex = "#FFFFFF";
            }
            colorCalibChanged = true;
        }
        if (root.TryGetProperty("wallColorHex", out JsonElement wc))
        {
            s.WallColorHex = wc.GetString();
            colorCalibChanged = true;
        }
        if (root.TryGetProperty("wallColorStrength", out JsonElement ws))
        {
            s.WallColorStrength = (float)Math.Clamp(ws.GetDouble(), 0.0, 1.0);
            colorCalibChanged = true;
        }
        if (root.TryGetProperty("wallDistanceBlend", out JsonElement wd))
            s.WallDistanceBlend = Math.Clamp(wd.GetDouble(), 0.0, 1.0);

        host.ApplyLiveSettings();
        if (geometryChanged) host.ApplyGeometrySettings();
        if (colorCalibChanged) host.ApplyLiveColorCalibration();
        if (host.IsRunning)
        {
            host.ActivateDefaultProfile("WebUI");
        }
        if (monitorChanged && host.IsRunning)
        {
            host.StopCapture();
            await host.StartCaptureAsync(hwnd);
        }
    }

    private static bool TryParseHex(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 255;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6) return false;
        return byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out r)
            && byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out g)
            && byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out b);
    }

    private static (byte R, byte G, byte B) KelvinToRgb(int kelvin)
    {
        double temp = Math.Clamp(kelvin, 1000, 12000) / 100.0;
        double r = temp <= 66 ? 255 : 329.698727446 * Math.Pow(temp - 60, -0.1332047592);
        double g = temp <= 66 ? 99.4708025861 * Math.Log(temp) - 161.1195681661 : 288.1221695283 * Math.Pow(temp - 60, -0.0755148492);
        double b = temp >= 66 ? 255 : (temp <= 19 ? 0 : 138.5177312231 * Math.Log(temp - 10) - 305.0447927307);
        return ((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255));
    }

    private Task<T> RunOnUiAsync<T>(Func<T> func)
    {
        if (dispatcherQueue.HasThreadAccess) return Task.FromResult(func());
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcherQueue.TryEnqueue(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    private Task RunOnUiTaskAsync(Func<Task> func)
    {
        if (dispatcherQueue.HasThreadAccess) return func();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await func();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public void Dispose() => _ = StopAsync();

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
