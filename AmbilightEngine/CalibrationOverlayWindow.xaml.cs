using System;
using System.Globalization;
using System.Runtime.InteropServices;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.SystemState;
using AmbilightEngine.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI;
using WinRT.Interop;

namespace AmbilightEngine;

public sealed partial class CalibrationOverlayWindow : Window
{
    private enum VerifySource { White, Desktop, Video, Rainbow }

    private const string LocalVideoPath = @"C:\AmbilightAssets\calibration_demo.mp4";

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private readonly MainWindow ownerWindow;
    private readonly AmbilightSettings settings;
    private readonly ISettingsApplyService settingsApplyService;

    private VerifySource currentSource = VerifySource.White;
    private Color currentSwatchColor = Colors.White;
    private bool isInitializing = true;
    private bool isPanelVisible;
    private DesktopPeekWindow? peekAnchor;
    private MediaPlayer? mediaPlayer;

    // Zakładka 1: Biel 100% (Gain) i Szarość 50% (Gamma per kanał - 1.0^p == 1.0, nie zmienia bieli!)
    private double sessionGainR, sessionGammaR, sessionOffsetR;
    private double sessionGainG, sessionGammaG, sessionOffsetG;
    private double sessionGainB, sessionGammaB, sessionOffsetB;

    // Zakładka 2: 6-osiowa korekcja kolorów HSV (nie zmienia bieli ani szarości!)
    private double sessionRedHue, sessionRedSat;
    private double sessionYellowHue, sessionYellowSat;
    private double sessionGreenHue, sessionGreenSat;
    private double sessionCyanHue, sessionCyanSat;
    private double sessionBlueHue, sessionBlueSat;
    private double sessionMagentaHue, sessionMagentaSat;

    // Zakładka 3: Globalna Gamma i krzywa WS2812
    private double sessionGlobalGamma;
    private bool sessionUseWs2812Curve;

    public CalibrationOverlayWindow(MainWindow owner)
    {
        InitializeComponent();
        isInitializing = true;

        ownerWindow = owner;
        settings = owner.Settings;
        settingsApplyService = owner.SettingsApplyService;

        // Czyścimy pozostałości surowej macierzy 3x3, która mogła zażółcać szarości.
        ResetLegacyColorMatrixToIdentity();

        sessionGainR = settings.ChannelGainR; sessionGammaR = settings.ChannelGammaR; sessionOffsetR = settings.ChannelOffsetR;
        sessionGainG = settings.ChannelGainG; sessionGammaG = settings.ChannelGammaG; sessionOffsetG = settings.ChannelOffsetG;
        sessionGainB = settings.ChannelGainB; sessionGammaB = settings.ChannelGammaB; sessionOffsetB = settings.ChannelOffsetB;

        sessionRedHue = settings.SixAxisRedHue; sessionRedSat = settings.SixAxisRedSat;
        sessionYellowHue = settings.SixAxisYellowHue; sessionYellowSat = settings.SixAxisYellowSat;
        sessionGreenHue = settings.SixAxisGreenHue; sessionGreenSat = settings.SixAxisGreenSat;
        sessionCyanHue = settings.SixAxisCyanHue; sessionCyanSat = settings.SixAxisCyanSat;
        sessionBlueHue = settings.SixAxisBlueHue; sessionBlueSat = settings.SixAxisBlueSat;
        sessionMagentaHue = settings.SixAxisMagentaHue; sessionMagentaSat = settings.SixAxisMagentaSat;

        sessionGlobalGamma = settings.DefaultProfile?.GammaValue ?? 2.2;
        sessionUseWs2812Curve = settings.UseWs2812CurveCompensation;

        // Domyślnie włączamy czysty tor referencyjny (6500K, nasycenie 1.0) na czas kalibracji.
        ownerWindow.EngineHost.SetCalibrationSceneBypass(true);

        LoadSlidersFromSession();
        BuildRainbowGradient();

        ColorSwatch.Background = new SolidColorBrush(Colors.White);

        Activated += CalibrationOverlayWindow_Activated;
        Closed += CalibrationOverlayWindow_Closed;
        RootGrid.KeyDown += RootGrid_KeyDown;

        PreventIdleSleep();
    }

    private void ResetLegacyColorMatrixToIdentity()
    {
        settings.ColorMatrixRR = 1.0; settings.ColorMatrixRG = 0.0; settings.ColorMatrixRB = 0.0;
        settings.ColorMatrixGR = 0.0; settings.ColorMatrixGG = 1.0; settings.ColorMatrixGB = 0.0;
        settings.ColorMatrixBR = 0.0; settings.ColorMatrixBG = 0.0; settings.ColorMatrixBB = 1.0;
    }

