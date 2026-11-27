using System;
using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Core.Effects;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using WinRT.Interop;

namespace AmbilightEngine;

public sealed partial class EffectsStudioWindow : Window
{
    private enum StudioTool { Brush, Eraser, Eyedropper }

    private readonly MainWindow ownerWindow;
    private readonly AmbilightSettings settings;
    private readonly CustomDiyEffectConfig workingConfig;
    private readonly int ledCount;
    private readonly CustomDiyEffectRenderer previewRenderer;
    private readonly DispatcherQueueTimer previewTimer;
    private readonly Action? onPresetSavedCallback;

    private StudioTool currentTool = StudioTool.Brush;
    private Color currentBrushColor = Color.FromArgb(255, 255, 110, 20);
    private int brushRadius = 1;
    private int selectedLayerIndex;
    private int selectedFrameIndex;
    private bool isSyncingUi = true;
    private bool isPainting;
    private Point[] ledPositions = Array.Empty<Point>();

    public EffectsStudioWindow(MainWindow owner, Action? onPresetSaved = null)
    {
        InitializeComponent();
        Title = "Ambilight Engine — Edytor efektów (DIY Studio)";

        ownerWindow = owner;
        settings = owner.Settings;
        onPresetSavedCallback = onPresetSaved;

        ledCount = settings.UseCustomZoneLayout
            ? Math.Max(4, settings.TopLedCount + settings.BottomLedCount + settings.LeftLedCount + settings.RightLedCount)
            : Math.Max(4, settings.LedCount);

        workingConfig = CloneOrCreateConfig(settings.ActiveDiyEffectConfig, ledCount);
        previewRenderer = new CustomDiyEffectRenderer(ledCount);

        previewTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        previewTimer.Interval = TimeSpan.FromMilliseconds(33);
        previewTimer.Tick += (_, _) =>
        {
            if (PlayPreviewToggle.IsChecked == true)
            {
                LedStudioCanvas.Invalidate();
            }
        };

        SetWindowSize(1340, 820);
        LiveWledPreviewToggle.IsOn = true;
        BuildQuickColorSwatches();
        SyncUiFromConfig();
        Closed += EffectsStudioWindow_Closed;
    }

