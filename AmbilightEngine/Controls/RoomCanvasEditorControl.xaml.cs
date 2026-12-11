using System;
using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.Processing;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace AmbilightEngine.Controls
{
    public sealed partial class RoomCanvasEditorControl : UserControl
    {
        private const double CanvasW = 1600.0;
        private const double CanvasH = 900.0;

        private MainWindow? mainWindow;
        private List<MonitorDescriptor> availableMonitors = new();
        private DispatcherTimer? livePreviewTimer;
        private bool isLoadingUi;

        private string? selectedControllerId;
        private string? selectedMonitorId;
        private string? selectedShapeId;

        // Stan przeciągania myszką na płótnie
        private enum DragMode { None, MoveMonitor, ResizeMonitor, MoveShape, ResizeShape, MoveVertex }
        private DragMode dragMode = DragMode.None;
        private int dragVertexIndex = -1;
        private Point dragStartCanvasPt;
        private double dragOrigX, dragOrigY, dragOrigW, dragOrigH;
        private List<(double X, double Y)>? dragOrigPoints;

        public RoomCanvasEditorControl()
        {
            InitializeComponent();
            Loaded += RoomCanvasEditorControl_Loaded;
            Unloaded += RoomCanvasEditorControl_Unloaded;
        }

        private RoomCanvasConfig Config
        {
            get
            {
                if (mainWindow is null) return new RoomCanvasConfig();
                mainWindow.Settings.RoomCanvas ??= new RoomCanvasConfig();
                return mainWindow.Settings.RoomCanvas;
            }
        }

        private void RoomCanvasEditorControl_Loaded(object sender, RoutedEventArgs e)
        {
            mainWindow = (Application.Current as App)?.MainAppWindow;
            if (mainWindow is null) return;

            availableMonitors = MonitorCaptureHelper.GetAllMonitors();

            // Jeśli mapa jest pusta, automatycznie zaimportuj obecny układ 1 monitora + 1 ESP
            if (Config.Monitors.Count == 0 && Config.Controllers.Count == 0 && Config.Shapes.Count == 0)
            {
                mainWindow.Settings.RoomCanvas = RoomLedLayoutGenerator.CreateDefaultFromLegacySettings(
                    mainWindow.Settings,
                    availableMonitors);
                mainWindow.SettingsService.Save(mainWindow.Settings);
            }

            isLoadingUi = true;
            EnableRoomCanvasToggle.IsOn = Config.Enabled;
            RefreshControllerCombo();
            PopulateAvailableMonitorsCombo();
            if (Config.Shapes.Count > 0)
            {
                selectedShapeId = Config.Shapes[0].Id;
            }
            else if (Config.Monitors.Count > 0)
            {
                selectedMonitorId = Config.Monitors[0].Id;
            }
            isLoadingUi = false;

            RefreshInspector();
            RenderCanvas();
            DispatcherQueue.TryEnqueue(FitCanvasToViewport);

            livePreviewTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            livePreviewTimer.Tick -= LivePreviewTimer_Tick;
            livePreviewTimer.Tick += LivePreviewTimer_Tick;
            livePreviewTimer.Start();
        }

        private void RoomCanvasEditorControl_Unloaded(object sender, RoutedEventArgs e)
        {
            livePreviewTimer?.Stop();
        }

        private void LivePreviewTimer_Tick(object? sender, object e)
        {
            if (dragMode == DragMode.None && mainWindow?.EngineHost.IsRunning == true && Config.Enabled)
            {
                RenderCanvas();
            }
        }

        private void SaveAndApply()
        {
            if (mainWindow is null || isLoadingUi) return;
            mainWindow.SettingsService.Save(mainWindow.Settings);
            mainWindow.EngineHost.RefreshRoomCanvasRuntime();
        }

        private void EnableRoomCanvasToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (isLoadingUi || mainWindow is null) return;
            Config.Enabled = EnableRoomCanvasToggle.IsOn;
            SaveAndApply();
            RenderCanvas();
        }

        private void CanvasScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            int pct = (int)Math.Round(CanvasScrollViewer.ZoomFactor * 100f);
            ZoomPercentText.Text = $"{pct}%";
        }

        private void ZoomInButton_Click(object sender, RoutedEventArgs e)
        {
            float next = Math.Clamp(CanvasScrollViewer.ZoomFactor + 0.15f, 0.25f, 3.0f);
            CanvasScrollViewer.ChangeView(null, null, next);
        }

        private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
        {
            float next = Math.Clamp(CanvasScrollViewer.ZoomFactor - 0.15f, 0.25f, 3.0f);
            CanvasScrollViewer.ChangeView(null, null, next);
        }

        private void ZoomResetButton_Click(object sender, RoutedEventArgs e)
        {
            FitCanvasToViewport();
        }

        private void FitCanvasToViewport()
        {
            double vw = CanvasScrollViewer.ViewportWidth;
            double vh = CanvasScrollViewer.ViewportHeight;
            if (vw > 50 && vh > 50)
            {
                float fit = (float)Math.Clamp(Math.Min(vw / CanvasW, vh / CanvasH) * 0.96, 0.25, 1.5);
                CanvasScrollViewer.ChangeView(0, 0, fit);
            }
            else
            {
                CanvasScrollViewer.ChangeView(0, 0, 0.55f);
            }
        }

        private void ImportLegacyButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null) return;
            bool wasEnabled = Config.Enabled;
            availableMonitors = MonitorCaptureHelper.GetAllMonitors();
            var imported = RoomLedLayoutGenerator.CreateDefaultFromLegacySettings(mainWindow.Settings, availableMonitors);
            imported.Enabled = wasEnabled;
            mainWindow.Settings.RoomCanvas = imported;
            selectedMonitorId = null;
            selectedShapeId = imported.Shapes.FirstOrDefault()?.Id;
            selectedControllerId = imported.Controllers.FirstOrDefault()?.Id;
            RefreshControllerCombo();
            RefreshInspector();
            SaveAndApply();
            RenderCanvas();
            CanvasStatusText.Text = "Zaimportowano obecny układ.";
        }

        // ── Dodawanie elementów na płótno ──

        private void AddMonitorButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null) return;
            availableMonitors = MonitorCaptureHelper.GetAllMonitors();
            MonitorDescriptor? nextDesc = availableMonitors.FirstOrDefault(m =>
                !Config.Monitors.Any(cm => string.Equals(cm.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase)))
                ?? availableMonitors.FirstOrDefault();

            var mon = new RoomMonitorItem
            {
                DeviceName = nextDesc?.DeviceName ?? string.Empty,
                Label = nextDesc?.DisplayLabel ?? $"Monitor {Config.Monitors.Count + 1}",
                X = Math.Clamp(0.20 + Config.Monitors.Count * 0.06, 0.05, 0.70),
                Y = 0.36,
                Width = 0.24,
                Height = 0.24,
                AspectRatioPreset = "16:9",
                IsEnabled = true
            };
            Config.Monitors.Add(mon);
            selectedShapeId = null;
            selectedMonitorId = mon.Id;
            RefreshInspector();
            SaveAndApply();
            RenderCanvas();
        }

        private void AddShapeCommon(LedShapeItem shape)
        {
            if (mainWindow is null) return;
            if (string.IsNullOrEmpty(shape.ControllerId))
            {
                shape.ControllerId = selectedControllerId ?? Config.Controllers.FirstOrDefault()?.Id ?? string.Empty;
            }
            Config.Shapes.Add(shape);
            selectedMonitorId = null;
            selectedShapeId = shape.Id;
            RefreshInspector();
            SaveAndApply();
            RenderCanvas();
        }

        private void AddRectShapeButton_Click(object sender, RoutedEventArgs e)
        {
            AddShapeCommon(new LedShapeItem
            {
                Name = $"Ramka {Config.Shapes.Count + 1}",
                ShapeType = LedShapeType.Rectangle,
                LedCount = 40,
                X = 0.25, Y = 0.22, Width = 0.42, Height = 0.42,
                DepthBlur = 0.10
            });
        }

        private void AddLineShapeButton_Click(object sender, RoutedEventArgs e)
        {
            AddShapeCommon(new LedShapeItem
            {
                Name = $"Linia {Config.Shapes.Count + 1}",
                ShapeType = LedShapeType.Line,
                LedCount = 20,
                Points = new List<CanvasPoint2D> { new(0.12, 0.25), new(0.12, 0.78) },
                DepthBlur = 0.30
            });
        }

        private void AddPolylineShapeButton_Click(object sender, RoutedEventArgs e)
        {
            AddShapeCommon(new LedShapeItem
            {
                Name = $"Łamana {Config.Shapes.Count + 1}",
                ShapeType = LedShapeType.Polyline,
                LedCount = 36,
                Points = new List<CanvasPoint2D> { new(0.15, 0.80), new(0.50, 0.85), new(0.85, 0.80) },
                DepthBlur = 0.35
            });
        }

        private void AddCircleShapeButton_Click(object sender, RoutedEventArgs e)
        {
            AddShapeCommon(new LedShapeItem
            {
                Name = $"Koło {Config.Shapes.Count + 1}",
                ShapeType = LedShapeType.Circle,
                LedCount = 24,
                X = 0.42, Y = 0.06, Width = 0.14, Height = 0.24,
                DepthBlur = 0.45
            });
        }

        private void AddPointShapeButton_Click(object sender, RoutedEventArgs e)
        {
            AddShapeCommon(new LedShapeItem
            {
                Name = $"Lampa {Config.Shapes.Count + 1}",
                ShapeType = LedShapeType.Point,
                LedCount = 1,
                X = 0.84, Y = 0.45, Width = 0.05, Height = 0.08,
                DepthBlur = 0.55
            });
        }

        // ── Kontrolery WLED ──

        private void RefreshControllerCombo()
        {
            bool prev = isLoadingUi;
            isLoadingUi = true;
            ControllerSelectComboBox.Items.Clear();
            ShapeControllerComboBox.Items.Clear();
            MonLedControllerComboBox.Items.Clear();

            foreach (WledControllerItem c in Config.Controllers)
            {
                string label = $"{c.Name} ({c.IpAddress})";
                ControllerSelectComboBox.Items.Add(new ComboBoxItem { Content = label, Tag = c.Id });
                ShapeControllerComboBox.Items.Add(new ComboBoxItem { Content = label, Tag = c.Id });
                MonLedControllerComboBox.Items.Add(new ComboBoxItem { Content = label, Tag = c.Id });
            }

            if (string.IsNullOrEmpty(selectedControllerId) || !Config.Controllers.Any(c => c.Id == selectedControllerId))
            {
                selectedControllerId = Config.Controllers.FirstOrDefault()?.Id;
            }

            SelectComboByTag(ControllerSelectComboBox, selectedControllerId);
            LoadSelectedControllerFields();
            isLoadingUi = prev;
        }

        private void LoadSelectedControllerFields()
        {
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            ControllerEditorPanel.Visibility = ctrl is not null ? Visibility.Visible : Visibility.Collapsed;
            if (ctrl is null) return;

            CtrlNameBox.Text = ctrl.Name;
            CtrlIpBox.Text = ctrl.IpAddress;
            CtrlLedCountBox.Value = Math.Max(1, ctrl.LedCount);
            SelectComboByTag(CtrlChipTypeComboBox, ((int)ctrl.ChipType).ToString());
            SelectComboByTag(CtrlProtocolComboBox, ((int)ctrl.ProtocolMode).ToString());
            SelectComboByTag(CtrlColorOrderComboBox, ((int)ctrl.ColorOrder).ToString());
            CtrlWhiteStrengthSlider.Value = Math.Clamp(ctrl.WhiteChannelStrengthPercent, 0, 100);
            CtrlWhiteStrengthValueText.Text = $"{ctrl.WhiteChannelStrengthPercent}%";
            CtrlWhiteStrengthPanel.Visibility = LedStripColorConverter.ShouldSendNativeRgbw(ctrl.ChipType, ctrl.ProtocolMode)
                ? Visibility.Visible
                : Visibility.Collapsed;
            double gamma = Math.Clamp(ctrl.GammaCorrection, 0.5, 2.2);
            CtrlGammaSlider.Value = gamma;
            CtrlGammaValueText.Text = gamma.ToString("0.00");
            CtrlEnabledToggle.IsOn = ctrl.IsEnabled;
            CtrlBrightnessSlider.Value = Math.Clamp(ctrl.BrightnessPercent, 0, 100);
            CtrlBrightnessValueText.Text = $"{ctrl.BrightnessPercent}%";
        }

        private void ControllerSelectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi) return;
            if (ControllerSelectComboBox.SelectedItem is ComboBoxItem item && item.Tag is string id)
            {
                selectedControllerId = id;
                isLoadingUi = true;
                LoadSelectedControllerFields();
                isLoadingUi = false;
            }
        }

        private void AddControllerButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null) return;
            var ctrl = new WledControllerItem
            {
                Name = $"WLED {Config.Controllers.Count + 1}",
                IpAddress = "192.168.1.40",
                LedCount = 30,
                IsEnabled = true,
                BrightnessPercent = 100
            };
            Config.Controllers.Add(ctrl);
            selectedControllerId = ctrl.Id;
            RefreshControllerCombo();
            RefreshInspector();
            SaveAndApply();
        }

        private void DeleteControllerButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || Config.Controllers.Count <= 1) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;
            Config.Controllers.Remove(ctrl);
            selectedControllerId = Config.Controllers.FirstOrDefault()?.Id;
            RefreshControllerCombo();
            RefreshInspector();
            SaveAndApply();
            RenderCanvas();
        }

        private async void ScanMdnsButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null) return;
            ScanMdnsButton.IsEnabled = false;
            MdnsStatusText.Visibility = Visibility.Visible;
            MdnsStatusText.Text = "Skanowanie sieci (mDNS _wled._tcp)...";

            try
            {
                using var svc = new WledMdnsDiscoveryService();
                IReadOnlyList<WledDiscoveredDevice> found = await svc.DiscoverAsync(TimeSpan.FromSeconds(2.5));
                int added = 0;
                foreach (WledDiscoveredDevice dev in found)
                {
                    if (string.IsNullOrWhiteSpace(dev.IpAddress)) continue;
                    bool exists = Config.Controllers.Any(c =>
                        string.Equals(c.IpAddress, dev.IpAddress, StringComparison.OrdinalIgnoreCase));
                    if (!exists)
                    {
                        Config.Controllers.Add(new WledControllerItem
                        {
                            Name = string.IsNullOrWhiteSpace(dev.DisplayTitle) ? $"WLED ({dev.IpAddress})" : dev.DisplayTitle,
                            IpAddress = dev.IpAddress,
                            LedCount = 30,
                            IsEnabled = true,
                            BrightnessPercent = 100
                        });
                        added++;
                    }
                }
                MdnsStatusText.Text = found.Count == 0
                    ? "Nie znaleziono nowych urządzeń WLED w sieci."
                    : $"Znaleziono {found.Count} WLED (dodano nowych: {added}).";
                if (added > 0)
                {
                    RefreshControllerCombo();
                    RefreshInspector();
                    SaveAndApply();
                }
            }
            catch (Exception ex)
            {
                MdnsStatusText.Text = $"Błąd mDNS: {ex.Message}";
            }
            finally
            {
                ScanMdnsButton.IsEnabled = true;
            }
        }

        private void CtrlField_Changed(object sender, TextChangedEventArgs e)
        {
            if (isLoadingUi) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;
            ctrl.Name = CtrlNameBox.Text.Trim();
            ctrl.IpAddress = CtrlIpBox.Text.Trim();
            SaveAndApply();
        }

        private void CtrlLedCountBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (isLoadingUi || double.IsNaN(args.NewValue)) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;
            ctrl.LedCount = Math.Clamp((int)Math.Round(args.NewValue), 1, 1500);
            SaveAndApply();
        }

        private void CtrlEnabledToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (isLoadingUi) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;
            ctrl.IsEnabled = CtrlEnabledToggle.IsOn;
            SaveAndApply();
            RenderCanvas();
        }

        private void CtrlBrightnessSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            int val = (int)Math.Round(e.NewValue);
            CtrlBrightnessValueText.Text = $"{val}%";
            if (isLoadingUi) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;
            ctrl.BrightnessPercent = Math.Clamp(val, 0, 100);
            SaveAndApply();
        }

        private void CtrlStripOption_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;

            if (CtrlChipTypeComboBox.SelectedItem is ComboBoxItem chipItem && chipItem.Tag is string chipTag && int.TryParse(chipTag, out int chipVal))
            {
                ctrl.ChipType = (LedChipType)chipVal;
            }
            if (CtrlProtocolComboBox.SelectedItem is ComboBoxItem protoItem && protoItem.Tag is string protoTag && int.TryParse(protoTag, out int protoVal))
            {
                ctrl.ProtocolMode = (RgbwProtocolMode)protoVal;
            }
            if (CtrlColorOrderComboBox.SelectedItem is ComboBoxItem ordItem && ordItem.Tag is string ordTag && int.TryParse(ordTag, out int ordVal))
            {
                ctrl.ColorOrder = (LedColorOrderOverride)ordVal;
            }

            CtrlWhiteStrengthPanel.Visibility = LedStripColorConverter.ShouldSendNativeRgbw(ctrl.ChipType, ctrl.ProtocolMode)
                ? Visibility.Visible
                : Visibility.Collapsed;
            SaveAndApply();
        }

        private void CtrlWhiteStrengthSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            int val = (int)Math.Round(e.NewValue);
            CtrlWhiteStrengthValueText.Text = $"{val}%";
            if (isLoadingUi) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;
            ctrl.WhiteChannelStrengthPercent = Math.Clamp(val, 0, 100);
            SaveAndApply();
        }

        private void CtrlGammaSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            double val = Math.Round(e.NewValue, 2);
            CtrlGammaValueText.Text = val.ToString("0.00");
            if (isLoadingUi) return;
            WledControllerItem? ctrl = Config.Controllers.FirstOrDefault(c => c.Id == selectedControllerId);
            if (ctrl is null) return;
            ctrl.GammaCorrection = Math.Clamp(val, 0.5, 2.2);
            SaveAndApply();
        }

        // ── Inspektor Monitora / Kształtu ──

        private void PopulateAvailableMonitorsCombo()
        {
            MonDeviceComboBox.Items.Clear();
            foreach (MonitorDescriptor m in availableMonitors)
            {
                MonDeviceComboBox.Items.Add(new ComboBoxItem { Content = m.DisplayLabel, Tag = m.DeviceName });
            }
        }

        private void RefreshInspector()
        {
            bool prev = isLoadingUi;
            isLoadingUi = true;

            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);

            MonitorInspectorCard.Visibility = mon is not null ? Visibility.Visible : Visibility.Collapsed;
            ShapeInspectorCard.Visibility = shape is not null ? Visibility.Visible : Visibility.Collapsed;

            if (mon is not null)
            {
                MonLabelBox.Text = mon.Label;
                SelectComboByTag(MonDeviceComboBox, mon.DeviceName);
                SelectComboByTag(MonAspectComboBox, mon.AspectRatioPreset);
                MonEnabledToggle.IsOn = mon.IsEnabled;

                LedShapeItem? attached = FindMonitorLedFrame(mon);
                bool hasLeds = attached is not null && attached.IsEnabled;
                MonHasLedFrameToggle.IsOn = hasLeds;
                MonLedFramePanel.Visibility = hasLeds ? Visibility.Visible : Visibility.Collapsed;
                if (attached is not null)
                {
                    SelectComboByTag(MonLedControllerComboBox, attached.ControllerId);
                    MonLedTopBox.Value = attached.TopLeds > 0 ? attached.TopLeds : Math.Max(1, attached.LedCount / 3);
                    MonLedBottomBox.Value = attached.BottomLeds > 0 ? attached.BottomLeds : Math.Max(1, attached.LedCount / 3);
                    MonLedLeftBox.Value = attached.LeftLeds > 0 ? attached.LeftLeds : Math.Max(1, attached.LedCount / 6);
                    MonLedRightBox.Value = attached.RightLeds > 0 ? attached.RightLeds : Math.Max(1, attached.LedCount / 6);
                    MonLedStartIndexBox.Value = Math.Max(0, attached.StartLedIndex);
                    SelectComboByTag(MonLedStartCornerComboBox, attached.StartCorner.ToString());
                    MonLedClockwiseCheckBox.IsChecked = attached.Clockwise;
                }
            }

            if (shape is not null)
            {
                ShapeNameBox.Text = shape.Name;
                SelectComboByTag(ShapeControllerComboBox, shape.ControllerId);
                ShapeLedCountBox.Value = Math.Max(1, shape.LedCount);
                ShapeStartIndexBox.Value = Math.Max(0, shape.StartLedIndex);

                ShapePinnedMonitorComboBox.Items.Clear();
                ShapePinnedMonitorComboBox.Items.Add(new ComboBoxItem { Content = "Auto (najbliższy monitor na mapie)", Tag = string.Empty });
                foreach (RoomMonitorItem m in Config.Monitors)
                {
                    ShapePinnedMonitorComboBox.Items.Add(new ComboBoxItem { Content = m.Label, Tag = m.Id });
                }
                SelectComboByTag(ShapePinnedMonitorComboBox, shape.PinnedMonitorId ?? string.Empty);

                int depthPct = (int)Math.Round(Math.Clamp(shape.DepthBlur, 0.0, 1.0) * 100.0);
                ShapeDepthSlider.Value = depthPct;
                ShapeDepthValueText.Text = $"{depthPct}%";

                ShapeRotationSlider.Value = shape.RotationDegrees;
                ShapeRotationValueText.Text = $"{(int)Math.Round(shape.RotationDegrees)}°";
                ShapeReverseCheckBox.IsChecked = shape.ReverseDirection;

                RectOptionsPanel.Visibility = shape.ShapeType == LedShapeType.Rectangle ? Visibility.Visible : Visibility.Collapsed;
                if (shape.ShapeType == LedShapeType.Rectangle)
                {
                    SelectComboByTag(RectStartCornerComboBox, shape.StartCorner.ToString());
                    RectClockwiseCheckBox.IsChecked = shape.Clockwise;
                }

                PolylineOptionsPanel.Visibility = shape.ShapeType == LedShapeType.Polyline ? Visibility.Visible : Visibility.Collapsed;
            }

            isLoadingUi = prev;
        }

        private void MonField_Changed(object sender, TextChangedEventArgs e)
        {
            if (isLoadingUi) return;
            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (mon is null) return;
            mon.Label = MonLabelBox.Text;
            SaveAndApply();
            RenderCanvas();
        }

        private void MonDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi) return;
            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (mon is null) return;
            if (MonDeviceComboBox.SelectedItem is ComboBoxItem item && item.Tag is string devName)
            {
                mon.DeviceName = devName;
                SaveAndApply();
                RenderCanvas();
            }
        }

        private void MonAspectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi) return;
            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (mon is null) return;
            if (MonAspectComboBox.SelectedItem is ComboBoxItem item && item.Tag is string preset)
            {
                mon.AspectRatioPreset = preset;
                ApplyAspectRatioToMonitor(mon);
                SyncAttachedLedFrames(mon);
                SaveAndApply();
                RenderCanvas();
            }
        }

        private static void ApplyAspectRatioToMonitor(RoomMonitorItem mon)
        {
            double? ratio = mon.AspectRatioPreset switch
            {
                "16:9" => 16.0 / 9.0,
                "21:9" => 21.0 / 9.0,
                "32:9" => 32.0 / 9.0,
                "16:10" => 16.0 / 10.0,
                "4:3" => 4.0 / 3.0,
                "9:16" => 9.0 / 16.0,
                _ => null
            };
            if (ratio is not null)
            {
                // Płótno ma proporcję 16:9 (CanvasW / CanvasH), więc mon.Height = mon.Width * (16/9) / ratio
                mon.Height = Math.Clamp(mon.Width * (CanvasW / CanvasH) / ratio.Value, 0.12, 0.85);
            }
        }

        private void MonEnabledToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (isLoadingUi) return;
            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (mon is null) return;
            mon.IsEnabled = MonEnabledToggle.IsOn;
            SaveAndApply();
            RenderCanvas();
        }

        private LedShapeItem? FindMonitorLedFrame(RoomMonitorItem mon)
        {
            return Config.Shapes.FirstOrDefault(s => string.Equals(s.AttachedMonitorId, mon.Id, StringComparison.Ordinal))
                ?? Config.Shapes.FirstOrDefault(s => s.ShapeType == LedShapeType.Rectangle &&
                    string.Equals(s.PinnedMonitorId, mon.Id, StringComparison.Ordinal));
        }

        private void SyncAttachedLedFrames(RoomMonitorItem mon)
        {
            foreach (LedShapeItem s in Config.Shapes)
            {
                if (string.Equals(s.AttachedMonitorId, mon.Id, StringComparison.Ordinal))
                {
                    s.X = Math.Max(0.005, mon.X - 0.008);
                    s.Y = Math.Max(0.005, mon.Y - 0.010);
                    s.Width = Math.Min(0.99 - s.X, mon.Width + 0.016);
                    s.Height = Math.Min(0.99 - s.Y, mon.Height + 0.020);
                }
            }
        }

        private void MonHasLedFrameToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (isLoadingUi || mainWindow is null) return;
            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (mon is null) return;

            bool enable = MonHasLedFrameToggle.IsOn;
            LedShapeItem? existing = FindMonitorLedFrame(mon);

            if (enable)
            {
                if (existing is null)
                {
                    int top = 30, bot = 30, left = 18, right = 18;
                    existing = new LedShapeItem
                    {
                        Name = $"LED — {mon.Label}",
                        ControllerId = selectedControllerId ?? Config.Controllers.FirstOrDefault()?.Id ?? string.Empty,
                        ShapeType = LedShapeType.Rectangle,
                        TopLeds = top,
                        BottomLeds = bot,
                        LeftLeds = left,
                        RightLeds = right,
                        LedCount = top + bot + left + right,
                        StartLedIndex = 0,
                        StartCorner = 3,
                        Clockwise = true,
                        PinnedMonitorId = mon.Id,
                        AttachedMonitorId = mon.Id,
                        DepthBlur = 0.08,
                        IsEnabled = true
                    };
                    Config.Shapes.Add(existing);
                }
                else
                {
                    existing.AttachedMonitorId = mon.Id;
                    existing.PinnedMonitorId = mon.Id;
                    existing.IsEnabled = true;
                }
                SyncAttachedLedFrames(mon);
            }
            else if (existing is not null)
            {
                existing.IsEnabled = false;
            }

            RefreshInspector();
            SaveAndApply();
            RenderCanvas();
        }

        private void MonLedFrame_Changed(object sender, RoutedEventArgs e)
        {
            if (isLoadingUi) return;
            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (mon is null) return;
            LedShapeItem? attached = FindMonitorLedFrame(mon);
            if (attached is null) return;

            attached.AttachedMonitorId = mon.Id;
            if (MonLedControllerComboBox.SelectedItem is ComboBoxItem cItem && cItem.Tag is string cid)
            {
                attached.ControllerId = cid;
            }
            if (MonLedStartCornerComboBox.SelectedItem is ComboBoxItem scItem && scItem.Tag is string scTag && int.TryParse(scTag, out int corner))
            {
                attached.StartCorner = corner;
            }
            attached.Clockwise = MonLedClockwiseCheckBox.IsChecked == true;
            SaveAndApply();
            RenderCanvas();
        }

        private void MonLedNumber_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (isLoadingUi || double.IsNaN(args.NewValue)) return;
            RoomMonitorItem? mon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (mon is null) return;
            LedShapeItem? attached = FindMonitorLedFrame(mon);
            if (attached is null) return;

            attached.AttachedMonitorId = mon.Id;
            attached.TopLeds = Math.Clamp((int)Math.Round(MonLedTopBox.Value), 0, 300);
            attached.BottomLeds = Math.Clamp((int)Math.Round(MonLedBottomBox.Value), 0, 300);
            attached.LeftLeds = Math.Clamp((int)Math.Round(MonLedLeftBox.Value), 0, 300);
            attached.RightLeds = Math.Clamp((int)Math.Round(MonLedRightBox.Value), 0, 300);
            attached.LedCount = Math.Max(1, attached.TopLeds + attached.BottomLeds + attached.LeftLeds + attached.RightLeds);
            attached.StartLedIndex = Math.Clamp((int)Math.Round(MonLedStartIndexBox.Value), 0, 1499);
            SaveAndApply();
            RenderCanvas();
        }

        private void ShapeField_Changed(object sender, TextChangedEventArgs e)
        {
            if (isLoadingUi) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            shape.Name = ShapeNameBox.Text;
            SaveAndApply();
            RenderCanvas();
        }

        private void ShapeControllerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            if (ShapeControllerComboBox.SelectedItem is ComboBoxItem item && item.Tag is string cid)
            {
                shape.ControllerId = cid;
                SaveAndApply();
                RenderCanvas();
            }
        }

        private void ShapeNumber_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (isLoadingUi || double.IsNaN(args.NewValue)) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            shape.LedCount = Math.Clamp((int)Math.Round(ShapeLedCountBox.Value), 1, 1000);
            shape.StartLedIndex = Math.Clamp((int)Math.Round(ShapeStartIndexBox.Value), 0, 1499);
            // Wyzeruj ręczne boki prostokąta, jeśli zmieniono łączną liczbę diod
            shape.TopLeds = shape.RightLeds = shape.BottomLeds = shape.LeftLeds = 0;
            SaveAndApply();
            RenderCanvas();
        }

        private void ShapePinnedMonitorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            if (ShapePinnedMonitorComboBox.SelectedItem is ComboBoxItem item && item.Tag is string mid)
            {
                shape.PinnedMonitorId = mid;
                SaveAndApply();
            }
        }

        private void ShapeDepthSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            int pct = (int)Math.Round(e.NewValue);
            ShapeDepthValueText.Text = $"{pct}%";
            if (isLoadingUi) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            shape.DepthBlur = Math.Clamp(pct / 100.0, 0.0, 1.0);
            SaveAndApply();
        }

        private void ShapeRotationSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            int deg = (int)Math.Round(e.NewValue);
            ShapeRotationValueText.Text = $"{deg}°";
            if (isLoadingUi) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            shape.RotationDegrees = deg;
            SaveAndApply();
            RenderCanvas();
        }

        private void ShapeReverse_Changed(object sender, RoutedEventArgs e)
        {
            if (isLoadingUi) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            shape.ReverseDirection = ShapeReverseCheckBox.IsChecked == true;
            SaveAndApply();
            RenderCanvas();
        }

        private void RectOptions_Changed(object sender, RoutedEventArgs e)
        {
            if (isLoadingUi) return;
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null) return;
            if (RectStartCornerComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag && int.TryParse(tag, out int corner))
            {
                shape.StartCorner = corner;
            }
            shape.Clockwise = RectClockwiseCheckBox.IsChecked == true;
            SaveAndApply();
            RenderCanvas();
        }

        private void AddPolylinePointButton_Click(object sender, RoutedEventArgs e)
        {
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null || shape.ShapeType != LedShapeType.Polyline) return;
            CanvasPoint2D last = shape.Points.LastOrDefault() ?? new CanvasPoint2D(0.5, 0.5);
            shape.Points.Add(new CanvasPoint2D(Math.Clamp(last.X + 0.08, 0.05, 0.95), Math.Clamp(last.Y - 0.05, 0.05, 0.95)));
            SaveAndApply();
            RenderCanvas();
        }

        private void RemovePolylinePointButton_Click(object sender, RoutedEventArgs e)
        {
            LedShapeItem? shape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (shape is null || shape.ShapeType != LedShapeType.Polyline || shape.Points.Count <= 2) return;
            shape.Points.RemoveAt(shape.Points.Count - 1);
            SaveAndApply();
            RenderCanvas();
        }

        private void DeleteSelectedItemButton_Click(object sender, RoutedEventArgs e)
        {
            if (selectedMonitorId is not null)
            {
                Config.Shapes.RemoveAll(s => string.Equals(s.AttachedMonitorId, selectedMonitorId, StringComparison.Ordinal));
                Config.Monitors.RemoveAll(m => m.Id == selectedMonitorId);
                selectedMonitorId = null;
            }
            else if (selectedShapeId is not null)
            {
                Config.Shapes.RemoveAll(s => s.Id == selectedShapeId);
                selectedShapeId = null;
            }
            RefreshInspector();
            SaveAndApply();
            RenderCanvas();
        }

        // ── Rysowanie płótna 2D i obsługa myszy ──

        private void RenderCanvas()
        {
            RoomCanvas.Children.Clear();

            // Siatka pomocnicza
            var gridBrush = new SolidColorBrush(Color.FromArgb(26, 148, 163, 184));
            for (int x = 44; x < CanvasW; x += 44)
            {
                RoomCanvas.Children.Add(new Line { X1 = x, Y1 = 0, X2 = x, Y2 = CanvasH, Stroke = gridBrush, StrokeThickness = 1 });
            }
            for (int y = 45; y < CanvasH; y += 45)
            {
                RoomCanvas.Children.Add(new Line { X1 = 0, Y1 = y, X2 = CanvasW, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 });
            }

            // 1. Rysuj monitory
            foreach (RoomMonitorItem mon in Config.Monitors)
            {
                bool isSel = mon.Id == selectedMonitorId;
                double mx = mon.X * CanvasW;
                double my = mon.Y * CanvasH;
                double mw = Math.Max(30, mon.Width * CanvasW);
                double mh = Math.Max(20, mon.Height * CanvasH);

                var rect = new Rectangle
                {
                    Width = mw,
                    Height = mh,
                    RadiusX = 8,
                    RadiusY = 8,
                    Fill = new SolidColorBrush(mon.IsEnabled ? Color.FromArgb(190, 22, 30, 46) : Color.FromArgb(100, 30, 30, 36)),
                    Stroke = new SolidColorBrush(isSel ? Color.FromArgb(255, 59, 130, 246) : Color.FromArgb(180, 100, 116, 139)),
                    StrokeThickness = isSel ? 2.5 : 1.5
                };
                Canvas.SetLeft(rect, mx);
                Canvas.SetTop(rect, my);
                RoomCanvas.Children.Add(rect);

                var label = new TextBlock
                {
                    Text = $"{mon.Label}\n({mon.AspectRatioPreset})",
                    Foreground = new SolidColorBrush(Color.FromArgb(220, 226, 232, 240)),
                    FontSize = 12,
                    TextAlignment = TextAlignment.Center,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(label, mx + 10);
                Canvas.SetTop(label, my + mh * 0.5 - 18);
                RoomCanvas.Children.Add(label);

                if (isSel)
                {
                    DrawResizeHandle(mx + mw, my + mh);
                }
            }

            // 2. Rysuj kształty LED i kropki diod (na żywo lub gradientem)
            IReadOnlyDictionary<string, RgbColor[]> liveColors = mainWindow?.EngineHost.GetRoomCanvasLedColorsSnapshot()
                ?? new Dictionary<string, RgbColor[]>();

            foreach (LedShapeItem shape in Config.Shapes)
            {
                if (!shape.IsEnabled) continue;
                bool isSel = shape.Id == selectedShapeId;
                List<ResolvedLedPoint> pts = RoomLedLayoutGenerator.GeneratePointsForShape(shape);

                // Obrys pomocniczy
                if (shape.ShapeType == LedShapeType.Line || shape.ShapeType == LedShapeType.Polyline)
                {
                    if (shape.Points.Count >= 2)
                    {
                        var poly = new Polyline
                        {
                            Stroke = new SolidColorBrush(isSel ? Color.FromArgb(220, 96, 165, 250) : Color.FromArgb(110, 148, 163, 184)),
                            StrokeThickness = isSel ? 2.5 : 1.5,
                            IsHitTestVisible = false
                        };
                        foreach (CanvasPoint2D p in shape.Points)
                        {
                            poly.Points.Add(new Point(p.X * CanvasW, p.Y * CanvasH));
                        }
                        RoomCanvas.Children.Add(poly);
                    }
                }
                else if (shape.ShapeType == LedShapeType.Rectangle)
                {
                    var outline = new Rectangle
                    {
                        Width = Math.Max(12, shape.Width * CanvasW),
                        Height = Math.Max(12, shape.Height * CanvasH),
                        Stroke = new SolidColorBrush(isSel ? Color.FromArgb(200, 96, 165, 250) : Color.FromArgb(90, 148, 163, 184)),
                        StrokeThickness = isSel ? 2 : 1,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(outline, shape.X * CanvasW);
                    Canvas.SetTop(outline, shape.Y * CanvasH);
                    RoomCanvas.Children.Add(outline);
                }

                // Diody LED jako świecące kropki
                liveColors.TryGetValue(shape.ControllerId, out RgbColor[]? ctrlFrame);
                for (int i = 0; i < pts.Count; i++)
                {
                    ResolvedLedPoint pt = pts[i];
                    Color dotColor;
                    if (ctrlFrame is not null && pt.LedIndex >= 0 && pt.LedIndex < ctrlFrame.Length && Config.Enabled && mainWindow?.EngineHost.IsRunning == true)
                    {
                        RgbColor c = ctrlFrame[pt.LedIndex];
                        dotColor = Color.FromArgb(255, c.R, c.G, c.B);
                    }
                    else
                    {
                        // Gradient indeksowy pokazujący kierunek taśmy
                        double t = pts.Count > 1 ? (double)i / (pts.Count - 1) : 0.0;
                        dotColor = Color.FromArgb(255, (byte)(59 + t * 185), (byte)(130 + (1 - t) * 80), (byte)(246 - t * 140));
                    }

                    double dotSize = shape.ShapeType == LedShapeType.Point ? 16 : (isSel ? 9 : 7);
                    var dot = new Ellipse
                    {
                        Width = dotSize,
                        Height = dotSize,
                        Fill = new SolidColorBrush(dotColor),
                        Stroke = isSel && i == 0 ? new SolidColorBrush(Colors.White) : null,
                        StrokeThickness = isSel && i == 0 ? 1.8 : 0,
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(dot, pt.X * CanvasW - dotSize * 0.5);
                    Canvas.SetTop(dot, pt.Y * CanvasH - dotSize * 0.5);
                    RoomCanvas.Children.Add(dot);
                }

                // Uchwyty edycji dla zaznaczonego kształtu
                if (isSel)
                {
                    if (shape.ShapeType == LedShapeType.Line || shape.ShapeType == LedShapeType.Polyline)
                    {
                        foreach (CanvasPoint2D p in shape.Points)
                        {
                            var h = new Ellipse
                            {
                                Width = 14,
                                Height = 14,
                                Fill = new SolidColorBrush(Colors.White),
                                Stroke = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246)),
                                StrokeThickness = 2,
                                IsHitTestVisible = false
                            };
                            Canvas.SetLeft(h, p.X * CanvasW - 7);
                            Canvas.SetTop(h, p.Y * CanvasH - 7);
                            RoomCanvas.Children.Add(h);
                        }
                    }
                    else if (shape.ShapeType == LedShapeType.Rectangle || shape.ShapeType == LedShapeType.Circle)
                    {
                        DrawResizeHandle((shape.X + shape.Width) * CanvasW, (shape.Y + shape.Height) * CanvasH);
                    }
                }
            }
        }

        private void DrawResizeHandle(double x, double y)
        {
            var handle = new Rectangle
            {
                Width = 12,
                Height = 12,
                Fill = new SolidColorBrush(Colors.White),
                Stroke = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246)),
                StrokeThickness = 2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(handle, x - 6);
            Canvas.SetTop(handle, y - 6);
            RoomCanvas.Children.Add(handle);
        }

        private void RoomCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            PointerPoint ptr = e.GetCurrentPoint(RoomCanvas);
            Point pos = ptr.Position;
            double nx = pos.X / CanvasW;
            double ny = pos.Y / CanvasH;
            dragStartCanvasPt = pos;
            dragMode = DragMode.None;
            dragVertexIndex = -1;

            // 1. Sprawdź uchwyty wierzchołków zaznaczonej linii/łamanej
            LedShapeItem? curShape = Config.Shapes.FirstOrDefault(s => s.Id == selectedShapeId);
            if (curShape is not null && (curShape.ShapeType == LedShapeType.Line || curShape.ShapeType == LedShapeType.Polyline))
            {
                for (int i = 0; i < curShape.Points.Count; i++)
                {
                    double vx = curShape.Points[i].X * CanvasW;
                    double vy = curShape.Points[i].Y * CanvasH;
                    if (Math.Abs(pos.X - vx) <= 14 && Math.Abs(pos.Y - vy) <= 14)
                    {
                        dragMode = DragMode.MoveVertex;
                        dragVertexIndex = i;
                        RoomCanvas.CapturePointer(e.Pointer);
                        return;
                    }
                }
            }

            // 2. Sprawdź uchwyt zmiany rozmiaru zaznaczonego kształtu lub monitora
            if (curShape is not null && (curShape.ShapeType == LedShapeType.Rectangle || curShape.ShapeType == LedShapeType.Circle))
            {
                double hx = (curShape.X + curShape.Width) * CanvasW;
                double hy = (curShape.Y + curShape.Height) * CanvasH;
                if (Math.Abs(pos.X - hx) <= 14 && Math.Abs(pos.Y - hy) <= 14)
                {
                    dragMode = DragMode.ResizeShape;
                    dragOrigW = curShape.Width;
                    dragOrigH = curShape.Height;
                    RoomCanvas.CapturePointer(e.Pointer);
                    return;
                }
            }

            RoomMonitorItem? curMon = Config.Monitors.FirstOrDefault(m => m.Id == selectedMonitorId);
            if (curMon is not null)
            {
                double hx = (curMon.X + curMon.Width) * CanvasW;
                double hy = (curMon.Y + curMon.Height) * CanvasH;
                if (Math.Abs(pos.X - hx) <= 14 && Math.Abs(pos.Y - hy) <= 14)
                {
                    dragMode = DragMode.ResizeMonitor;
                    dragOrigW = curMon.Width;
                    dragOrigH = curMon.Height;
                    RoomCanvas.CapturePointer(e.Pointer);
                    return;
                }
            }

            // 3. Hit-test kształtów LED (od końca listy, bo na wierzchu)
            for (int i = Config.Shapes.Count - 1; i >= 0; i--)
            {
                LedShapeItem sh = Config.Shapes[i];
                if (HitTestShape(sh, pos))
                {
                    selectedShapeId = sh.Id;
                    selectedMonitorId = null;
                    dragMode = DragMode.MoveShape;
                    dragOrigX = sh.X;
                    dragOrigY = sh.Y;
                    dragOrigPoints = sh.Points.Select(p => (p.X, p.Y)).ToList();
                    RoomCanvas.CapturePointer(e.Pointer);
                    RefreshInspector();
                    RenderCanvas();
                    return;
                }
            }

            // 4. Hit-test monitorów
            for (int i = Config.Monitors.Count - 1; i >= 0; i--)
            {
                RoomMonitorItem m = Config.Monitors[i];
                if (nx >= m.X && nx <= m.X + m.Width && ny >= m.Y && ny <= m.Y + m.Height)
                {
                    selectedMonitorId = m.Id;
                    selectedShapeId = null;
                    dragMode = DragMode.MoveMonitor;
                    dragOrigX = m.X;
                    dragOrigY = m.Y;
                    RoomCanvas.CapturePointer(e.Pointer);
                    RefreshInspector();
                    RenderCanvas();
                    return;
                }
            }

            selectedMonitorId = null;
            selectedShapeId = null;
            RefreshInspector();
            RenderCanvas();
        }

        private void RoomCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (dragMode == DragMode.None) return;

            Point pos = e.GetCurrentPoint(RoomCanvas).Position;
            double dx = (pos.X - dragStartCanvasPt.X) / CanvasW;
            double dy = (pos.Y - dragStartCanvasPt.Y) / CanvasH;

            if (dragMode == DragMode.MoveMonitor)
            {
                RoomMonitorItem? m = Config.Monitors.FirstOrDefault(x => x.Id == selectedMonitorId);
                if (m is not null)
                {
                    m.X = Math.Clamp(dragOrigX + dx, 0.0, 1.0 - m.Width);
                    m.Y = Math.Clamp(dragOrigY + dy, 0.0, 1.0 - m.Height);
                    SyncAttachedLedFrames(m);
                    RenderCanvas();
                }
            }
            else if (dragMode == DragMode.ResizeMonitor)
            {
                RoomMonitorItem? m = Config.Monitors.FirstOrDefault(x => x.Id == selectedMonitorId);
                if (m is not null)
                {
                    m.Width = Math.Clamp(dragOrigW + dx, 0.05, 1.0 - m.X);
                    if (m.AspectRatioPreset == "Custom")
                    {
                        m.Height = Math.Clamp(dragOrigH + dy, 0.05, 1.0 - m.Y);
                    }
                    else
                    {
                        ApplyAspectRatioToMonitor(m);
                    }
                    SyncAttachedLedFrames(m);
                    RenderCanvas();
                }
            }
            else if (dragMode == DragMode.MoveShape)
            {
                LedShapeItem? s = Config.Shapes.FirstOrDefault(x => x.Id == selectedShapeId);
                if (s is not null)
                {
                    if ((s.ShapeType == LedShapeType.Line || s.ShapeType == LedShapeType.Polyline) && dragOrigPoints is not null)
                    {
                        for (int i = 0; i < s.Points.Count && i < dragOrigPoints.Count; i++)
                        {
                            s.Points[i].X = Math.Clamp(dragOrigPoints[i].X + dx, 0.01, 0.99);
                            s.Points[i].Y = Math.Clamp(dragOrigPoints[i].Y + dy, 0.01, 0.99);
                        }
                    }
                    else
                    {
                        s.X = Math.Clamp(dragOrigX + dx, 0.0, 1.0 - s.Width);
                        s.Y = Math.Clamp(dragOrigY + dy, 0.0, 1.0 - s.Height);
                    }
                    RenderCanvas();
                }
            }
            else if (dragMode == DragMode.ResizeShape)
            {
                LedShapeItem? s = Config.Shapes.FirstOrDefault(x => x.Id == selectedShapeId);
                if (s is not null)
                {
                    s.Width = Math.Clamp(dragOrigW + dx, 0.04, 1.0 - s.X);
                    s.Height = Math.Clamp(dragOrigH + dy, 0.04, 1.0 - s.Y);
                    RenderCanvas();
                }
            }
            else if (dragMode == DragMode.MoveVertex)
            {
                LedShapeItem? s = Config.Shapes.FirstOrDefault(x => x.Id == selectedShapeId);
                if (s is not null && dragVertexIndex >= 0 && dragVertexIndex < s.Points.Count)
                {
                    s.Points[dragVertexIndex].X = Math.Clamp(pos.X / CanvasW, 0.01, 0.99);
                    s.Points[dragVertexIndex].Y = Math.Clamp(pos.Y / CanvasH, 0.01, 0.99);
                    RenderCanvas();
                }
            }
        }

        private void RoomCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (dragMode != DragMode.None)
            {
                dragMode = DragMode.None;
                RoomCanvas.ReleasePointerCapture(e.Pointer);
                SaveAndApply();
            }
        }

        private static bool HitTestShape(LedShapeItem sh, Point pos)
        {
            List<ResolvedLedPoint> pts = RoomLedLayoutGenerator.GeneratePointsForShape(sh);
            foreach (ResolvedLedPoint pt in pts)
            {
                double dx = pos.X - pt.X * CanvasW;
                double dy = pos.Y - pt.Y * CanvasH;
                if (dx * dx + dy * dy <= 16 * 16)
                {
                    return true;
                }
            }
            return false;
        }

        private static void SelectComboByTag(ComboBox combo, string? tag)
        {
            string target = tag ?? string.Empty;
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag?.ToString() ?? string.Empty, target, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
    }
}
