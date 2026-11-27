using System;
using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Core.Audio;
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

public sealed partial class AudioStudioWindow : Window
{
    private sealed record AdvancedParamDef(
        string Label,
        double Min,
        double Max,
        double Step,
        string Format,
        Func<AudioReactiveSettings, double> Get,
        Action<AudioReactiveSettings, double> Set);

    private static readonly AdvancedParamDef[] AdvancedParamDefs =
    {
        new("Czułość sygnału (Sensitivity)", 0.25, 3.0, 0.05, "F2", s => s.Sensitivity, (s, v) => s.Sensitivity = (float)v),
        new("Próg detekcji beatu", 0.05, 0.60, 0.01, "F2", s => s.BeatThreshold, (s, v) => s.BeatThreshold = (float)v),
        new("Wygaszanie impulsów (Decay)", 0.50, 0.99, 0.01, "F2", s => s.Decay, (s, v) => s.Decay = (float)v),
        new("Wzmocnienie poziomu (LevelGain)", 0.25, 3.0, 0.05, "F2", s => s.LevelGain, (s, v) => s.LevelGain = (float)v),
        new("Wzmocnienie basu", 0.0, 3.0, 0.05, "F2", s => s.BassGain, (s, v) => s.BassGain = (float)v),
        new("Wzmocnienie średnich", 0.0, 3.0, 0.05, "F2", s => s.MidGain, (s, v) => s.MidGain = (float)v),
        new("Wzmocnienie wysokich", 0.0, 3.0, 0.05, "F2", s => s.TrebleGain, (s, v) => s.TrebleGain = (float)v),
        new("Granica bas / średnie (Hz)", 60, 600, 10, "F0", s => s.BassMaxHz, (s, v) => s.BassMaxHz = (int)Math.Round(v)),
        new("Granica średnie / wysokie (Hz)", 800, 8000, 100, "F0", s => s.MidMaxHz, (s, v) => s.MidMaxHz = (int)Math.Round(v)),
        new("Attack (ms)", 0, 400, 5, "F0", s => s.AttackMs, (s, v) => s.AttackMs = (int)Math.Round(v)),
        new("Release (ms)", 0, 2000, 10, "F0", s => s.ReleaseMs, (s, v) => s.ReleaseMs = (int)Math.Round(v)),
        new("Jasność minimalna (%)", 0, 80, 1, "F0", s => s.MinBrightnessPercent, (s, v) => s.MinBrightnessPercent = (int)Math.Round(v)),
        new("Jasność maksymalna (%)", 10, 100, 1, "F0", s => s.MaxBrightnessPercent, (s, v) => s.MaxBrightnessPercent = (int)Math.Round(v)),
        new("Wygładzenie Fade", 0.0, 0.99, 0.01, "F2", s => s.FadeSmoothing, (s, v) => s.FadeSmoothing = (float)v),
        new("Liczba bloków (Blocks)", 2, 20, 1, "F0", s => s.BlocksCount, (s, v) => s.BlocksCount = (int)Math.Round(v)),
        new("Prędkość tęczy (Wavelength)", 0.0, 1.0, 0.01, "F2", s => s.WavelengthSpeed, (s, v) => s.WavelengthSpeed = (float)v)
    };