    private void PreventIdleSleep() => SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
    private void RestoreNormalIdleBehavior() => SetThreadExecutionState(ES_CONTINUOUS);

    private async void CalibrationOverlayWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        Activated -= CalibrationOverlayWindow_Activated;
        await System.Threading.Tasks.Task.Delay(50);
        MoveToCapturedMonitorAndGoFullScreen();
        isInitializing = false;
        ShowWelcome();
        RootGrid.Focus(FocusState.Programmatic);
    }

    private void MoveToCapturedMonitorAndGoFullScreen()
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            IntPtr ownerHwnd = WindowNative.GetWindowHandle(ownerWindow);

            IntPtr targetMonitor = IntPtr.Zero;
            if (!string.IsNullOrWhiteSpace(settings.SelectedMonitorDeviceId))
            {
                targetMonitor = MonitorCaptureHelper.FindMonitorHandleByDeviceName(settings.SelectedMonitorDeviceId);
            }
            if (targetMonitor == IntPtr.Zero)
            {
                targetMonitor = MonitorCaptureHelper.GetPrimaryMonitorHandle(ownerHwnd);
            }

            Microsoft.UI.WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);

            DisplayArea? targetDisplayArea = null;
            foreach (var displayArea in DisplayArea.FindAll())
            {
                if (displayArea.DisplayId.Value == unchecked((ulong)targetMonitor.ToInt64()))
                {
                    targetDisplayArea = displayArea;
                    break;
                }
            }
            targetDisplayArea ??= DisplayArea.Primary;

            appWindow.MoveAndResize(targetDisplayArea.WorkArea);
            appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        catch (Exception)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
    }

    private void ShowWelcome()
    {
        WelcomePanel.Visibility = Visibility.Visible;
        MainPanel.Visibility = Visibility.Collapsed;
        ExpandHintButton.Visibility = Visibility.Collapsed;
        ColorSwatch.Visibility = Visibility.Visible;
        ColorSwatch.Background = new SolidColorBrush(Color.FromArgb(255, 20, 20, 20));
        RainbowSwatch.Visibility = Visibility.Collapsed;
        StopVideoPlayback();
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        WelcomePanel.Visibility = Visibility.Collapsed;
        currentSwatchColor = Colors.White;
        ShowPanel();
        ApplyVerifySource(currentSource);
        ApplyLivePreview();
    }

    private void ToggleDrawer_Click(object sender, RoutedEventArgs e)
    {
        if (isPanelVisible) HidePanel(); else ShowPanel();
    }

    private void ShowPanel()
    {
        isPanelVisible = true;
        MainPanel.Visibility = Visibility.Visible;
        ExpandHintButton.Visibility = Visibility.Collapsed;
    }

    private void HidePanel()
    {
        isPanelVisible = false;
        MainPanel.Visibility = Visibility.Collapsed;
        ExpandHintButton.Visibility = Visibility.Visible;
    }

    // ── Przełączanie zakładek ────────────────────────────────────────────────

    private void TabButton_Click(object sender, RoutedEventArgs e)
    {
        bool t1 = ReferenceEquals(sender, TabWhiteGrayButton);
        bool t2 = ReferenceEquals(sender, TabSixColorsButton);
        bool t3 = ReferenceEquals(sender, TabGammaWledButton);

        TabWhiteGrayPanel.Visibility = t1 ? Visibility.Visible : Visibility.Collapsed;
        TabSixColorsPanel.Visibility = t2 ? Visibility.Visible : Visibility.Collapsed;
        TabGammaWledPanel.Visibility = t3 ? Visibility.Visible : Visibility.Collapsed;

        Style accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        Style def = (Style)Application.Current.Resources["DefaultButtonStyle"];
        TabWhiteGrayButton.Style = t1 ? accent : def;
        TabSixColorsButton.Style = t2 ? accent : def;
        TabGammaWledButton.Style = t3 ? accent : def;
    }

    // ── Plansze testowe i tor referencyjny ───────────────────────────────────

    private void SwatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string rgbTag) return;

        string[] parts = rgbTag.Split(',');
        if (parts.Length == 3 &&
            byte.TryParse(parts[0], out byte r) &&
            byte.TryParse(parts[1], out byte g) &&
            byte.TryParse(parts[2], out byte b))
        {
            currentSwatchColor = Color.FromArgb(255, r, g, b);
            if (currentSource != VerifySource.White)
            {
                SourceWhiteRadio.IsChecked = true;
            }
            else
            {
                ColorSwatch.Background = new SolidColorBrush(currentSwatchColor);
            }
        }
    }

    private void PreviewWithProfileCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (isInitializing) return;

        bool withProfile = PreviewWithProfileCheckBox.IsChecked == true;
        ownerWindow.EngineHost.SetCalibrationSceneBypass(!withProfile);
        BypassStatusText.Text = withProfile
            ? $"Podgląd z aktywnym profilem ({ownerWindow.EngineHost.CurrentProfileName})"
            : "Tor referencyjny: czysty sygnał 6500K / Nasycenie 1.0 (profil wstrzymany)";
        BypassStatusText.Foreground = new SolidColorBrush(withProfile
            ? Color.FromArgb(255, 253, 224, 71)
            : Color.FromArgb(255, 134, 239, 172));
    }

    // Konwersja między suwakiem Szarości (-50..+50) a wykładnikiem Gamma kanału (0.5..2.0):
    // 0 -> gamma 1.0; +50 -> gamma 2.0 (jaśniejsza szarość); -50 -> gamma 0.5 (ciemniejsza szarość).
    private static double GraySliderToChannelGamma(double sliderValue)
        => Math.Pow(2.0, Math.Clamp(sliderValue, -50.0, 50.0) / 50.0);

    private static double ChannelGammaToGraySlider(double gamma)
        => Math.Clamp(Math.Log2(Math.Clamp(gamma, 0.5, 2.0)) * 50.0, -50.0, 50.0);

    private void LoadSlidersFromSession()
    {
        bool prev = isInitializing;
        isInitializing = true;

        GainRSlider.Value = Math.Clamp(sessionGainR * 100.0, 20, 150);
        GainGSlider.Value = Math.Clamp(sessionGainG * 100.0, 20, 150);
        GainBSlider.Value = Math.Clamp(sessionGainB * 100.0, 20, 150);

        GrayRSlider.Value = Math.Round(ChannelGammaToGraySlider(sessionGammaR));
        GrayGSlider.Value = Math.Round(ChannelGammaToGraySlider(sessionGammaG));
        GrayBSlider.Value = Math.Round(ChannelGammaToGraySlider(sessionGammaB));

        HueRedSlider.Value = sessionRedHue; SatRedSlider.Value = sessionRedSat * 100.0;
        HueYellowSlider.Value = sessionYellowHue; SatYellowSlider.Value = sessionYellowSat * 100.0;
        HueGreenSlider.Value = sessionGreenHue; SatGreenSlider.Value = sessionGreenSat * 100.0;
        HueCyanSlider.Value = sessionCyanHue; SatCyanSlider.Value = sessionCyanSat * 100.0;
        HueBlueSlider.Value = sessionBlueHue; SatBlueSlider.Value = sessionBlueSat * 100.0;
        HueMagentaSlider.Value = sessionMagentaHue; SatMagentaSlider.Value = sessionMagentaSat * 100.0;

        GlobalGammaSlider.Value = Math.Clamp(Math.Round(sessionGlobalGamma * 10.0), 10, 35);
        Ws2812CurveToggle.IsOn = sessionUseWs2812Curve;

        OffsetRSlider.Value = Math.Clamp(sessionOffsetR * 100.0, -20, 20);
        OffsetGSlider.Value = Math.Clamp(sessionOffsetG * 100.0, -20, 20);
        OffsetBSlider.Value = Math.Clamp(sessionOffsetB * 100.0, -20, 20);

        UpdateAllValueTexts();
        isInitializing = prev;
    }

    private void UpdateAllValueTexts()
    {
        GainRValueText.Text = $"{(int)Math.Round(sessionGainR * 100.0)}%";
        GainGValueText.Text = $"{(int)Math.Round(sessionGainG * 100.0)}%";
        GainBValueText.Text = $"{(int)Math.Round(sessionGainB * 100.0)}%";

        int gr = (int)Math.Round(ChannelGammaToGraySlider(sessionGammaR));
        int gg = (int)Math.Round(ChannelGammaToGraySlider(sessionGammaG));
        int gb = (int)Math.Round(ChannelGammaToGraySlider(sessionGammaB));
        GrayRValueText.Text = gr > 0 ? $"+{gr}" : gr.ToString(CultureInfo.InvariantCulture);
        GrayGValueText.Text = gg > 0 ? $"+{gg}" : gg.ToString(CultureInfo.InvariantCulture);
        GrayBValueText.Text = gb > 0 ? $"+{gb}" : gb.ToString(CultureInfo.InvariantCulture);

        HueRedText.Text = $"{FormatSigned((int)Math.Round(sessionRedHue))}°";
        SatRedText.Text = $"{(int)Math.Round(sessionRedSat * 100.0)}%";
        HueYellowText.Text = $"{FormatSigned((int)Math.Round(sessionYellowHue))}°";
        SatYellowText.Text = $"{(int)Math.Round(sessionYellowSat * 100.0)}%";
        HueGreenText.Text = $"{FormatSigned((int)Math.Round(sessionGreenHue))}°";
        SatGreenText.Text = $"{(int)Math.Round(sessionGreenSat * 100.0)}%";
        HueCyanText.Text = $"{FormatSigned((int)Math.Round(sessionCyanHue))}°";
        SatCyanText.Text = $"{(int)Math.Round(sessionCyanSat * 100.0)}%";
        HueBlueText.Text = $"{FormatSigned((int)Math.Round(sessionBlueHue))}°";
        SatBlueText.Text = $"{(int)Math.Round(sessionBlueSat * 100.0)}%";
        HueMagentaText.Text = $"{FormatSigned((int)Math.Round(sessionMagentaHue))}°";
        SatMagentaText.Text = $"{(int)Math.Round(sessionMagentaSat * 100.0)}%";

        GlobalGammaValueText.Text = sessionGlobalGamma.ToString("0.0", CultureInfo.InvariantCulture);
        OffsetRValueText.Text = FormatSigned((int)Math.Round(sessionOffsetR * 100.0));
        OffsetGValueText.Text = FormatSigned((int)Math.Round(sessionOffsetG * 100.0));
        OffsetBValueText.Text = FormatSigned((int)Math.Round(sessionOffsetB * 100.0));
    }

    private static string FormatSigned(int v) => v > 0 ? $"+{v}" : v.ToString(CultureInfo.InvariantCulture);

    private void WhiteGraySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (isInitializing) return;

        if (ReferenceEquals(sender, GainRSlider)) sessionGainR = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, GainGSlider)) sessionGainG = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, GainBSlider)) sessionGainB = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, GrayRSlider)) sessionGammaR = GraySliderToChannelGamma(e.NewValue);
        else if (ReferenceEquals(sender, GrayGSlider)) sessionGammaG = GraySliderToChannelGamma(e.NewValue);
        else if (ReferenceEquals(sender, GrayBSlider)) sessionGammaB = GraySliderToChannelGamma(e.NewValue);

        UpdateAllValueTexts();
        ApplyLivePreview();
    }

    private void SixAxisSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (isInitializing) return;

        if (ReferenceEquals(sender, HueRedSlider)) sessionRedHue = e.NewValue;
        else if (ReferenceEquals(sender, SatRedSlider)) sessionRedSat = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, HueYellowSlider)) sessionYellowHue = e.NewValue;
        else if (ReferenceEquals(sender, SatYellowSlider)) sessionYellowSat = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, HueGreenSlider)) sessionGreenHue = e.NewValue;
        else if (ReferenceEquals(sender, SatGreenSlider)) sessionGreenSat = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, HueCyanSlider)) sessionCyanHue = e.NewValue;
        else if (ReferenceEquals(sender, SatCyanSlider)) sessionCyanSat = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, HueBlueSlider)) sessionBlueHue = e.NewValue;
        else if (ReferenceEquals(sender, SatBlueSlider)) sessionBlueSat = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, HueMagentaSlider)) sessionMagentaHue = e.NewValue;
        else if (ReferenceEquals(sender, SatMagentaSlider)) sessionMagentaSat = e.NewValue / 100.0;

        UpdateAllValueTexts();
        ApplyLivePreview();
    }

    private void GammaWledSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (isInitializing) return;

        if (ReferenceEquals(sender, GlobalGammaSlider)) sessionGlobalGamma = Math.Round(e.NewValue / 10.0, 1);
        else if (ReferenceEquals(sender, OffsetRSlider)) sessionOffsetR = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, OffsetGSlider)) sessionOffsetG = e.NewValue / 100.0;
        else if (ReferenceEquals(sender, OffsetBSlider)) sessionOffsetB = e.NewValue / 100.0;

        UpdateAllValueTexts();
        ApplyLivePreview();
    }

    private void Ws2812CurveToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (isInitializing) return;

        sessionUseWs2812Curve = Ws2812CurveToggle.IsOn;
        ApplyLivePreview();
    }

    private void ResetAllButton_Click(object sender, RoutedEventArgs e)
    {
        sessionGainR = 1.0; sessionGammaR = 1.0; sessionOffsetR = 0.0;
        sessionGainG = 1.0; sessionGammaG = 1.0; sessionOffsetG = 0.0;
        sessionGainB = 1.0; sessionGammaB = 1.0; sessionOffsetB = 0.0;

        sessionRedHue = 0.0; sessionRedSat = 1.0;
        sessionYellowHue = 0.0; sessionYellowSat = 1.0;
        sessionGreenHue = 0.0; sessionGreenSat = 1.0;
        sessionCyanHue = 0.0; sessionCyanSat = 1.0;
        sessionBlueHue = 0.0; sessionBlueSat = 1.0;
        sessionMagentaHue = 0.0; sessionMagentaSat = 1.0;

        sessionUseWs2812Curve = false;
        ResetLegacyColorMatrixToIdentity();

        LoadSlidersFromSession();
        ApplyLivePreview();
    }

    private void ApplyLivePreview()
    {
        settings.ChannelGainR = sessionGainR; settings.ChannelGammaR = sessionGammaR; settings.ChannelOffsetR = sessionOffsetR;
        settings.ChannelGainG = sessionGainG; settings.ChannelGammaG = sessionGammaG; settings.ChannelOffsetG = sessionOffsetG;
        settings.ChannelGainB = sessionGainB; settings.ChannelGammaB = sessionGammaB; settings.ChannelOffsetB = sessionOffsetB;

        settings.SixAxisRedHue = sessionRedHue; settings.SixAxisRedSat = sessionRedSat;
        settings.SixAxisYellowHue = sessionYellowHue; settings.SixAxisYellowSat = sessionYellowSat;
        settings.SixAxisGreenHue = sessionGreenHue; settings.SixAxisGreenSat = sessionGreenSat;
        settings.SixAxisCyanHue = sessionCyanHue; settings.SixAxisCyanSat = sessionCyanSat;
        settings.SixAxisBlueHue = sessionBlueHue; settings.SixAxisBlueSat = sessionBlueSat;
        settings.SixAxisMagentaHue = sessionMagentaHue; settings.SixAxisMagentaSat = sessionMagentaSat;

        settings.UseWs2812CurveCompensation = sessionUseWs2812Curve;
        if (settings.DefaultProfile is not null)
        {
            settings.DefaultProfile.GammaValue = sessionGlobalGamma;
        }

        ownerWindow.EngineHost.ApplyLiveSettings();
        ownerWindow.EngineHost.ApplyLiveColorCalibration();
    }

    // ── Źródło podglądu ──────────────────────────────────────────────────────

    private void SourceRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (isInitializing) return;

        if (ReferenceEquals(sender, SourceWhiteRadio)) ApplyVerifySource(VerifySource.White);
        else if (ReferenceEquals(sender, SourceDesktopRadio)) ApplyVerifySource(VerifySource.Desktop);
        else if (ReferenceEquals(sender, SourceVideoRadio)) ApplyVerifySource(VerifySource.Video);
        else if (ReferenceEquals(sender, SourceRainbowRadio)) ApplyVerifySource(VerifySource.Rainbow);
    }

    private void ApplyVerifySource(VerifySource source)
    {
        currentSource = source;

        ColorSwatch.Visibility = Visibility.Collapsed;
        RainbowSwatch.Visibility = Visibility.Collapsed;
        VideoPlayer.Visibility = Visibility.Collapsed;
        TestColorPicker.Visibility = Visibility.Collapsed;
        StopVideoPlayback();

        switch (source)
        {
            case VerifySource.White:
                ColorSwatch.Visibility = Visibility.Visible;
                TestColorPicker.Visibility = Visibility.Visible;
                ColorSwatch.Background = new SolidColorBrush(currentSwatchColor);
                break;

            case VerifySource.Desktop:
                MinimizeForDesktopPeek();
                break;

            case VerifySource.Video:
                StartVideoPlayback();
                break;

            case VerifySource.Rainbow:
                RainbowSwatch.Visibility = Visibility.Visible;
                break;
        }
    }

    private void MinimizeForDesktopPeek()
    {
        peekAnchor ??= new DesktopPeekWindow(this);
        peekAnchor.Activate();

        AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        if (AppWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.Minimize();
        }
    }

    internal void RestoreFromDesktopPeek()
    {
        peekAnchor?.Close();
        peekAnchor = null;

        MoveToCapturedMonitorAndGoFullScreen();
        RootGrid.Focus(FocusState.Programmatic);
    }

    private void StartVideoPlayback()
    {
        try
        {
            if (!System.IO.File.Exists(LocalVideoPath))
            {
                ErrorDiagnosticsText.Text =
                    $"Nie znaleziono pliku wideo:\n{LocalVideoPath}\n\nUmieść plik .mp4 w tej lokalizacji.";
                ErrorDiagnosticsText.Visibility = Visibility.Visible;
                return;
            }

            mediaPlayer ??= new MediaPlayer { IsLoopingEnabled = true };
            mediaPlayer.Source = MediaSource.CreateFromUri(new Uri(LocalVideoPath));

            VideoPlayer.SetMediaPlayer(mediaPlayer);
            VideoPlayer.Visibility = Visibility.Visible;
            mediaPlayer.Play();
            VideoPlayer.TransportControls.Show();
        }
        catch (Exception ex)
        {
            ErrorDiagnosticsText.Text = $"BŁĄD odtwarzania wideo:\n{ex.GetType().Name}\n{ex.Message}";
            ErrorDiagnosticsText.Visibility = Visibility.Visible;
        }
    }

    private void StopVideoPlayback()
    {
        ErrorDiagnosticsText.Visibility = Visibility.Collapsed;
        mediaPlayer?.Pause();
    }

    private void BuildRainbowGradient()
    {
        var gradientBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 0)
        };

        const int stopCount = 12;
        for (int i = 0; i < stopCount; i++)
        {
            double hue = i / (double)(stopCount - 1) * 300.0;
            Color color = HsvToRgb(hue, 1.0, 1.0);
            gradientBrush.GradientStops.Add(new GradientStop { Color = color, Offset = i / (double)(stopCount - 1) });
        }

        RainbowSwatch.Background = gradientBrush;
    }

    private static Color HsvToRgb(double hue, double saturation, double value)
    {
        double c = value * saturation;
        double x = c * (1 - Math.Abs((hue / 60.0) % 2 - 1));
        double m = value - c;
        double r, g, b;

        if (hue < 60) { r = c; g = x; b = 0; }
        else if (hue < 120) { r = x; g = c; b = 0; }
        else if (hue < 180) { r = 0; g = c; b = x; }
        else if (hue < 240) { r = 0; g = x; b = c; }
        else if (hue < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }

        return Color.FromArgb(255, (byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Escape:
                FinishAndClose();
                break;

            case Windows.System.VirtualKey.F9:
                ToggleDrawer_Click(this, new RoutedEventArgs());
                break;

            case Windows.System.VirtualKey.Number1:
                SourceWhiteRadio.IsChecked = true;
                break;
            case Windows.System.VirtualKey.Number2:
                SourceDesktopRadio.IsChecked = true;
                break;
            case Windows.System.VirtualKey.Number3:
                SourceVideoRadio.IsChecked = true;
                break;
            case Windows.System.VirtualKey.Number4:
                SourceRainbowRadio.IsChecked = true;
                break;
        }
    }

    private void FinishButton_Click(object sender, RoutedEventArgs e) => FinishAndClose();

    private void FinishAndClose()
    {
        ownerWindow.EngineHost.SetCalibrationSceneBypass(false);
        ApplyLivePreview();
        settings.HasCompletedCalibrationOnboarding = true;
        settingsApplyService.SaveAndApplyImage(settings);

        DisposeMediaPlayerSafely();
        Close();
    }

    private void DisposeMediaPlayerSafely()
    {
        if (mediaPlayer is null) return;

        try
        {
            VideoPlayer.SetMediaPlayer(null);
            mediaPlayer.Pause();
            mediaPlayer.Dispose();
        }
        catch (Exception)
        {
        }
        finally
        {
            mediaPlayer = null;
        }
    }

    private void CalibrationOverlayWindow_Closed(object sender, WindowEventArgs args)
    {
        ownerWindow.EngineHost.SetCalibrationSceneBypass(false);
        RestoreNormalIdleBehavior();

        peekAnchor?.Close();
        peekAnchor = null;
    }
}