    private void BuildQuickColorSwatches()
    {
        QuickSwatchesPanel.Children.Clear();
        Color[] palette =
        {
            Color.FromArgb(255, 255, 40, 40),
            Color.FromArgb(255, 255, 115, 20),
            Color.FromArgb(255, 255, 210, 30),
            Color.FromArgb(255, 120, 255, 40),
            Color.FromArgb(255, 20, 230, 140),
            Color.FromArgb(255, 20, 220, 255),
            Color.FromArgb(255, 40, 110, 255),
            Color.FromArgb(255, 145, 60, 255),
            Color.FromArgb(255, 255, 40, 200),
            Color.FromArgb(255, 255, 240, 210),
            Color.FromArgb(255, 255, 255, 255)
        };

        foreach (Color c in palette)
        {
            var btn = new Button
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(130, 255, 255, 255)),
                Background = new SolidColorBrush(c)
            };
            btn.Click += (_, _) =>
            {
                currentBrushColor = c;
                BrushColorPicker.Color = c;
                BrushColorSwatchButton.Background = new SolidColorBrush(c);
                ToolButton_Click(ToolBrushButton, new RoutedEventArgs());
            };
            QuickSwatchesPanel.Children.Add(btn);
        }
    }

    private void SetWindowSize(int width, int height)
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            Microsoft.UI.WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);
            appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        }
        catch
        {
        }
    }

    private static CustomDiyEffectConfig CloneOrCreateConfig(CustomDiyEffectConfig? source, int targetLedCount)
    {
        if (source is null || (source.Layers.Count == 0 && source.Frames.Count == 0))
        {
            return CustomDiyEffectConfig.CreateDefault(targetLedCount);
        }

        var clone = new CustomDiyEffectConfig
        {
            MotionMode = source.MotionMode,
            Speed = source.Speed,
            Intensity = source.Intensity,
            ReverseDirection = source.ReverseDirection,
            GradientStops = source.GradientStops
                .Select(g => new DiyGradientStop { Offset = g.Offset, R = g.R, G = g.G, B = g.B })
                .ToList(),
            Frames = source.Frames
                .Select(f => CloneFrame(f, targetLedCount))
                .ToList(),
            Layers = source.Layers
                .Select(l => new DiyEffectLayer
                {
                    Name = l.Name,
                    IsVisible = l.IsVisible,
                    OpacityPercent = l.OpacityPercent,
                    BlendMode = l.BlendMode,
                    MotionMode = l.MotionMode,
                    Speed = l.Speed,
                    Intensity = l.Intensity,
                    Density = l.Density,
                    Smoothness = l.Smoothness,
                    RepeatCount = l.RepeatCount,
                    ReverseDirection = l.ReverseDirection,
                    GradientMotion = l.GradientMotion,
                    GradientDirection = l.GradientDirection,
                    GradientSpeed = l.GradientSpeed,
                    GradientScale = l.GradientScale,
                    GradientStops = l.GradientStops
                        .Select(g => new DiyGradientStop { Offset = g.Offset, R = g.R, G = g.G, B = g.B })
                        .ToList(),
                    Frames = l.Frames.Select(f => CloneFrame(f, targetLedCount)).ToList()
                })
                .ToList()
        };

        // Migracja starszego projektu 1-warstwowego do Layers[0]
        if (clone.Layers.Count == 0 && clone.Frames.Count > 0)
        {
            clone.Layers.Add(new DiyEffectLayer
            {
                Name = "Warstwa 1",
                MotionMode = clone.MotionMode,
                Speed = clone.Speed,
                Intensity = clone.Intensity,
                ReverseDirection = clone.ReverseDirection,
                Frames = clone.Frames.Select(f => CloneFrame(f, targetLedCount)).ToList()
            });
        }

        return clone;
    }

    private static DiyAnimationFrame CloneFrame(DiyAnimationFrame f, int targetLedCount) => new()
    {
        Name = f.Name,
        DurationMs = f.DurationMs,
        TransitionMs = f.TransitionMs,
        LedColors = NormalizeLedList(f.LedColors, targetLedCount)
    };

    private static List<uint> NormalizeLedList(List<uint> src, int count)
    {
        var list = new List<uint>(count);
        for (int i = 0; i < count; i++)
        {
            if (src.Count == 0)
            {
                list.Add(0);
            }
            else
            {
                int idx = Math.Clamp((int)Math.Round(i * (src.Count - 1) / (double)Math.Max(1, count - 1)), 0, src.Count - 1);
                list.Add(src[idx]);
            }
        }
        return list;
    }

    private DiyEffectLayer GetSelectedLayer()
    {
        if (workingConfig.Layers.Count == 0)
        {
            workingConfig.Layers.Add(DiyEffectLayer.CreateGradientLayer("Warstwa 1", ledCount, workingConfig.GradientStops));
        }

        selectedLayerIndex = Math.Clamp(selectedLayerIndex, 0, workingConfig.Layers.Count - 1);
        return workingConfig.Layers[selectedLayerIndex];
    }

    private DiyAnimationFrame GetSelectedFrame()
    {
        DiyEffectLayer layer = GetSelectedLayer();
        if (layer.Frames.Count == 0)
        {
            layer.Frames.AddRange(DiyEffectLayer.CreateGradientLayer(layer.Name, ledCount, workingConfig.GradientStops).Frames);
        }

        selectedFrameIndex = Math.Clamp(selectedFrameIndex, 0, layer.Frames.Count - 1);
        return layer.Frames[selectedFrameIndex];
    }

    private void SyncUiFromConfig()
    {
        isSyncingUi = true;
        try
        {
            BrushColorPicker.Color = currentBrushColor;
            BrushColorSwatchButton.Background = new SolidColorBrush(currentBrushColor);

            DiyEffectLayer layer = GetSelectedLayer();
            MotionModeComboBox.SelectedIndex = Math.Clamp((int)layer.MotionMode, 0, 43);
            SpeedSlider.Value = Math.Clamp(layer.Speed, 5, 100);
            SpeedValueText.Text = $"{(int)SpeedSlider.Value}%";
            IntensitySlider.Value = Math.Clamp(layer.Intensity, 10, 100);
            IntensityValueText.Text = $"{(int)IntensitySlider.Value}%";
            DensitySlider.Value = Math.Clamp(layer.Density, 5, 100);
            DensityValueText.Text = $"{(int)DensitySlider.Value}%";
            SmoothnessSlider.Value = Math.Clamp(layer.Smoothness, 0, 95);
            SmoothnessValueText.Text = $"{(int)SmoothnessSlider.Value}%";
            RepeatCountSlider.Value = Math.Clamp(layer.RepeatCount, 1, 6);
            RepeatCountValueText.Text = $"{(int)RepeatCountSlider.Value}×";
            ReverseDirectionToggle.IsOn = layer.ReverseDirection;

            LayerBlendModeComboBox.SelectedIndex = Math.Clamp((int)layer.BlendMode, 0, 3);
            LayerOpacitySlider.Value = Math.Clamp(layer.OpacityPercent, 0, 100);
            LayerOpacityValueText.Text = $"{layer.OpacityPercent}%";

            GradientMotionComboBox.SelectedIndex = Math.Clamp((int)layer.GradientMotion, 0, 7);
            GradientDirectionComboBox.SelectedIndex = Math.Clamp((int)layer.GradientDirection, 0, 9);
            GradientSpeedSlider.Value = Math.Clamp(layer.GradientSpeed, 5, 100);
            GradientSpeedValueText.Text = $"{(int)GradientSpeedSlider.Value}%";
            GradientScaleSlider.Value = Math.Clamp(layer.GradientScale, 25, 300);
            GradientScaleValueText.Text = $"{(int)GradientScaleSlider.Value}%";

            RebuildGradientStopsUi();
            RebuildLayersListUi();
            RebuildTimelineUi();
            SyncFrameTimingSliders();
            LedStudioCanvas.Invalidate();
        }
        finally
        {
            isSyncingUi = false;
        }
    }

    private void PushLiveToEngineIfEnabled()
    {
        if (LiveWledPreviewToggle.IsOn)
        {
            settings.ActiveDiyEffectConfig = workingConfig;
            settings.UseDiyStudioEffect = true;
            if (settings.ActiveDisplayMode != DisplayMode.CustomEffects)
            {
                _ = ownerWindow.EngineHost.ApplyCustomEffectsModeAsync();
            }
        }
    }

    // ── Warstwy (Layers) ─────────────────────────────────────────────────────

    private void RebuildLayersListUi()
    {
        LayersListPanel.Children.Clear();
        for (int i = workingConfig.Layers.Count - 1; i >= 0; i--)
        {
            int idx = i;
            DiyEffectLayer layer = workingConfig.Layers[i];
            bool isSelected = i == selectedLayerIndex;

            var visCheck = new CheckBox
            {
                IsChecked = layer.IsVisible,
                MinWidth = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            visCheck.Checked += (_, _) => { layer.IsVisible = true; LedStudioCanvas.Invalidate(); PushLiveToEngineIfEnabled(); };
            visCheck.Unchecked += (_, _) => { layer.IsVisible = false; LedStudioCanvas.Invalidate(); PushLiveToEngineIfEnabled(); };

            var info = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    new TextBlock
                    {
                        Text = layer.Name,
                        Foreground = new SolidColorBrush(Colors.White),
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                    },
                    new TextBlock
                    {
                        Text = $"{layer.BlendMode} · {layer.OpacityPercent}% · {layer.MotionMode}",
                        Foreground = new SolidColorBrush(Color.FromArgb(200, 148, 163, 184)),
                        FontSize = 10
                    }
                }
            };

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(visCheck, 0);
            Grid.SetColumn(info, 1);
            rowGrid.Children.Add(visCheck);
            rowGrid.Children.Add(info);

            var card = new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                BorderBrush = new SolidColorBrush(isSelected
                    ? Color.FromArgb(255, 96, 165, 250)
                    : Color.FromArgb(45, 255, 255, 255)),
                Background = new SolidColorBrush(isSelected
                    ? Color.FromArgb(45, 59, 130, 246)
                    : Color.FromArgb(20, 255, 255, 255)),
                Child = rowGrid
            };

            card.PointerPressed += (_, _) =>
            {
                selectedLayerIndex = idx;
                selectedFrameIndex = 0;
                SyncUiFromConfig();
            };

            LayersListPanel.Children.Add(card);
        }

        DeleteLayerButton.IsEnabled = workingConfig.Layers.Count > 1;
    }

    private void AddLayerButton_Click(object sender, RoutedEventArgs e)
    {
        var layer = new DiyEffectLayer
        {
            Name = $"Warstwa {workingConfig.Layers.Count + 1}",
            BlendMode = DiyBlendMode.Add,
            MotionMode = DiyMotionMode.Meteor,
            OpacityPercent = 100
        };
        var frame = new DiyAnimationFrame { Name = "Klatka 1", DurationMs = 1000, TransitionMs = 400 };
        uint packed = CustomDiyEffectConfig.PackRgb(currentBrushColor.R, currentBrushColor.G, currentBrushColor.B);
        for (int i = 0; i < ledCount; i++) frame.LedColors.Add(packed);
        layer.Frames.Add(frame);

        workingConfig.Layers.Add(layer);
        selectedLayerIndex = workingConfig.Layers.Count - 1;
        selectedFrameIndex = 0;
        SyncUiFromConfig();
        PushLiveToEngineIfEnabled();
    }

    private void DuplicateLayerButton_Click(object sender, RoutedEventArgs e)
    {
        DiyEffectLayer src = GetSelectedLayer();
        var copy = new DiyEffectLayer
        {
            Name = $"{src.Name} (kopia)",
            IsVisible = src.IsVisible,
            OpacityPercent = src.OpacityPercent,
            BlendMode = src.BlendMode,
            MotionMode = src.MotionMode,
            Speed = src.Speed,
            Intensity = src.Intensity,
            Density = src.Density,
            Smoothness = src.Smoothness,
            RepeatCount = src.RepeatCount,
            ReverseDirection = src.ReverseDirection,
            Frames = src.Frames.Select(f => CloneFrame(f, ledCount)).ToList()
        };
        workingConfig.Layers.Insert(selectedLayerIndex + 1, copy);
        selectedLayerIndex++;
        SyncUiFromConfig();
        PushLiveToEngineIfEnabled();
    }

    private void DeleteLayerButton_Click(object sender, RoutedEventArgs e)
    {
        if (workingConfig.Layers.Count <= 1) return;

        workingConfig.Layers.RemoveAt(selectedLayerIndex);
        selectedLayerIndex = Math.Clamp(selectedLayerIndex, 0, workingConfig.Layers.Count - 1);
        selectedFrameIndex = 0;
        SyncUiFromConfig();
        PushLiveToEngineIfEnabled();
    }

    private void LayerBlendModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingUi || workingConfig is null) return;

        DiyEffectLayer layer = GetSelectedLayer();
        layer.BlendMode = (DiyBlendMode)Math.Clamp(LayerBlendModeComboBox.SelectedIndex, 0, 3);
        RebuildLayersListUi();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void LayerOpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        int val = (int)Math.Round(e.NewValue);
        if (LayerOpacityValueText is not null)
        {
            LayerOpacityValueText.Text = $"{val}%";
        }

        if (isSyncingUi || workingConfig is null) return;

        GetSelectedLayer().OpacityPercent = val;
        RebuildLayersListUi();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    // ── Narzędzia malowania i przekształceń klatki ───────────────────────────

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, ToolBrushButton)) currentTool = StudioTool.Brush;
        else if (ReferenceEquals(sender, ToolEraserButton)) currentTool = StudioTool.Eraser;
        else if (ReferenceEquals(sender, ToolEyedropperButton)) currentTool = StudioTool.Eyedropper;

        Style? accent = Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? a) ? a as Style : null;
        Style? tonal = Application.Current.Resources.TryGetValue("MaterialTonalButtonStyle", out object? t) ? t as Style : null;
        ToolBrushButton.Style = currentTool == StudioTool.Brush ? accent : tonal;
        ToolEraserButton.Style = currentTool == StudioTool.Eraser ? accent : tonal;
        ToolEyedropperButton.Style = currentTool == StudioTool.Eyedropper ? accent : tonal;
    }

    private void BrushColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        currentBrushColor = args.NewColor;
        BrushColorSwatchButton.Background = new SolidColorBrush(currentBrushColor);
    }

    private void BrushSizeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        int size = (int)Math.Round(e.NewValue);
        brushRadius = Math.Max(0, (size - 1) / 2);
        if (BrushSizeValueText is not null)
        {
            BrushSizeValueText.Text = size.ToString();
        }
    }

    private void FillAllButton_Click(object sender, RoutedEventArgs e)
    {
        DiyAnimationFrame frame = GetSelectedFrame();
        uint packed = CustomDiyEffectConfig.PackRgb(currentBrushColor.R, currentBrushColor.G, currentBrushColor.B);
        for (int i = 0; i < frame.LedColors.Count; i++) frame.LedColors[i] = packed;

        RebuildTimelineUi();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void MirrorFrameButton_Click(object sender, RoutedEventArgs e)
    {
        DiyAnimationFrame frame = GetSelectedFrame();
        int half = frame.LedColors.Count / 2;
        for (int i = 0; i < half; i++)
        {
            frame.LedColors[frame.LedColors.Count - 1 - i] = frame.LedColors[i];
        }
        RebuildTimelineUi();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void ShiftLeftButton_Click(object sender, RoutedEventArgs e) => ShiftFrame(-2);
    private void ShiftRightButton_Click(object sender, RoutedEventArgs e) => ShiftFrame(2);

    private void ShiftFrame(int delta)
    {
        DiyAnimationFrame frame = GetSelectedFrame();
        int n = frame.LedColors.Count;
        if (n < 2) return;

        var copy = new List<uint>(frame.LedColors);
        for (int i = 0; i < n; i++)
        {
            int src = ((i - delta) % n + n) % n;
            frame.LedColors[i] = copy[src];
        }
        RebuildTimelineUi();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void BlurFrameButton_Click(object sender, RoutedEventArgs e)
    {
        DiyAnimationFrame frame = GetSelectedFrame();
        int n = frame.LedColors.Count;
        if (n < 3) return;

        var copy = new List<uint>(frame.LedColors);
        for (int i = 0; i < n; i++)
        {
            (byte r0, byte g0, byte b0) = CustomDiyEffectConfig.UnpackRgb(copy[(i - 1 + n) % n]);
            (byte r1, byte g1, byte b1) = CustomDiyEffectConfig.UnpackRgb(copy[i]);
            (byte r2, byte g2, byte b2) = CustomDiyEffectConfig.UnpackRgb(copy[(i + 1) % n]);

            byte r = (byte)((r0 + r1 * 2 + r2) / 4);
            byte g = (byte)((g0 + g1 * 2 + g2) / 4);
            byte b = (byte)((b0 + b1 * 2 + b2) / 4);
            frame.LedColors[i] = CustomDiyEffectConfig.PackRgb(r, g, b);
        }
        RebuildTimelineUi();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    // ── Paleta gradientu 2-8 kolorów ─────────────────────────────────────────

    private void RebuildGradientStopsUi()
    {
        GradientStopsPanel.Children.Clear();
        for (int i = 0; i < workingConfig.GradientStops.Count; i++)
        {
            DiyGradientStop stop = workingConfig.GradientStops[i];
            var picker = new ColorPicker
            {
                Color = Color.FromArgb(255, stop.R, stop.G, stop.B),
                IsAlphaEnabled = false,
                IsMoreButtonVisible = false
            };

            var btn = new Button
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(0),
                BorderThickness = new Thickness(1.5),
                BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                Background = new SolidColorBrush(Color.FromArgb(255, stop.R, stop.G, stop.B))
            };

            picker.ColorChanged += (_, args) =>
            {
                stop.R = args.NewColor.R;
                stop.G = args.NewColor.G;
                stop.B = args.NewColor.B;
                btn.Background = new SolidColorBrush(args.NewColor);
            };

            btn.Flyout = new Flyout { Content = picker };
            GradientStopsPanel.Children.Add(btn);
        }
    }

    private void ReindexGradientOffsets()
    {
        int count = workingConfig.GradientStops.Count;
        for (int i = 0; i < count; i++)
        {
            workingConfig.GradientStops[i].Offset = count <= 1 ? 0.0 : i / (double)(count - 1);
        }
    }

    private void AddGradientStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (workingConfig.GradientStops.Count >= 8) return;

        workingConfig.GradientStops.Add(new DiyGradientStop
        {
            Offset = 1.0,
            R = currentBrushColor.R,
            G = currentBrushColor.G,
            B = currentBrushColor.B
        });
        ReindexGradientOffsets();
        RebuildGradientStopsUi();
    }

    private void RemoveGradientStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (workingConfig.GradientStops.Count <= 2) return;

        workingConfig.GradientStops.RemoveAt(workingConfig.GradientStops.Count - 1);
        ReindexGradientOffsets();
        RebuildGradientStopsUi();
    }

    private void ApplyGradientToFrameButton_Click(object sender, RoutedEventArgs e)
    {
        ReindexGradientOffsets();
        DiyAnimationFrame frame = GetSelectedFrame();
        for (int i = 0; i < frame.LedColors.Count; i++)
        {
            double t = frame.LedColors.Count <= 1 ? 0.0 : i / (double)(frame.LedColors.Count - 1);
            (byte r, byte g, byte b) = CustomDiyEffectConfig.SampleGradient(workingConfig.GradientStops, t);
            frame.LedColors[i] = CustomDiyEffectConfig.PackRgb(r, g, b);
        }

        RebuildTimelineUi();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void GradientPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string presetTag) return;

        (byte R, byte G, byte B)[] colors = presetTag switch
        {
            "Cyberpunk" => new (byte, byte, byte)[] { (255, 0, 140), (120, 40, 255), (0, 230, 255) },
            "Sunset" => new (byte, byte, byte)[] { (255, 60, 20), (255, 150, 30), (200, 40, 140), (60, 30, 130) },
            "Aurora" => new (byte, byte, byte)[] { (20, 240, 130), (20, 200, 220), (140, 60, 255) },
            "Fire" => new (byte, byte, byte)[] { (180, 15, 0), (255, 80, 0), (255, 190, 20) },
            "Ocean" => new (byte, byte, byte)[] { (10, 40, 160), (20, 140, 255), (40, 240, 210) },
            "Rainbow" => new (byte, byte, byte)[] { (255, 0, 0), (255, 200, 0), (0, 255, 60), (0, 220, 255), (40, 60, 255), (220, 0, 255) },
            _ => new (byte, byte, byte)[] { (255, 255, 255), (0, 150, 255) }
        };

        workingConfig.GradientStops.Clear();
        for (int i = 0; i < colors.Length; i++)
        {
            workingConfig.GradientStops.Add(new DiyGradientStop
            {
                Offset = i / (double)(colors.Length - 1),
                R = colors[i].R,
                G = colors[i].G,
                B = colors[i].B
            });
        }

        RebuildGradientStopsUi();
        ApplyGradientToFrameButton_Click(sender, e);
    }

    // ── Oś czasu klatek aktywnej warstwy ─────────────────────────────────────

    private void RebuildTimelineUi()
    {
        DiyEffectLayer layer = GetSelectedLayer();
        FramesTimelinePanel.Children.Clear();
        for (int i = 0; i < layer.Frames.Count; i++)
        {
            int idx = i;
            DiyAnimationFrame frame = layer.Frames[i];
            bool isSelected = i == selectedFrameIndex;

            (byte r0, byte g0, byte b0) = CustomDiyEffectConfig.UnpackRgb(frame.LedColors.Count > 0 ? frame.LedColors[0] : 0);
            (byte r1, byte g1, byte b1) = CustomDiyEffectConfig.UnpackRgb(frame.LedColors.Count > 0 ? frame.LedColors[frame.LedColors.Count / 2] : 0);
            var previewBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, r0, g0, b0), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(255, r1, g1, b1), Offset = 1 }
                }
            };

            var card = new Border
            {
                Width = 92,
                Padding = new Thickness(8, 6, 8, 6),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                BorderBrush = new SolidColorBrush(isSelected
                    ? Color.FromArgb(255, 96, 165, 250)
                    : Color.FromArgb(50, 255, 255, 255)),
                Background = new SolidColorBrush(isSelected
                    ? Color.FromArgb(45, 59, 130, 246)
                    : Color.FromArgb(24, 255, 255, 255)),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new Border { Height = 10, CornerRadius = new CornerRadius(4), Background = previewBrush },
                        new TextBlock
                        {
                            Text = $"Klatka {i + 1}",
                            Foreground = new SolidColorBrush(Colors.White),
                            FontSize = 11,
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = $"{frame.DurationMs} ms",
                            Foreground = new SolidColorBrush(Color.FromArgb(200, 148, 163, 184)),
                            FontSize = 10,
                            HorizontalAlignment = HorizontalAlignment.Center
                        }
                    }
                }
            };

            card.PointerPressed += (_, _) =>
            {
                selectedFrameIndex = idx;
                PlayPreviewToggle.IsChecked = false;
                RebuildTimelineUi();
                SyncFrameTimingSliders();
                LedStudioCanvas.Invalidate();
            };

            FramesTimelinePanel.Children.Add(card);
        }

        DeleteFrameButton.IsEnabled = layer.Frames.Count > 1;
    }

    private void SyncFrameTimingSliders()
    {
        bool prev = isSyncingUi;
        isSyncingUi = true;
        try
        {
            DiyAnimationFrame frame = GetSelectedFrame();
            FrameDurationSlider.Value = Math.Clamp(frame.DurationMs, 100, 4000);
            FrameDurationText.Text = $"{frame.DurationMs} ms";
            FrameFadeSlider.Value = Math.Clamp(frame.TransitionMs, 0, 2000);
            FrameFadeText.Text = $"{frame.TransitionMs} ms";
        }
        finally
        {
            isSyncingUi = prev;
        }
    }

    private void AddFrameButton_Click(object sender, RoutedEventArgs e)
    {
        DiyEffectLayer layer = GetSelectedLayer();
        DiyAnimationFrame current = GetSelectedFrame();
        var next = new DiyAnimationFrame
        {
            Name = $"Klatka {layer.Frames.Count + 1}",
            DurationMs = current.DurationMs,
            TransitionMs = current.TransitionMs,
            LedColors = Enumerable.Repeat(CustomDiyEffectConfig.PackRgb(currentBrushColor.R, currentBrushColor.G, currentBrushColor.B), ledCount).ToList()
        };
        layer.Frames.Insert(selectedFrameIndex + 1, next);
        selectedFrameIndex++;
        if (layer.Frames.Count > 1 && layer.MotionMode == DiyMotionMode.Static)
        {
            layer.MotionMode = DiyMotionMode.KeyframeSequence;
            MotionModeComboBox.SelectedIndex = (int)DiyMotionMode.KeyframeSequence;
        }
        RebuildTimelineUi();
        SyncFrameTimingSliders();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void DuplicateFrameButton_Click(object sender, RoutedEventArgs e)
    {
        DiyEffectLayer layer = GetSelectedLayer();
        DiyAnimationFrame current = GetSelectedFrame();
        var copy = CloneFrame(current, ledCount);
        copy.Name = $"Klatka {layer.Frames.Count + 1}";
        layer.Frames.Insert(selectedFrameIndex + 1, copy);
        selectedFrameIndex++;
        RebuildTimelineUi();
        SyncFrameTimingSliders();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void DeleteFrameButton_Click(object sender, RoutedEventArgs e)
    {
        DiyEffectLayer layer = GetSelectedLayer();
        if (layer.Frames.Count <= 1) return;

        layer.Frames.RemoveAt(selectedFrameIndex);
        selectedFrameIndex = Math.Clamp(selectedFrameIndex, 0, layer.Frames.Count - 1);
        RebuildTimelineUi();
        SyncFrameTimingSliders();
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void FrameTimingSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (FrameDurationText is not null && FrameDurationSlider is not null)
        {
            FrameDurationText.Text = $"{(int)Math.Round(FrameDurationSlider.Value)} ms";
        }
        if (FrameFadeText is not null && FrameFadeSlider is not null)
        {
            FrameFadeText.Text = $"{(int)Math.Round(FrameFadeSlider.Value)} ms";
        }

        if (isSyncingUi || workingConfig is null) return;

        DiyAnimationFrame frame = GetSelectedFrame();
        frame.DurationMs = (int)Math.Round(FrameDurationSlider!.Value);
        frame.TransitionMs = (int)Math.Round(FrameFadeSlider!.Value);
        RebuildTimelineUi();
        PushLiveToEngineIfEnabled();
    }

    // ── Tryb ruchu warstwy i podgląd ─────────────────────────────────────────

    private void MotionModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingUi || workingConfig is null) return;

        GetSelectedLayer().MotionMode = (DiyMotionMode)Math.Clamp(MotionModeComboBox.SelectedIndex, 0, 43);
        RebuildLayersListUi();
        PushLiveToEngineIfEnabled();
    }

    private void MotionSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (SpeedValueText is not null && SpeedSlider is not null)
        {
            SpeedValueText.Text = $"{(int)Math.Round(SpeedSlider.Value)}%";
        }
        if (IntensityValueText is not null && IntensitySlider is not null)
        {
            IntensityValueText.Text = $"{(int)Math.Round(IntensitySlider.Value)}%";
        }
        if (DensityValueText is not null && DensitySlider is not null)
        {
            DensityValueText.Text = $"{(int)Math.Round(DensitySlider.Value)}%";
        }
        if (SmoothnessValueText is not null && SmoothnessSlider is not null)
        {
            SmoothnessValueText.Text = $"{(int)Math.Round(SmoothnessSlider.Value)}%";
        }
        if (RepeatCountValueText is not null && RepeatCountSlider is not null)
        {
            RepeatCountValueText.Text = $"{(int)Math.Round(RepeatCountSlider.Value)}×";
        }

        if (isSyncingUi || workingConfig is null) return;

        DiyEffectLayer layer = GetSelectedLayer();
        layer.Speed = (int)Math.Round(SpeedSlider!.Value);
        layer.Intensity = (int)Math.Round(IntensitySlider!.Value);
        layer.Density = (int)Math.Round(DensitySlider!.Value);
        layer.Smoothness = (int)Math.Round(SmoothnessSlider!.Value);
        layer.RepeatCount = (int)Math.Round(RepeatCountSlider!.Value);
        PushLiveToEngineIfEnabled();
    }

    private void ReverseDirectionToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingUi || workingConfig is null) return;

        GetSelectedLayer().ReverseDirection = ReverseDirectionToggle.IsOn;
        PushLiveToEngineIfEnabled();
    }

    private void GradientMotionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingUi || workingConfig is null) return;

        DiyEffectLayer layer = GetSelectedLayer();
        layer.GradientMotion = (DiyGradientMotionMode)Math.Clamp(GradientMotionComboBox.SelectedIndex, 0, 7);
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void GradientDirectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingUi || workingConfig is null) return;

        DiyEffectLayer layer = GetSelectedLayer();
        layer.GradientDirection = (DiyGradientDirection)Math.Clamp(GradientDirectionComboBox.SelectedIndex, 0, 9);
        LedStudioCanvas.Invalidate();
        PushLiveToEngineIfEnabled();
    }

    private void GradientSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (GradientSpeedValueText is not null && GradientSpeedSlider is not null)
        {
            GradientSpeedValueText.Text = $"{(int)Math.Round(GradientSpeedSlider.Value)}%";
        }
        if (GradientScaleValueText is not null && GradientScaleSlider is not null)
        {
            GradientScaleValueText.Text = $"{(int)Math.Round(GradientScaleSlider.Value)}%";
        }

        if (isSyncingUi || workingConfig is null) return;

        DiyEffectLayer layer = GetSelectedLayer();
        layer.GradientSpeed = (int)Math.Round(GradientSpeedSlider!.Value);
        layer.GradientScale = (int)Math.Round(GradientScaleSlider!.Value);
        PushLiveToEngineIfEnabled();
    }

    private void LiveWledPreviewToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingUi || workingConfig is null) return;
        PushLiveToEngineIfEnabled();
    }

    private void PlayPreviewToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (PlayPreviewToggle.IsChecked == true)
        {
            previewTimer.Start();
            PlayPreviewToggle.Content = "⏸ Pauza (edytuj warstwę)";
        }
        else
        {
            previewTimer.Stop();
            PlayPreviewToggle.Content = "▶ Odtwarzaj podgląd";
            LedStudioCanvas.Invalidate();
        }
    }

    // ── Rysowanie i malowanie palcem/myszą ───────────────────────────────────

    private void UpdateLedGeometry(float width, float height)
    {
        float pad = 38f;
        float rectW = Math.Max(120f, width - pad * 2f);
        float rectH = Math.Max(80f, height - pad * 2f);
        float left = (width - rectW) / 2f;
        float top = (height - rectH) / 2f;

        if (ledPositions.Length != ledCount)
        {
            ledPositions = new Point[ledCount];
        }

        double perimeter = 2.0 * (rectW + rectH);
        for (int i = 0; i < ledCount; i++)
        {
            double dist = (i / (double)ledCount) * perimeter;
            double x, y;
            if (dist < rectW)
            {
                x = left + dist;
                y = top;
            }
            else if (dist < rectW + rectH)
            {
                x = left + rectW;
                y = top + (dist - rectW);
            }
            else if (dist < 2.0 * rectW + rectH)
            {
                x = left + rectW - (dist - (rectW + rectH));
                y = top + rectH;
            }
            else
            {
                x = left;
                y = top + rectH - (dist - (2.0 * rectW + rectH));
            }

            ledPositions[i] = new Point(x, y);
        }
    }

    private void LedStudioCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        float w = (float)sender.ActualWidth;
        float h = (float)sender.ActualHeight;
        if (w < 40f || h < 40f) return;

        UpdateLedGeometry(w, h);
        CanvasDrawingSession ds = args.DrawingSession;

        float pad = 58f;
        var monitorRect = new Rect(pad, pad, Math.Max(80, w - pad * 2), Math.Max(60, h - pad * 2));
        ds.FillRoundedRectangle(monitorRect, 12, 12, Color.FromArgb(255, 20, 24, 34));
        ds.DrawRoundedRectangle(monitorRect, 12, 12, Color.FromArgb(90, 255, 255, 255), 1.5f);

        RgbColor[] displayColors;
        if (PlayPreviewToggle.IsChecked == true)
        {
            displayColors = previewRenderer.RenderFrame(workingConfig, 0.033);
        }
        else
        {
            DiyAnimationFrame frame = GetSelectedFrame();
            displayColors = new RgbColor[ledCount];
            for (int i = 0; i < ledCount; i++)
            {
                (byte r, byte g, byte b) = CustomDiyEffectConfig.UnpackRgb(i < frame.LedColors.Count ? frame.LedColors[i] : 0);
                displayColors[i] = new RgbColor(r, g, b);
            }
        }

        float dotRadius = Math.Clamp(560f / Math.Max(20, ledCount), 5.0f, 10.5f);
        for (int i = 0; i < ledCount; i++)
        {
            Point pt = ledPositions[i];
            RgbColor c = displayColors[i];

            ds.FillCircle((float)pt.X, (float)pt.Y, dotRadius * 1.85f, Color.FromArgb(65, c.R, c.G, c.B));
            ds.FillCircle((float)pt.X, (float)pt.Y, dotRadius, Color.FromArgb(255, c.R, c.G, c.B));
            ds.DrawCircle((float)pt.X, (float)pt.Y, dotRadius, Color.FromArgb(140, 255, 255, 255), 1f);
        }
    }

    private void LedStudioCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (PlayPreviewToggle.IsChecked == true)
        {
            PlayPreviewToggle.IsChecked = false;
        }

        isPainting = true;
        LedStudioCanvas.CapturePointer(e.Pointer);
        PaintAtPoint(e.GetCurrentPoint(LedStudioCanvas).Position);
    }

    private void LedStudioCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!isPainting) return;
        PaintAtPoint(e.GetCurrentPoint(LedStudioCanvas).Position);
    }

    private void LedStudioCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!isPainting) return;
        isPainting = false;
        LedStudioCanvas.ReleasePointerCaptures();
        RebuildTimelineUi();
        PushLiveToEngineIfEnabled();
    }

    private void PaintAtPoint(Point pt)
    {
        if (ledPositions.Length == 0) return;

        int closestIdx = -1;
        double bestDistSq = double.MaxValue;
        for (int i = 0; i < ledPositions.Length; i++)
        {
            double dx = ledPositions[i].X - pt.X;
            double dy = ledPositions[i].Y - pt.Y;
            double dSq = dx * dx + dy * dy;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                closestIdx = i;
            }
        }

        if (closestIdx < 0 || bestDistSq > 42.0 * 42.0) return;

        DiyAnimationFrame frame = GetSelectedFrame();
        if (currentTool == StudioTool.Eyedropper)
        {
            (byte r, byte g, byte b) = CustomDiyEffectConfig.UnpackRgb(frame.LedColors[closestIdx]);
            currentBrushColor = Color.FromArgb(255, r, g, b);
            BrushColorPicker.Color = currentBrushColor;
            BrushColorSwatchButton.Background = new SolidColorBrush(currentBrushColor);
            ToolButton_Click(ToolBrushButton, new RoutedEventArgs());
            return;
        }

        uint packed = currentTool == StudioTool.Eraser
            ? 0u
            : CustomDiyEffectConfig.PackRgb(currentBrushColor.R, currentBrushColor.G, currentBrushColor.B);

        for (int offset = -brushRadius; offset <= brushRadius; offset++)
        {
            int idx = (closestIdx + offset + ledCount) % ledCount;
            if (idx < frame.LedColors.Count)
            {
                frame.LedColors[idx] = packed;
            }
        }

        LedStudioCanvas.Invalidate();
    }

    // ── Zapis presetu i zamknięcie ───────────────────────────────────────────

    private async void SaveAsPresetButton_Click(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox
        {
            PlaceholderText = "Np. Wielowarstwowy meteor, Neon Govee",
            Text = "Własny efekt DIY"
        };

        var dialog = new ContentDialog
        {
            Title = "Zapisz projekt Studio jako preset",
            Content = nameBox,
            PrimaryButtonText = "Zapisz",
            CloseButtonText = "Anuluj",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        string name = nameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        CustomDiyEffectConfig snapshot = CloneOrCreateConfig(workingConfig, ledCount);
        settings.ActiveDiyEffectConfig = snapshot;
        settings.UseDiyStudioEffect = true;

        settings.CustomEffectPresets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        settings.CustomEffectPresets.Add(new CustomEffectPreset
        {
            Name = name,
            IsDiyStudioPreset = true,
            DiyConfig = CloneOrCreateConfig(snapshot, ledCount)
        });

        ownerWindow.SettingsService.Save(settings);
        onPresetSavedCallback?.Invoke();
    }

    private void ApplyAndCloseButton_Click(object sender, RoutedEventArgs e)
    {
        settings.ActiveDiyEffectConfig = CloneOrCreateConfig(workingConfig, ledCount);
        settings.UseDiyStudioEffect = true;
        ownerWindow.SettingsService.Save(settings);
        _ = ownerWindow.EngineHost.ApplyCustomEffectsModeAsync();
        onPresetSavedCallback?.Invoke();
        Close();
    }

    private void EffectsStudioWindow_Closed(object sender, WindowEventArgs args)
    {
        previewTimer.Stop();
    }
}