    private static readonly Dictionary<AudioReactiveMode, string> ModeDescriptions = new()
    {
        [AudioReactiveMode.VuMeter] = "Cały pasek świeci kolorem głównym, a jasność reaguje na ogólną głośność.",
        [AudioReactiveMode.SpectrumBar] = "Oś częstotliwości: od basu na początku paska do wysokich tonów na końcu.",
        [AudioReactiveMode.BeatPulse] = "Wyraźny błysk w rytm uderzeń basu z płynnym wygaszaniem.",
        [AudioReactiveMode.Energy] = "Jasność i kolor płynnie przechodzą między kolorem dodatkowym a głównym.",
        [AudioReactiveMode.Wave] = "Fala koloru przesuwa się po pasku na każde uderzenie rytmu.",
        [AudioReactiveMode.BassStrobe] = "Ostry stroboskopowy błysk wyłącznie przy wykryciu uderzenia basu.",
        [AudioReactiveMode.MultiColorSpectrum] = "Pasek podzielony na 3 strefy: Bas, Średnie i Wysokie w osobnych kolorach.",
        [AudioReactiveMode.Bar] = "Wskaźnik słupkowy głośności ze szczytową kropką opadającą w dół.",
        [AudioReactiveMode.Scroll] = "Każde uderzenie rytmu wysyła kolorowy impuls biegnący wzdłuż paska.",
        [AudioReactiveMode.Fade] = "Miękkie, spokojne oddychanie światłem bez gwałtownych skoków.",
        [AudioReactiveMode.Blocks] = "Losowe bloki kolorów zmieniające układ przy każdym beacie.",
        [AudioReactiveMode.Wavelength] = "Płynąca tęcza przyspieszająca wraz ze wzrostem głośności.",
        [AudioReactiveMode.CenterPulse] = "Symetryczny pierścień rozbłysku rozchodzący się przy uderzeniach rytmu.",
        [AudioReactiveMode.VuRainbow] = "Klasyczny tęczowy wskaźnik poziomu głośności z opadającym szczytem.",
        [AudioReactiveMode.FireBeats] = "Płomienie i żar, których wysokość i intensywność reaguje na bas.",
        [AudioReactiveMode.SparkleAudio] = "Iskrzące rozbłyski napędzane wysokimi tonami i uderzeniami rytmu.",
        [AudioReactiveMode.EqualizerBands] = "8 wyraźnych pasm korektora graficznego od basu po wysokie tony.",
        [AudioReactiveMode.MeteorAudio] = "Świecący meteor przyspieszający wraz z głośnością i beatem.",
        [AudioReactiveMode.DualBandClash] = "Bas i wysokie tony napływają z przeciwnych stron i spotykają się na pasku.",
        [AudioReactiveMode.PlasmaAudio] = "Organiczne fale kolorów falujące w rytm muzyki.",
        [AudioReactiveMode.ClassicVu] = "Klasyczny wskaźnik VU (Zielony → Żółty → Czerwony lub własne kolory Start/Środek/Szczyt)."
    };

    private readonly MainWindow ownerWindow;
    private readonly AmbilightSettings settings;
    private readonly Action? onUpdatedCallback;
    private readonly DispatcherQueueTimer uiTimer;
    private readonly List<(AdvancedParamDef Def, Slider Slider, TextBlock Text)> advancedControls = new();

    private readonly int ledCount;
    private AudioReactiveMode workingMode;
    private readonly AudioReactiveSettings workingSettings;

    // Lokalny fallback capture/analizator gdy główny silnik Audio Reactive nie jest uruchomiony
    private AudioCaptureService? localCapture;
    private AudioAnalyzer? localAnalyzer;
    private AudioReactiveEffectGenerator? localGenerator;
    private readonly object localFrameLock = new();
    private AudioSpectrumFrame localSpectrum = AudioSpectrumFrame.Silence(AudioAnalyzer.SpectrumBinCount);

    private AudioSpectrumFrame latestDisplayFrame = AudioSpectrumFrame.Silence(AudioAnalyzer.SpectrumBinCount);
    private RgbColor[] latestDisplayLeds = Array.Empty<RgbColor>();
    private DateTime lastBeatVisualAt = DateTime.MinValue;

    // Auto-kalibracja (3 s)
    private bool isCalibrating;
    private DateTime calibrationStartedAt;
    private readonly List<AudioSpectrumFrame> calibrationSamples = new();

    private bool isSyncingUi = true;
    private bool isDraggingCenterMarker;

    public AudioStudioWindow(MainWindow owner, Action? onUpdated = null)
    {
        InitializeComponent();
        Title = "Ambilight Engine — Audio Studio";

        ownerWindow = owner;
        settings = owner.Settings;
        onUpdatedCallback = onUpdated;

        ledCount = settings.UseCustomZoneLayout
            ? Math.Max(12, settings.TopLedCount + settings.BottomLedCount + settings.LeftLedCount + settings.RightLedCount)
            : Math.Max(12, settings.LedCount);

        workingMode = settings.AudioReactiveMode;
        workingSettings = settings.AudioReactiveSettings ?? new AudioReactiveSettings();
        settings.AudioReactiveSettings = workingSettings;

        SetWindowSize(1240, 820);
        BuildScenarioButtons();
        BuildAdvancedSliders();

        LiveWledPreviewToggle.IsOn = ownerWindow.EngineHost.IsAudioReactiveModeActive;
        SyncUiFromSettings();

        uiTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        uiTimer.Interval = TimeSpan.FromMilliseconds(33);
        uiTimer.Tick += UiTimer_Tick;
        uiTimer.Start();

        Closed += AudioStudioWindow_Closed;
    }

    private void SetWindowSize(int width, int height)
    {
        try
        {
            IntPtr hWnd = WindowNative.GetWindowHandle(this);
            Microsoft.UI.WindowId windowId = Win32Interop.GetWindowIdFromWindow(hWnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);
            appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
        }
        catch
        {
        }
    }

