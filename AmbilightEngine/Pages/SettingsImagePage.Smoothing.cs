using System;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AmbilightEngine.Pages;

// Część klasy SettingsImagePage: wybór algorytmu wygładzania (EMA / liniowy) oraz zachowanie
// diod przy czarnym obrazie (wygaszenie / delikatna łuna). Ustawienia trafiają do silnika
// przez SaveImageSettings -> SettingsApplyService.SaveAndApplyImage (ApplyLiveSettings).
public sealed partial class SettingsImagePage
{
    // Wczytuje wartości do kontrolek; wywoływane w SettingsImagePage_Loaded, gdy isInitializing
    // jest true, więc zdarzenia kontrolek nie zapisują ustawień z powrotem.
    private void LoadSmoothingAndBlackSettings()
    {
        if (settings is null)
        {
            return;
        }

        SmoothingAlgorithmComboBox.SelectedIndex = settings.SmoothingAlgorithm == SmoothingAlgorithm.Linear ? 1 : 0;
        BlackBehaviorComboBox.SelectedIndex = settings.BlackBehavior == BlackBehavior.Glow ? 1 : 0;

        Color glowColor = Color.FromArgb(
            255,
            settings.BlackGlowColorR,
            settings.BlackGlowColorG,
            settings.BlackGlowColorB);

        BlackGlowColorPicker.Color = glowColor;
        BlackGlowColorSwatchButton.Background = new SolidColorBrush(glowColor);

        int brightness = Math.Clamp(settings.BlackGlowBrightnessPercent, 1, 30);
        BlackGlowBrightnessSlider.Value = brightness;
        BlackGlowBrightnessValueText.Text = brightness.ToString();

        UpdateBlackGlowPanelState(settings.BlackBehavior == BlackBehavior.Glow);

        LowFpsWatchdogToggle.IsOn = settings.EnableLowFpsWatchdog;
        LowFpsWatchdogActionComboBox.SelectedIndex = settings.LowFpsWatchdogAction == LowFpsWatchdogAction.FadeOut ? 1 : 0;
        int watchdogThreshold = Math.Clamp(settings.LowFpsWatchdogThresholdMs, 500, 10000);
        LowFpsWatchdogThresholdSlider.Value = watchdogThreshold;
        LowFpsWatchdogThresholdValueText.Text = $"{watchdogThreshold} ms";
        UpdateWatchdogPanelState(settings.EnableLowFpsWatchdog);

        HdrModeComboBox.SelectedIndex = settings.HdrToneMappingMode switch
        {
            HdrToneMappingMode.Off => 1,
            HdrToneMappingMode.ForceHdr => 2,
            _ => 0
        };
        HdrAlgorithmComboBox.SelectedIndex = settings.HdrToneMappingAlgorithm == HdrToneMappingAlgorithm.Reinhard ? 1 : 0;
        double exposure = Math.Clamp(settings.HdrExposure, 0.5, 2.5);
        HdrExposureSlider.Value = exposure;
        HdrExposureValueText.Text = exposure.ToString("0.00");
        UpdateHdrPanelState(settings.HdrToneMappingMode != HdrToneMappingMode.Off);

        GpuDownscaleQuality effectiveQuality = settings.EnableGpuDownscaling
            ? settings.GpuDownscaleQuality
            : GpuDownscaleQuality.Off;

        GpuDownscaleQualityComboBox.SelectedIndex = effectiveQuality switch
        {
            GpuDownscaleQuality.High960x540 => 1,
            GpuDownscaleQuality.Balanced640x360 => 2,
            GpuDownscaleQuality.UltraLight320x180 => 3,
            _ => 0
        };

        CaptureMaxFpsComboBox.SelectedIndex = settings.CaptureMaxFps switch
        {
            30 => 0,
            60 => 1,
            90 => 2,
            120 => 3,
            _ => 4
        };

        if (mainWindow is not null)
        {
            CaptureDiagnosticsText.Text = $"Potok przechwytywania: {mainWindow.EngineHost.CaptureDiagnosticsSummary}";
        }

        int wallBlendPct = (int)Math.Round(Math.Clamp(settings.WallDistanceBlend, 0.0, 1.0) * 100.0);
        WallDistanceBlendSlider.Value = wallBlendPct;
        WallDistanceBlendValueText.Text = $"{wallBlendPct}%";

        double ema = Math.Clamp(settings.SmoothingFactor, 0.0, 0.95);
        SmoothingFactorSlider.Value = ema;
        SmoothingFactorValueText.Text = ema.ToString("0.00");

        int speedMs = Math.Clamp(settings.DefaultProfile?.SmoothingSpeedMs ?? 120, 0, 500);
        SmoothingSpeedMsSlider.Value = speedMs;
        SmoothingSpeedMsValueText.Text = $"{speedMs} ms";
    }

