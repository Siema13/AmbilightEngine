using System;
using System.Collections.Generic;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Pages
{
    public sealed partial class SettingsEnginePage : Page
    {
        private MainWindow? mainWindow;
        private AmbilightSettings? settings;
        private bool isInitializing = true;
        private bool cardLayoutAttached;
        private List<MonitorInfoItem> loadedMonitors = new();

        public SettingsEnginePage()
        {
            InitializeComponent();
            Loaded += (_, _) => AttachCardLayout();
            Loaded += SettingsEnginePage_Loaded;
        }

        private void AttachCardLayout()
        {
            if (cardLayoutAttached) return;

            MainWindow? window = (Application.Current as App)?.MainAppWindow;
            if (window is null) return;

            cardLayoutAttached = true;

            AmbilightEngine.Helpers.CardLayoutBinder.AttachWithSpans(
                CardHost,
                "SettingsEngine",
                window,
                (nameof(PrzechwytywanieSilnikaCard), PrzechwytywanieSilnikaCard, 2),
                (nameof(HdrCard), HdrCard, 1),
                (nameof(WatchdogCard), WatchdogCard, 1));
        }

        private void SettingsEnginePage_Loaded(object sender, RoutedEventArgs e)
        {
            mainWindow = (Application.Current as App)?.MainAppWindow;
            if (mainWindow is null) return;

            settings = mainWindow.Settings;
            isInitializing = true;
            try
            {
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

                CaptureDiagnosticsText.Text = $"Potok przechwytywania: {mainWindow.EngineHost.CaptureDiagnosticsSummary}";

                AutoMonitorCheckBox.IsChecked = settings.AutoStartWithDefaultMonitor;
                RefreshMonitorsList();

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

                LowFpsWatchdogToggle.IsOn = settings.EnableLowFpsWatchdog;
                LowFpsWatchdogActionComboBox.SelectedIndex = settings.LowFpsWatchdogAction == LowFpsWatchdogAction.FadeOut ? 1 : 0;
                int watchdogThreshold = Math.Clamp(settings.LowFpsWatchdogThresholdMs, 500, 10000);
                LowFpsWatchdogThresholdSlider.Value = watchdogThreshold;
                LowFpsWatchdogThresholdValueText.Text = $"{watchdogThreshold} ms";
                UpdateWatchdogPanelState(settings.EnableLowFpsWatchdog);
            }
            finally
            {
                isInitializing = false;
            }
        }

        private void SaveAndApplyEngineSettings()
        {
            if (mainWindow is null || settings is null) return;
            mainWindow.SettingsApplyService.SaveAndApplyImage(settings);
        }

        private void GpuDownscaleQualityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing || settings is null) return;

            GpuDownscaleQuality quality = GpuDownscaleQualityComboBox.SelectedIndex switch
            {
                1 => GpuDownscaleQuality.High960x540,
                2 => GpuDownscaleQuality.Balanced640x360,
                3 => GpuDownscaleQuality.UltraLight320x180,
                _ => GpuDownscaleQuality.Off
            };

            settings.GpuDownscaleQuality = quality;
            settings.EnableGpuDownscaling = quality != GpuDownscaleQuality.Off;
            SaveAndApplyEngineSettings();

            if (mainWindow is not null)
            {
                CaptureDiagnosticsText.Text = $"Potok przechwytywania: {mainWindow.EngineHost.CaptureDiagnosticsSummary}";
                mainWindow.RefreshSidebarWledInfo();
            }
        }

        private void CaptureMaxFpsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing || settings is null) return;

            settings.CaptureMaxFps = CaptureMaxFpsComboBox.SelectedIndex switch
            {
                0 => 30,
                1 => 60,
                2 => 90,
                3 => 120,
                _ => 0
            };

            SaveAndApplyEngineSettings();

            if (mainWindow is not null)
            {
                CaptureDiagnosticsText.Text = $"Potok przechwytywania: {mainWindow.EngineHost.CaptureDiagnosticsSummary}";
                mainWindow.RefreshSidebarWledInfo();
            }
        }

        private void AutoMonitorCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (isInitializing || mainWindow is null || settings is null) return;
            settings.AutoStartWithDefaultMonitor = true;
            mainWindow.SettingsService.Save(settings);
        }

        private void AutoMonitorCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (isInitializing || mainWindow is null || settings is null) return;
            settings.AutoStartWithDefaultMonitor = false;
            mainWindow.SettingsService.Save(settings);
        }

        private void RefreshMonitorsList()
        {
            if (mainWindow is null) return;

            bool prevLoading = isInitializing;
            isInitializing = true;
            try
            {
                loadedMonitors = MonitorEnumerationHelper.EnumerateMonitors();
                MonitorComboBox.Items.Clear();

                int savedIndex = -1;
                for (int i = 0; i < loadedMonitors.Count; i++)
                {
                    MonitorInfoItem monitor = loadedMonitors[i];
                    MonitorComboBox.Items.Add(monitor.DisplayName);
                    if (string.Equals(monitor.DeviceId, mainWindow.Settings.SelectedMonitorDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        savedIndex = i;
                    }
                }

                if (savedIndex >= 0)
                {
                    MonitorComboBox.SelectedIndex = savedIndex;
                }
                else if (loadedMonitors.Count > 0)
                {
                    MonitorComboBox.SelectedIndex = 0;
                }
            }
            finally
            {
                isInitializing = prevLoading;
            }
        }

        private void MonitorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing || mainWindow is null || settings is null) return;
            if (MonitorComboBox.SelectedIndex < 0 || MonitorComboBox.SelectedIndex >= loadedMonitors.Count) return;

            settings.SelectedMonitorDeviceId = loadedMonitors[MonitorComboBox.SelectedIndex].DeviceId;
            mainWindow.SettingsService.Save(settings);
        }

        private void RefreshMonitorsButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshMonitorsList();
        }

        private void UpdateHdrPanelState(bool enabled)
        {
            HdrOptionsPanel.Opacity = enabled ? 1.0 : 0.45;
            HdrOptionsPanel.IsHitTestVisible = enabled;
        }

        private void HdrModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing || settings is null) return;

            settings.HdrToneMappingMode = HdrModeComboBox.SelectedIndex switch
            {
                1 => HdrToneMappingMode.Off,
                2 => HdrToneMappingMode.ForceHdr,
                _ => HdrToneMappingMode.Auto
            };
            UpdateHdrPanelState(settings.HdrToneMappingMode != HdrToneMappingMode.Off);
            SaveAndApplyEngineSettings();
        }

        private void HdrAlgorithmComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing || settings is null) return;

            settings.HdrToneMappingAlgorithm = HdrAlgorithmComboBox.SelectedIndex == 1
                ? HdrToneMappingAlgorithm.Reinhard
                : HdrToneMappingAlgorithm.Aces;
            SaveAndApplyEngineSettings();
        }

        private void HdrExposureSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            double exposure = Math.Round(e.NewValue, 2);
            HdrExposureValueText.Text = exposure.ToString("0.00");

            if (isInitializing || settings is null) return;

            settings.HdrExposure = exposure;
            SaveAndApplyEngineSettings();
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

            if (isInitializing || settings is null) return;

            settings.EnableLowFpsWatchdog = enabled;
            SaveAndApplyEngineSettings();
        }

        private void LowFpsWatchdogActionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isInitializing || settings is null) return;

            settings.LowFpsWatchdogAction = LowFpsWatchdogActionComboBox.SelectedIndex == 1
                ? LowFpsWatchdogAction.FadeOut
                : LowFpsWatchdogAction.Freeze;
            SaveAndApplyEngineSettings();
        }

        private void LowFpsWatchdogThresholdSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            int threshold = (int)Math.Round(e.NewValue);
            LowFpsWatchdogThresholdValueText.Text = $"{threshold} ms";

            if (isInitializing || settings is null) return;

            settings.LowFpsWatchdogThresholdMs = threshold;
            SaveAndApplyEngineSettings();
        }
    }
}