    private void BuildScenarioButtons()
    {
        ScenarioButtonsPanel.Children.Clear();
        foreach (AudioScenarioProfile profile in AudioStudioHelpers.GetBuiltInScenarios())
        {
            var btn = new Button
            {
                Content = profile.Title,
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11
            };
            ToolTipService.SetToolTip(btn, profile.Subtitle);
            btn.Click += (_, _) =>
            {
                workingMode = profile.Mode;
                profile.ApplyPreset(workingSettings);
                ScenarioHintText.Text = $"Aktywny scenariusz: {profile.Title} — {profile.Subtitle}";
                SyncUiFromSettings();
                PushChangesToEngine();
            };
            ScenarioButtonsPanel.Children.Add(btn);
        }
    }

    private void BuildAdvancedSliders()
    {
        AdvancedParamsHost.Children.Clear();
        advancedControls.Clear();

        foreach (AdvancedParamDef def in AdvancedParamDefs)
        {
            var valText = new TextBlock
            {
                Foreground = new SolidColorBrush(Colors.White),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };

            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock
            {
                Text = def.Label,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 203, 213, 225)),
                FontSize = 11
            };
            Grid.SetColumn(label, 0);
            Grid.SetColumn(valText, 1);
            header.Children.Add(label);
            header.Children.Add(valText);

            var slider = new Slider
            {
                Minimum = def.Min,
                Maximum = def.Max,
                StepFrequency = def.Step,
                Value = Math.Clamp(def.Get(workingSettings), def.Min, def.Max)
            };

            slider.ValueChanged += (_, e) =>
            {
                valText.Text = e.NewValue.ToString(def.Format);
                if (isSyncingUi) return;

                def.Set(workingSettings, e.NewValue);
                SyncMacroSlidersOnly();
                PushChangesToEngine();
            };