    private void SmoothingFactorSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        double val = Math.Round(e.NewValue, 2);
        SmoothingFactorValueText.Text = val.ToString("0.00");
        if (isInitializing || settings is null) return;
        settings.SmoothingFactor = (float)Math.Clamp(val, 0.0, 0.95);
        SaveImageSettings();
    }

    private void SmoothingSpeedMsSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        int val = (int)Math.Round(e.NewValue);
        SmoothingSpeedMsValueText.Text = $"{val} ms";
        if (isInitializing || settings is null) return;
        settings.DefaultProfile ??= new Core.Models.AppProfile();
        settings.DefaultProfile.SmoothingSpeedMs = Math.Clamp(val, 0, 500);
        SaveImageSettings();
    }

    private void WallDistanceBlendSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        int pct = (int)Math.Round(e.NewValue);
        WallDistanceBlendValueText.Text = $"{pct}%";

        if (isInitializing || settings is null)
        {
            return;
        }

        settings.WallDistanceBlend = pct / 100.0;
        SaveImageSettings();
    }

    private void GpuDownscaleQualityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || settings is null)
        {
            return;
        }

        GpuDownscaleQuality quality = GpuDownscaleQualityComboBox.SelectedIndex switch
        {
            1 => GpuDownscaleQuality.High960x540,
            2 => GpuDownscaleQuality.Balanced640x360,
            3 => GpuDownscaleQuality.UltraLight320x180,
            _ => GpuDownscaleQuality.Off
        };

        settings.GpuDownscaleQuality = quality;
        settings.EnableGpuDownscaling = quality != GpuDownscaleQuality.Off;
        SaveImageSettings();

        if (mainWindow is not null)
        {
            CaptureDiagnosticsText.Text = $"Potok przechwytywania: {mainWindow.EngineHost.CaptureDiagnosticsSummary}";
            mainWindow.RefreshSidebarWledInfo();
        }
    }

    private void CaptureMaxFpsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || settings is null)
        {
            return;
        }

        settings.CaptureMaxFps = CaptureMaxFpsComboBox.SelectedIndex switch
        {
            0 => 30,
            1 => 60,
            2 => 90,
            3 => 120,
            _ => 0
        };

        SaveImageSettings();

        if (mainWindow is not null)
        {
            CaptureDiagnosticsText.Text = $"Potok przechwytywania: {mainWindow.EngineHost.CaptureDiagnosticsSummary}";
            mainWindow.RefreshSidebarWledInfo();
        }
    }

    private void UpdateHdrPanelState(bool enabled)
    {
        HdrOptionsPanel.Opacity = enabled ? 1.0 : 0.45;
        HdrOptionsPanel.IsHitTestVisible = enabled;
    }

    private void HdrModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || settings is null)
        {
            return;
        }

        settings.HdrToneMappingMode = HdrModeComboBox.SelectedIndex switch
        {
            1 => HdrToneMappingMode.Off,
            2 => HdrToneMappingMode.ForceHdr,
            _ => HdrToneMappingMode.Auto
        };
        UpdateHdrPanelState(settings.HdrToneMappingMode != HdrToneMappingMode.Off);
        SaveImageSettings();
    }

    private void HdrAlgorithmComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || settings is null)
        {
            return;
        }

        settings.HdrToneMappingAlgorithm = HdrAlgorithmComboBox.SelectedIndex == 1
            ? HdrToneMappingAlgorithm.Reinhard
            : HdrToneMappingAlgorithm.Aces;
        SaveImageSettings();
    }

    private void HdrExposureSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        double exposure = Math.Round(e.NewValue, 2);
        HdrExposureValueText.Text = exposure.ToString("0.00");

        if (isInitializing || settings is null)
        {
            return;
        }

        settings.HdrExposure = exposure;
        SaveImageSettings();
    }

    private void UpdateWatchdogPanelState(bool enabled)
    {
        LowFpsWatchdogPanel.Opacity = enabled ? 1.0 : 0.45;
        LowFpsWatchdogPanel.IsHitTestVisible = enabled;
    }

    private void LowFpsWatchdogToggle_Toggled(object sender, RoutedEventArgs e)
    {
        bool enabled = LowFpsWatchdogToggle.IsOn;
        UpdateWatchdogPanelState(enabled);

        if (isInitializing || settings is null)
        {
            return;
        }

        settings.EnableLowFpsWatchdog = enabled;
        SaveImageSettings();
    }

    private void LowFpsWatchdogActionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || settings is null)
        {
            return;
        }

        settings.LowFpsWatchdogAction = LowFpsWatchdogActionComboBox.SelectedIndex == 1
            ? LowFpsWatchdogAction.FadeOut
            : LowFpsWatchdogAction.Freeze;
        SaveImageSettings();
    }

    private void LowFpsWatchdogThresholdSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        int threshold = (int)Math.Round(e.NewValue);
        LowFpsWatchdogThresholdValueText.Text = $"{threshold} ms";

        if (isInitializing || settings is null)
        {
            return;
        }

        settings.LowFpsWatchdogThresholdMs = threshold;
        SaveImageSettings();
    }

    // Opcje łuny są aktywne tylko po wybraniu trybu "łuna" (reszta przygaszona i nieklikalna).
    private void UpdateBlackGlowPanelState(bool glowEnabled)
    {
        BlackGlowPanel.Opacity = glowEnabled ? 1.0 : 0.45;
        BlackGlowPanel.IsHitTestVisible = glowEnabled;
    }

    private void SmoothingAlgorithmComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || settings is null)
        {
            return;
        }

        settings.SmoothingAlgorithm = SmoothingAlgorithmComboBox.SelectedIndex == 1
            ? SmoothingAlgorithm.Linear
            : SmoothingAlgorithm.Ema;

        SaveImageSettings();
    }

    private void BlackBehaviorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || settings is null)
        {
            return;
        }

        bool glow = BlackBehaviorComboBox.SelectedIndex == 1;

        settings.BlackBehavior = glow ? BlackBehavior.Glow : BlackBehavior.TurnOff;
        UpdateBlackGlowPanelState(glow);

        SaveImageSettings();
    }

    private void BlackGlowColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        BlackGlowColorSwatchButton.Background = new SolidColorBrush(args.NewColor);

        if (isInitializing || settings is null)
        {
            return;
        }

        settings.BlackGlowColorR = args.NewColor.R;
        settings.BlackGlowColorG = args.NewColor.G;
        settings.BlackGlowColorB = args.NewColor.B;

        SaveImageSettings();
    }

    private void BlackGlowBrightnessSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        int brightness = (int)Math.Round(e.NewValue);
        BlackGlowBrightnessValueText.Text = brightness.ToString();

        if (isInitializing || settings is null)
        {
            return;
        }

        settings.BlackGlowBrightnessPercent = brightness;

        SaveImageSettings();
    }
}
