using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Effects;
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
                captureMaxFps = s.CaptureMaxFps,
                gpuDownscaleQuality = s.EnableGpuDownscaling ? (int)s.GpuDownscaleQuality : 0,
                samplingDepth = s.SamplingDepth,
                pixelSkipStep = s.PixelSkipStep,
                saturationBoost = s.DefaultProfile.SaturationBoost,
                gammaValue = s.DefaultProfile.GammaValue,
                colorTemperatureKelvin = s.DefaultProfile.ColorTemperatureKelvin,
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
                motionAttackSpeed = s.MotionAttackSpeed,
                motionDecaySpeed = s.MotionDecaySpeed,
                colorSensitivity = s.ColorSensitivity,
                minimumBrightnessFloor = s.MinimumBrightnessFloor,
                wallColorHex = string.IsNullOrWhiteSpace(s.WallColorHex) ? "#FFFFFF" : s.WallColorHex,
                wallColorStrength = s.WallColorStrength,
                wallDistanceBlend = s.WallDistanceBlend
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
                macroBass = (int)Math.Round(bassFocus)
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
        if (root.TryGetProperty("pixelSkipStep", out JsonElement ps))
        {
            s.PixelSkipStep = Math.Clamp(ReadInt(ps), 1, 16);
            geometryChanged = true;
        }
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