            var stack = new StackPanel { Spacing = 2, Children = { header, slider } };
            AdvancedParamsHost.Children.Add(stack);
            advancedControls.Add((def, slider, valText));
        }
    }

    private void SyncUiFromSettings()
    {
        isSyncingUi = true;
        try
        {
            AudioModeComboBox.SelectedIndex = Math.Clamp((int)workingMode, 0, 20);
            AudioModeDescriptionText.Text = ModeDescriptions.TryGetValue(workingMode, out string? desc) ? desc : string.Empty;

            AudioDirectionComboBox.SelectedIndex = Math.Clamp((int)workingSettings.Direction, 0, 3);
            SegmentCountSlider.Value = Math.Clamp(workingSettings.SegmentCount, 1, 8);
            SegmentCountValueText.Text = $"{(int)SegmentCountSlider.Value}×";
            StripOffsetSlider.Value = Math.Clamp(workingSettings.StripOffsetPercent, 0, 100);
            StripOffsetValueText.Text = $"{(int)StripOffsetSlider.Value}%";

            SyncColorPickers();
            SyncMacroSlidersOnly();

            foreach ((AdvancedParamDef def, Slider slider, TextBlock text) in advancedControls)
            {
                double val = Math.Clamp(def.Get(workingSettings), def.Min, def.Max);
                slider.Value = val;
                text.Text = val.ToString(def.Format);
            }
        }
        finally
        {
            isSyncingUi = false;
        }
    }

    private void SyncMacroSlidersOnly()
    {
        bool prev = isSyncingUi;
        isSyncingUi = true;
        try
        {
            (double reaction, double punch, double bassFocus) = AudioStudioHelpers.ExtractMacroSliders(workingSettings);
            MacroReactionSlider.Value = reaction;
            MacroReactionValueText.Text = $"{(int)reaction}%";
            MacroPunchSlider.Value = punch;
            MacroPunchValueText.Text = $"{(int)punch}%";
            MacroBassSlider.Value = bassFocus;
            MacroBassValueText.Text = $"{(int)bassFocus}%";
        }
        finally
        {
            isSyncingUi = prev;
        }
    }

    private void SyncColorPickers()
    {
        SetColorButton(PrimaryColorButton, PrimaryColorPicker, workingSettings.PrimaryColorR, workingSettings.PrimaryColorG, workingSettings.PrimaryColorB);
        SetColorButton(SecondaryColorButton, SecondaryColorPicker, workingSettings.SecondaryColorR, workingSettings.SecondaryColorG, workingSettings.SecondaryColorB);
        SetColorButton(BassColorButton, BassColorPicker, workingSettings.BassColorR, workingSettings.BassColorG, workingSettings.BassColorB);
        SetColorButton(MidColorButton, MidColorPicker, workingSettings.MidColorR, workingSettings.MidColorG, workingSettings.MidColorB);
        SetColorButton(TrebleColorButton, TrebleColorPicker, workingSettings.TrebleColorR, workingSettings.TrebleColorG, workingSettings.TrebleColorB);
        SetColorButton(VuStartColorButton, VuStartColorPicker, workingSettings.VuStartColorR, workingSettings.VuStartColorG, workingSettings.VuStartColorB);
        SetColorButton(VuMidColorButton, VuMidColorPicker, workingSettings.VuMidColorR, workingSettings.VuMidColorG, workingSettings.VuMidColorB);
        SetColorButton(VuPeakColorButton, VuPeakColorPicker, workingSettings.VuPeakColorR, workingSettings.VuPeakColorG, workingSettings.VuPeakColorB);
    }

    private static void SetColorButton(Button button, ColorPicker picker, byte r, byte g, byte b)
    {
        Color color = Color.FromArgb(255, r, g, b);
        picker.Color = color;
        button.Background = new SolidColorBrush(color);
    }

    private void EnsureLocalAudioMonitorRunning()
    {
        if (localCapture is not null) return;

        try
        {
            localAnalyzer = new AudioAnalyzer();
            localAnalyzer.FrameAnalyzed += analyzed =>
            {
                lock (localFrameLock)
                {
                    localSpectrum = analyzed;
                }
            };
            localGenerator = new AudioReactiveEffectGenerator(ledCount);
            localCapture = new AudioCaptureService();
            localCapture.SamplesAvailable += (samples, count, format) =>
            {
                localAnalyzer.SetLiveParameters(workingSettings);
                localAnalyzer.OnSamplesAvailable(samples, count, format);
            };
            localCapture.Start();
        }
        catch
        {
            // Jeśli brak urządzenia audio w systemie, pozostaje cisza bez przerywania okna
        }
    }

    private void StopLocalAudioMonitor()
    {
        if (localCapture is null) return;
        try
        {
            localCapture.Stop();
            localCapture.Dispose();
        }
        catch { }
        localCapture = null;
    }

    private void UiTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        var hostSnapshot = ownerWindow.EngineHost.GetLatestAudioTelemetrySnapshot();
        if (hostSnapshot is { } snap)
        {
            StopLocalAudioMonitor();
            latestDisplayFrame = snap.Frame;
            latestDisplayLeds = snap.LedColors;
        }
        else
        {
            EnsureLocalAudioMonitorRunning();
            AudioSpectrumFrame frame;
            lock (localFrameLock)
            {
                frame = localSpectrum;
            }
            latestDisplayFrame = frame;
            localGenerator ??= new AudioReactiveEffectGenerator(ledCount);
            latestDisplayLeds = localGenerator.GenerateFrame(frame, workingMode, workingSettings);
        }

        if (latestDisplayFrame.BeatDetected)
        {
            lastBeatVisualAt = DateTime.UtcNow;
        }

        bool beatLit = (DateTime.UtcNow - lastBeatVisualAt).TotalMilliseconds < 140;
        BeatBadgeBorder.Background = new SolidColorBrush(beatLit ? Color.FromArgb(255, 239, 68, 68) : Color.FromArgb(34, 255, 255, 255));
        BeatBadgeText.Foreground = new SolidColorBrush(beatLit ? Colors.White : Color.FromArgb(255, 148, 163, 184));

        if (isCalibrating)
        {
            calibrationSamples.Add(latestDisplayFrame);
            double elapsedMs = (DateTime.UtcNow - calibrationStartedAt).TotalMilliseconds;
            CalibrationProgressBar.Value = Math.Clamp(elapsedMs / 3000.0 * 100.0, 0, 100);
            if (elapsedMs >= 3000.0)
            {
                FinishAutoCalibration();
            }
        }

        AudioMonitorCanvas.Invalidate();
        StripCenterCanvas.Invalidate();
    }

    private void AudioMonitorCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        float w = (float)sender.ActualWidth;
        float h = (float)sender.ActualHeight;
        if (w < 60f || h < 60f) return;

        CanvasDrawingSession ds = args.DrawingSession;
        float ledStripHeight = 26f;
        float meterAreaH = h - ledStripHeight - 24f;
        float padX = 16f;
        float padTop = 14f;

        // 4 słupki: BAS, ŚREDNIE, WYSOKIE, GŁOŚNOŚĆ (RMS)
        (string Label, float Value, Color BarColor, bool ShowBeatThreshold)[] bars =
        {
            ("BAS", Math.Clamp(latestDisplayFrame.Bass, 0f, 1f), Color.FromArgb(255, 244, 63, 94), true),
            ("ŚREDNIE", Math.Clamp(latestDisplayFrame.Mid, 0f, 1f), Color.FromArgb(255, 59, 130, 246), false),
            ("WYSOKIE", Math.Clamp(latestDisplayFrame.Treble, 0f, 1f), Color.FromArgb(255, 34, 211, 238), false),
            ("GŁOŚNOŚĆ", Math.Clamp(latestDisplayFrame.Rms, 0f, 1f), Color.FromArgb(255, 16, 185, 129), false)
        };

        float colW = (w - padX * 2f) / bars.Length;
        float barW = Math.Min(68f, colW * 0.56f);
        float maxBarH = Math.Max(30f, meterAreaH - padTop - 22f);

        for (int i = 0; i < bars.Length; i++)
        {
            float cx = padX + colW * i + colW * 0.5f;
            float left = cx - barW * 0.5f;
            float bottom = padTop + maxBarH;

            ds.FillRoundedRectangle(new Rect(left, padTop, barW, maxBarH), 6, 6, Color.FromArgb(30, 255, 255, 255));
            float fillH = Math.Max(3f, maxBarH * bars[i].Value);
            ds.FillRoundedRectangle(new Rect(left, bottom - fillH, barW, fillH), 6, 6, bars[i].BarColor);

            if (bars[i].ShowBeatThreshold)
            {
                float thrY = bottom - maxBarH * Math.Clamp(workingSettings.BeatThreshold, 0.05f, 0.95f);
                ds.DrawLine(left - 5f, thrY, left + barW + 5f, thrY, Color.FromArgb(235, 250, 204, 21), 2f);
            }

            ds.DrawText(bars[i].Label, cx, bottom + 4f, Color.FromArgb(215, 203, 213, 225),
                new Microsoft.Graphics.Canvas.Text.CanvasTextFormat
                {
                    FontSize = 10.5f,
                    HorizontalAlignment = Microsoft.Graphics.Canvas.Text.CanvasHorizontalAlignment.Center
                });
        }

        // Mini-pasek LED na żywo u dołu płótna
        float stripY = h - ledStripHeight + 2f;
        int n = latestDisplayLeds.Length > 0 ? latestDisplayLeds.Length : 24;
        float stepX = (w - padX * 2f) / n;
        float dotR = Math.Clamp(stepX * 0.36f, 2.5f, 7.5f);

        for (int i = 0; i < n; i++)
        {
            RgbColor c = i < latestDisplayLeds.Length ? latestDisplayLeds[i] : default;
            float x = padX + stepX * i + stepX * 0.5f;
            float y = stripY + ledStripHeight * 0.45f;
            ds.FillCircle(x, y, dotR * 1.6f, Color.FromArgb(55, c.R, c.G, c.B));
            ds.FillCircle(x, y, dotR, Color.FromArgb(255, c.R, c.G, c.B));
        }
    }

    private void AutoCalibrateButton_Click(object sender, RoutedEventArgs e)
    {
        if (isCalibrating) return;

        isCalibrating = true;
        calibrationSamples.Clear();
        calibrationStartedAt = DateTime.UtcNow;
        AutoCalibrateButton.IsEnabled = false;
        CalibrationProgressBar.Visibility = Visibility.Visible;
        CalibrationProgressBar.Value = 0;
        CalibrationStatusText.Text = "Słucham muzyki przez 3 sekundy... nie zatrzymuj odtwarzania.";
    }

    private void FinishAutoCalibration()
    {
        isCalibrating = false;
        AutoCalibrateButton.IsEnabled = true;
        CalibrationProgressBar.Visibility = Visibility.Collapsed;

        (float sens, float gain, float beatThr) = AudioStudioHelpers.ComputeAutoCalibration(calibrationSamples, workingSettings.Sensitivity);
        workingSettings.Sensitivity = sens;
        workingSettings.LevelGain = gain;
        workingSettings.BeatThreshold = beatThr;

        CalibrationStatusText.Text = $"Gotowe! Czułość: {sens:F2}, Wzmocnienie: {gain:F2}, Próg beatu: {beatThr:F2}.";
        SyncUiFromSettings();
        PushChangesToEngine();
    }

    private void PushChangesToEngine()
    {
        settings.AudioReactiveMode = workingMode;
        settings.AudioReactiveSettings = workingSettings;

        if (LiveWledPreviewToggle.IsOn)
        {
            if (ownerWindow.EngineHost.IsAudioReactiveModeActive)
            {
                ownerWindow.EngineHost.UpdateAudioReactiveParameters(workingMode, workingSettings);
            }
            else
            {
                _ = ownerWindow.EngineHost.ApplyAudioReactiveModeAsync(workingMode, workingSettings);
            }
        }

        onUpdatedCallback?.Invoke();
    }

    private void LiveWledPreviewToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingUi) return;
        if (LiveWledPreviewToggle.IsOn)
        {
            PushChangesToEngine();
        }
    }

    private void ColorPaletteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;

        AudioStudioHelpers.ApplyColorPalette(workingSettings, tag);
        SyncUiFromSettings();
        PushChangesToEngine();
    }

    private void ManualColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (isSyncingUi) return;

        Color c = args.NewColor;
        if (sender == PrimaryColorPicker)
        {
            workingSettings.PrimaryColorR = c.R;
            workingSettings.PrimaryColorG = c.G;
            workingSettings.PrimaryColorB = c.B;
            PrimaryColorButton.Background = new SolidColorBrush(c);
        }
        else if (sender == SecondaryColorPicker)
        {
            workingSettings.SecondaryColorR = c.R;
            workingSettings.SecondaryColorG = c.G;
            workingSettings.SecondaryColorB = c.B;
            SecondaryColorButton.Background = new SolidColorBrush(c);
        }
        else if (sender == BassColorPicker)
        {
            workingSettings.BassColorR = c.R;
            workingSettings.BassColorG = c.G;
            workingSettings.BassColorB = c.B;
            BassColorButton.Background = new SolidColorBrush(c);
        }
        else if (sender == MidColorPicker)
        {
            workingSettings.MidColorR = c.R;
            workingSettings.MidColorG = c.G;
            workingSettings.MidColorB = c.B;
            MidColorButton.Background = new SolidColorBrush(c);
        }
        else if (sender == TrebleColorPicker)
        {
            workingSettings.TrebleColorR = c.R;
            workingSettings.TrebleColorG = c.G;
            workingSettings.TrebleColorB = c.B;
            TrebleColorButton.Background = new SolidColorBrush(c);
        }
        else if (sender == VuStartColorPicker)
        {
            workingSettings.VuStartColorR = c.R;
            workingSettings.VuStartColorG = c.G;
            workingSettings.VuStartColorB = c.B;
            VuStartColorButton.Background = new SolidColorBrush(c);
        }
        else if (sender == VuMidColorPicker)
        {
            workingSettings.VuMidColorR = c.R;
            workingSettings.VuMidColorG = c.G;
            workingSettings.VuMidColorB = c.B;
            VuMidColorButton.Background = new SolidColorBrush(c);
        }
        else if (sender == VuPeakColorPicker)
        {
            workingSettings.VuPeakColorR = c.R;
            workingSettings.VuPeakColorG = c.G;
            workingSettings.VuPeakColorB = c.B;
            VuPeakColorButton.Background = new SolidColorBrush(c);
        }

        PushChangesToEngine();
    }

    private void AudioModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingUi) return;

        workingMode = (AudioReactiveMode)Math.Clamp(AudioModeComboBox.SelectedIndex, 0, 20);
        AudioModeDescriptionText.Text = ModeDescriptions.TryGetValue(workingMode, out string? desc) ? desc : string.Empty;
        PushChangesToEngine();
    }

    private void AudioDirectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingUi) return;

        workingSettings.Direction = (AudioEffectDirection)Math.Clamp(AudioDirectionComboBox.SelectedIndex, 0, 3);
        StripCenterCanvas.Invalidate();
        PushChangesToEngine();
    }

    private void SegmentCountSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (SegmentCountValueText is not null)
        {
            SegmentCountValueText.Text = $"{(int)Math.Round(e.NewValue)}×";
        }
        if (isSyncingUi) return;

        workingSettings.SegmentCount = (int)Math.Round(e.NewValue);
        PushChangesToEngine();
    }

    private void StripOffsetSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (StripOffsetValueText is not null)
        {
            StripOffsetValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
        }
        if (isSyncingUi) return;

        workingSettings.StripOffsetPercent = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        StripCenterCanvas.Invalidate();
        PushChangesToEngine();
    }

    private void ResetStripOffsetButton_Click(object sender, RoutedEventArgs e)
    {
        StripOffsetSlider.Value = 0;
    }

    // Bazowe 16% obwodu = środek dołu ekranu odpowiada 0% na suwaku użytkownika.
    private int GetBaseMarkerPercent() => 16;

    private static Point GetPerimeterPointForFraction(double frac, float left, float top, float rectW, float rectH)
    {
        double f = ((frac % 1.0) + 1.0) % 1.0;
        double perimeter = 2.0 * (rectW + rectH);
        double dist = f * perimeter;

        // Lewy dolny róg -> przeciwnie do zegara (dół -> prawa -> góra -> lewa),
        // dzięki czemu 16% obwodu 16:9 wypada dokładnie na środku dolnej krawędzi.
        if (dist < rectW) return new Point(left + dist, top + rectH);
        if (dist < rectW + rectH) return new Point(left + rectW, top + rectH - (dist - rectW));
        if (dist < 2.0 * rectW + rectH) return new Point(left + rectW - (dist - (rectW + rectH)), top);
        return new Point(left, top + (dist - (2.0 * rectW + rectH)));
    }

    private void StripCenterCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        float w = (float)sender.ActualWidth;
        float h = (float)sender.ActualHeight;
        if (w < 60f || h < 60f) return;

        CanvasDrawingSession ds = args.DrawingSession;

        // Ramka monitora 16:9 wyśrodkowana w płótnie
        float padY = 20f;
        float rectH = Math.Max(50f, h - padY * 2f);
        float rectW = Math.Min(w - 40f, rectH * (16f / 9f));
        float left = (w - rectW) * 0.5f;
        float top = (h - rectH) * 0.5f;

        ds.FillRoundedRectangle(new Rect(left + 12f, top + 12f, Math.Max(20f, rectW - 24f), Math.Max(20f, rectH - 24f)),
            8, 8, Color.FromArgb(255, 20, 25, 36));
        ds.DrawRoundedRectangle(new Rect(left + 12f, top + 12f, Math.Max(20f, rectW - 24f), Math.Max(20f, rectH - 24f)),
            8, 8, Color.FromArgb(75, 255, 255, 255), 1.2f);

        ds.DrawText("EKRAN", w * 0.5f, h * 0.5f - 7f, Color.FromArgb(110, 203, 213, 225),
            new Microsoft.Graphics.Canvas.Text.CanvasTextFormat
            {
                FontSize = 11f,
                HorizontalAlignment = Microsoft.Graphics.Canvas.Text.CanvasHorizontalAlignment.Center
            });

        // Diody LED wokół ekranu na żywo
        int n = latestDisplayLeds.Length > 0 ? latestDisplayLeds.Length : ledCount;
        float dotR = Math.Clamp(220f / Math.Max(16, n), 3.0f, 6.0f);
        for (int i = 0; i < n; i++)
        {
            Point pt = GetPerimeterPointForFraction(i / (double)n, left, top, rectW, rectH);
            RgbColor c = i < latestDisplayLeds.Length ? latestDisplayLeds[i] : default;
            ds.FillCircle((float)pt.X, (float)pt.Y, dotR * 1.6f, Color.FromArgb(50, c.R, c.G, c.B));
            ds.FillCircle((float)pt.X, (float)pt.Y, dotR, Color.FromArgb(255, c.R, c.G, c.B));
        }

        // Wyraźny znacznik środka / startu na obwodzie
        int markerPercent = (GetBaseMarkerPercent() + workingSettings.StripOffsetPercent) % 100;
        Point markerPt = GetPerimeterPointForFraction(markerPercent / 100.0, left, top, rectW, rectH);
        string markerLabel = workingSettings.Direction is AudioEffectDirection.MirrorCenter or AudioEffectDirection.MirrorEdges
            ? "ŚRODEK"
            : "START";

        ds.FillCircle((float)markerPt.X, (float)markerPt.Y, 9.5f, Color.FromArgb(245, 250, 204, 21));
        ds.DrawCircle((float)markerPt.X, (float)markerPt.Y, 9.5f, Colors.White, 2f);
        float labelY = markerPt.Y > top + rectH * 0.5f ? (float)markerPt.Y + 11f : (float)markerPt.Y - 22f;
        ds.DrawText(markerLabel, (float)markerPt.X, labelY, Color.FromArgb(255, 253, 224, 71),
            new Microsoft.Graphics.Canvas.Text.CanvasTextFormat
            {
                FontSize = 10f,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                HorizontalAlignment = Microsoft.Graphics.Canvas.Text.CanvasHorizontalAlignment.Center
            });
    }

    private void StripCenterCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        isDraggingCenterMarker = true;
        StripCenterCanvas.CapturePointer(e.Pointer);
        UpdateStripOffsetFromPoint(e.GetCurrentPoint(StripCenterCanvas).Position);
    }

    private void StripCenterCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!isDraggingCenterMarker) return;
        UpdateStripOffsetFromPoint(e.GetCurrentPoint(StripCenterCanvas).Position);
    }

    private void StripCenterCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!isDraggingCenterMarker) return;
        isDraggingCenterMarker = false;
        StripCenterCanvas.ReleasePointerCaptures();
    }

    private void UpdateStripOffsetFromPoint(Point pt)
    {
        float w = (float)StripCenterCanvas.ActualWidth;
        float h = (float)StripCenterCanvas.ActualHeight;
        if (w < 60f || h < 60f) return;

        float padY = 20f;
        float rectH = Math.Max(50f, h - padY * 2f);
        float rectW = Math.Min(w - 40f, rectH * (16f / 9f));
        float left = (w - rectW) * 0.5f;
        float top = (h - rectH) * 0.5f;

        int bestPercent = 0;
        double bestDistSq = double.MaxValue;
        for (int p = 0; p < 100; p++)
        {
            Point candidate = GetPerimeterPointForFraction(p / 100.0, left, top, rectW, rectH);
            double dx = candidate.X - pt.X;
            double dy = candidate.Y - pt.Y;
            double dSq = dx * dx + dy * dy;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestPercent = p;
            }
        }

        int newOffset = ((bestPercent - GetBaseMarkerPercent()) % 100 + 100) % 100;
        StripOffsetSlider.Value = newOffset;
    }

    private void MacroSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (MacroReactionValueText is not null && MacroReactionSlider is not null)
            MacroReactionValueText.Text = $"{(int)Math.Round(MacroReactionSlider.Value)}%";
        if (MacroPunchValueText is not null && MacroPunchSlider is not null)
            MacroPunchValueText.Text = $"{(int)Math.Round(MacroPunchSlider.Value)}%";
        if (MacroBassValueText is not null && MacroBassSlider is not null)
            MacroBassValueText.Text = $"{(int)Math.Round(MacroBassSlider.Value)}%";

        if (isSyncingUi) return;

        AudioStudioHelpers.ApplyMacroSliders(
            workingSettings,
            MacroReactionSlider!.Value,
            MacroPunchSlider!.Value,
            MacroBassSlider!.Value);

        // Odśwież zaawansowane suwaki bez nadpisywania makro
        isSyncingUi = true;
        try
        {
            foreach ((AdvancedParamDef def, Slider slider, TextBlock text) in advancedControls)
            {
                double val = Math.Clamp(def.Get(workingSettings), def.Min, def.Max);
                slider.Value = val;
                text.Text = val.ToString(def.Format);
            }
        }
        finally
        {
            isSyncingUi = false;
        }

        PushChangesToEngine();
    }

    private async void SaveAsPresetButton_Click(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox
        {
            PlaceholderText = "Np. Moje EDM, Chill Wieczór",
            Text = $"Audio {workingMode}"
        };

        var dialog = new ContentDialog
        {
            Title = "Zapisz ustawienia jako preset Audio",
            Content = nameBox,
            PrimaryButtonText = "Zapisz",
            CloseButtonText = "Anuluj",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        string name = string.IsNullOrWhiteSpace(nameBox.Text) ? $"Audio {workingMode}" : nameBox.Text.Trim();
        settings.AudioPresets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        settings.AudioPresets.Add(new AudioReactivePreset
        {
            Name = name,
            Mode = workingMode,
            Settings = new AudioReactiveSettings
            {
                Sensitivity = workingSettings.Sensitivity,
                Decay = workingSettings.Decay,
                BeatThreshold = workingSettings.BeatThreshold,
                PrimaryColorR = workingSettings.PrimaryColorR,
                PrimaryColorG = workingSettings.PrimaryColorG,
                PrimaryColorB = workingSettings.PrimaryColorB,
                SecondaryColorR = workingSettings.SecondaryColorR,
                SecondaryColorG = workingSettings.SecondaryColorG,
                SecondaryColorB = workingSettings.SecondaryColorB,
                BassColorR = workingSettings.BassColorR,
                BassColorG = workingSettings.BassColorG,
                BassColorB = workingSettings.BassColorB,
                MidColorR = workingSettings.MidColorR,
                MidColorG = workingSettings.MidColorG,
                MidColorB = workingSettings.MidColorB,
                TrebleColorR = workingSettings.TrebleColorR,
                TrebleColorG = workingSettings.TrebleColorG,
                TrebleColorB = workingSettings.TrebleColorB,
                WavelengthSpeed = workingSettings.WavelengthSpeed,
                BlocksCount = workingSettings.BlocksCount,
                FadeSmoothing = workingSettings.FadeSmoothing,
                BassGain = workingSettings.BassGain,
                MidGain = workingSettings.MidGain,
                TrebleGain = workingSettings.TrebleGain,
                BassMaxHz = workingSettings.BassMaxHz,
                MidMaxHz = workingSettings.MidMaxHz,
                LevelGain = workingSettings.LevelGain,
                AttackMs = workingSettings.AttackMs,
                ReleaseMs = workingSettings.ReleaseMs,
                Direction = workingSettings.Direction,
                SegmentCount = workingSettings.SegmentCount,
                MinBrightnessPercent = workingSettings.MinBrightnessPercent,
                MaxBrightnessPercent = workingSettings.MaxBrightnessPercent
            }
        });

        onUpdatedCallback?.Invoke();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        PushChangesToEngine();
        Close();
    }

    private void AudioStudioWindow_Closed(object sender, WindowEventArgs args)
    {
        uiTimer.Stop();
        StopLocalAudioMonitor();
        onUpdatedCallback?.Invoke();
    }
}
