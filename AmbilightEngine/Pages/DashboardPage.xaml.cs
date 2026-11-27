using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace AmbilightEngine.Pages;

public sealed partial class DashboardPage : Page
{
    // NOWOŚĆ (porządkowanie UI): każdy ColorPicker na tej stronie jest teraz schowany w Flyout
    // otwieranym z małego przycisku-"swatcha" wypełnionego aktualnym kolorem. Ta metoda ustawia
    // tło swatcha na podany kolor - wywoływana zarówno przy pierwszym wczytaniu ustawień do UI,
    // jak i w każdym handlerze ColorChanged, żeby swatch zawsze odzwierciedlał aktualny wybór
    // bez potrzeby otwierania Flyout.
    private static void SyncColorSwatchButton(Button swatchButton, Windows.UI.Color color)
    {
        swatchButton.Background = new SolidColorBrush(color);
    }

    // Klucz strony w AmbilightSettings.CardLayout.PageCardOrders - musi być unikalny w skali
    // całej aplikacji, bo mapa jest wspólna dla wszystkich stron z przestawialnymi kartami.
    private const string CardLayoutPageKey = "Dashboard";

    // Rejestruje wszystkie karty Dashboardu (zdefiniowane w XAML wewnątrz niewidocznego
    // HiddenCardSourcePanel) w RearrangeableCardHost, wczytuje zapisaną kolejność z ustawień
    // (lub domyślną - kolejność deklaracji w XAML, jeśli użytkownik nigdy jeszcze nie
    // przestawiał kart) i podłącza zapis przy każdej zmianie układu. Wywoływane raz przy
    // każdym załadowaniu strony - HiddenCardSourcePanel.Children jest opróżniany przy
    // rejestracji (Border trafia do DashboardCardHost), więc wielokrotne wywołanie tej metody
    // w ramach jednego załadowania strony byłoby bezpieczne, ale niepotrzebne.
    private void InitializeDashboardCardLayout()
    {
        if (mainWindow is null)
        {
            return;
        }

        // Odstęp między kartami zapewnia siatka, więc domyślny dolny margines stylu karty zerujemy.
        Border[] dashboardCards =
        {
            QuickPaletteCard, WledPresetsCard, VideoSyncCard, StaticColorCard,
            WledEffectsCard, AudioReactiveCard, CustomEffectsCard
        };

        foreach (Border dashboardCard in dashboardCards)
        {
            dashboardCard.Margin = new Thickness(0);
        }

        DashboardCardHost.RegisterCard(nameof(QuickPaletteCard), QuickPaletteCard);
        DashboardCardHost.RegisterCard(nameof(WledPresetsCard), WledPresetsCard);
        DashboardCardHost.RegisterCard(nameof(VideoSyncCard), VideoSyncCard);
        DashboardCardHost.RegisterCard(nameof(StaticColorCard), StaticColorCard);
        DashboardCardHost.RegisterCard(nameof(WledEffectsCard), WledEffectsCard);
        DashboardCardHost.RegisterCard(nameof(AudioReactiveCard), AudioReactiveCard);
        DashboardCardHost.RegisterCard(nameof(CustomEffectsCard), CustomEffectsCard);

        IReadOnlyList<string>? savedOrder =
            mainWindow.Settings.CardLayout.PageCardOrders.TryGetValue(CardLayoutPageKey, out List<string>? order)
                ? order
                : null;

        IReadOnlyDictionary<string, string>? savedSizes =
            mainWindow.Settings.CardLayout.PageCardSizes.TryGetValue(CardLayoutPageKey, out Dictionary<string, string>? sizes)
                ? sizes
                : null;

        DashboardCardHost.ApplyInitialLayout(savedOrder, savedSizes);

        DashboardCardHost.LayoutChanged -= DashboardCardHost_LayoutChanged;
        DashboardCardHost.LayoutChanged += DashboardCardHost_LayoutChanged;
    }

    // Zapisuje nową kolejność kart natychmiast po każdym przeciągnięciu - podobnie jak
    // wszystkie inne ustawienia Dashboardu (slidery, kolory), żeby układ przetrwał ponowne
    // uruchomienie aplikacji bez wymagania osobnego przycisku "Zapisz".
    // Zapisuje razem kolejność kart i ich rozmiary (np. "2x3" = 2 kolumny, 3 jednostki wysokości;
    // "1x0" = domyślny rozmiar, pomijany w zapisie).
    private void DashboardCardHost_LayoutChanged(
        IReadOnlyList<string> newOrder,
        IReadOnlyDictionary<string, string> newSizes)
    {
        if (mainWindow is null)
        {
            return;
        }

        mainWindow.Settings.CardLayout.PageCardOrders[CardLayoutPageKey] = newOrder.ToList();
        mainWindow.Settings.CardLayout.PageCardSizes[CardLayoutPageKey] =
            new Dictionary<string, string>(newSizes);
        mainWindow.SettingsService.Save(mainWindow.Settings);
    }

    private List<string> loadedWledEffects = new();
    private List<string> loadedWledPalettes = new();
    private List<WledEffectMetadata> loadedEffectMetadata = new();
    private readonly WledPresetService presetService = new();
    private List<WledPresetInfo> loadedPresets = new();
    private List<int> effectIndexMap = new();
    private List<int> paletteIndexMap = new();

    private MainWindow? mainWindow;
    private DispatcherQueueTimer? fpsTimer;
    private readonly DispatcherQueue uiDispatcherQueue;

    private bool isLoadingUi;

    // Pierwsze załadowanie strony: rejestrację kart, wczytanie efektów i presetów robimy raz,
    // bo przy NavigationCacheMode="Required" zdarzenie Loaded odpala się po każdym powrocie
    // na stronę, a ponowne wysłanie efektu do WLED nadpisywałoby aktywny preset.
    private bool hasInitializedCardsAndEffects;
    private bool isApplyingDisplayMode;
    private bool isApplyingMasterBrightness;

    private DispatcherQueueTimer? effectDebounceTimer;
    private CancellationTokenSource? effectApplyCts;

    private static readonly TimeSpan EffectDebounceDelay = TimeSpan.FromMilliseconds(120);

    public DashboardPage()
    {
        InitializeComponent();

        BuildAudioAdvancedControls();

        uiDispatcherQueue = DispatcherQueue.GetForCurrentThread();

        Loaded += DashboardPageLoaded;
        Unloaded += DashboardPageUnloaded;
    }

    private async void DashboardPageLoaded(object sender, RoutedEventArgs e)
    {
        mainWindow = Application.Current is App { MainAppWindow: not null } app
            ? app.MainAppWindow
            : null;

        if (mainWindow is null)
        {
            ApplyStatus(EngineStatusInfo.Error("Nie znaleziono głównego okna aplikacji."));
            return;
        }

        mainWindow.EngineHost.StatusChanged -= OnStatusChanged;
        mainWindow.EngineHost.StatusChanged += OnStatusChanged;

        ApplyStatus(mainWindow.EngineHost.CurrentStatus);

        bool firstLoad = !hasInitializedCardsAndEffects;

        if (firstLoad)
        {
            InitializeDashboardCardLayout();
        }

        WledPreviewControl.Configure(mainWindow.Settings);

        fpsTimer ??= uiDispatcherQueue.CreateTimer();
        fpsTimer.Interval = TimeSpan.FromMilliseconds(500);
        fpsTimer.Tick -= FpsTimerTick;
        fpsTimer.Tick += FpsTimerTick;
        fpsTimer.Start();

        UpdateFps();

        isLoadingUi = true;

        try
        {
            MasterBrightnessSlider.Value =
    mainWindow.Settings.MasterBrightnessPercent;

            MasterBrightnessValueText.Text =
                $"{mainWindow.Settings.MasterBrightnessPercent}%";
            ApplyDisplayModeToUi(mainWindow.Settings.ActiveDisplayMode);

            StaticColorPicker.Color = Windows.UI.Color.FromArgb(
                255,
                mainWindow.Settings.StaticColorR,
                mainWindow.Settings.StaticColorG,
                mainWindow.Settings.StaticColorB);
            SyncColorSwatchButton(StaticColorSwatchButton, StaticColorPicker.Color);

            ApplyAudioReactiveEffectToUi(mainWindow.Settings.AudioReactiveMode);
            ApplyAudioReactiveSettingsToUi(mainWindow.Settings.AudioReactiveSettings);
            RefreshAudioPresetList();

            RefreshScenesList();
            // Efekty wczytujemy raz albo ponownie, gdy poprzednia próba się nie udała
            // (np. WLED był offline). Przy samym wejściu na stronę NIE wysyłamy efektu
            // do urządzenia (applyRestoredEffect: false), żeby nie nadpisać aktywnego presetu.
            if (mainWindow.Settings.ActiveDisplayMode == DisplayMode.WledEffects
                && (firstLoad || loadedWledEffects.Count == 0))
            {
                await LoadWledEffectsAsync(applyRestoredEffect: false);
            }
            // NOWOŚĆ: presety wczytują się automatycznie przy otwarciu Dashboardu,
            // niezależnie od aktywnego trybu wyświetlania - użytkownik nie musi już
            // klikać "Wczytaj presety" przy każdej wizycie na stronie. Przycisk
            // LoadPresetsButton zostaje jako opcja ręcznego odświeżenia (np. po
            // dodaniu nowego presetu w aplikacji webowej WLED).
            if (firstLoad || loadedPresets.Count == 0)
            {
                await LoadPresetsAutomaticallyAsync();
            }

            hasInitializedCardsAndEffects = true;
        }
        finally
        {
            isLoadingUi = false;
        }
    }

    private void DashboardPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (mainWindow is not null)
        {
            mainWindow.EngineHost.StatusChanged -= OnStatusChanged;
        }

        if (fpsTimer is not null)
        {
            fpsTimer.Tick -= FpsTimerTick;
            fpsTimer.Stop();
        }

        effectDebounceTimer?.Stop();

        effectApplyCts?.Cancel();
        effectApplyCts?.Dispose();
        effectApplyCts = null;
    }

    // Karty ustawień trybów (Video Sync, Static Color, WLED Effects, Audio Reactive) są osobnymi
    // kartami - pokazujemy tylko tę, która odpowiada aktywnemu trybowi. Panele wewnątrz kart
    // przełączają się osobno w ApplyDisplayModeToUi / DisplayModeRadio_Checked, a tu dbamy o to,
    // żeby nie zostawała pusta ramka karty trybu, który nie jest aktywny.
    private void UpdateVideoSyncPanelVisibility(DisplayMode mode)
    {
        Visibility Show(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

        VideoSyncPanel.Visibility = Show(mode == DisplayMode.VideoSync);
        CustomEffectsPanel.Visibility = Show(mode == DisplayMode.CustomEffects);

        VideoSyncCard.Visibility = Show(mode == DisplayMode.VideoSync);
        StaticColorCard.Visibility = Show(mode == DisplayMode.StaticColor);
        WledEffectsCard.Visibility = Show(mode == DisplayMode.WledEffects);
        AudioReactiveCard.Visibility = Show(mode == DisplayMode.AudioReactive);
        CustomEffectsCard.Visibility = Show(mode == DisplayMode.CustomEffects);
    }

    private void ApplyDisplayModeToUi(DisplayMode displayMode)
    {
        UpdateVideoSyncPanelVisibility(displayMode);
        UpdateSegmentedModeButtons(displayMode);
        UpdatePreviewOverlayInfo();

        switch (displayMode)
        {
            case DisplayMode.StaticColor:
                StaticColorPanel.Visibility = Visibility.Visible;
                WledEffectsPanel.Visibility = Visibility.Collapsed;
                AudioReactivePanel.Visibility = Visibility.Collapsed;
                CustomEffectsPanel.Visibility = Visibility.Collapsed;
                break;

            case DisplayMode.WledEffects:
                StaticColorPanel.Visibility = Visibility.Collapsed;
                WledEffectsPanel.Visibility = Visibility.Visible;
                AudioReactivePanel.Visibility = Visibility.Collapsed;
                CustomEffectsPanel.Visibility = Visibility.Collapsed;
                break;

            case DisplayMode.AudioReactive:
                StaticColorPanel.Visibility = Visibility.Collapsed;
                WledEffectsPanel.Visibility = Visibility.Collapsed;
                AudioReactivePanel.Visibility = Visibility.Visible;
                CustomEffectsPanel.Visibility = Visibility.Collapsed;
                break;

            case DisplayMode.CustomEffects:
                StaticColorPanel.Visibility = Visibility.Collapsed;
                WledEffectsPanel.Visibility = Visibility.Collapsed;
                AudioReactivePanel.Visibility = Visibility.Collapsed;
                CustomEffectsPanel.Visibility = Visibility.Visible;
                if (mainWindow is not null)
                {
                    CustomEffectComboBox.SelectedIndex = (int)mainWindow.Settings.CustomEffect;
                    CustomEffectSpeedSlider.Value = Math.Clamp(mainWindow.Settings.CustomEffectSpeed, 5, 100);
                    CustomEffectSpeedValueText.Text = $"{(int)CustomEffectSpeedSlider.Value}%";
                    CustomEffectIntensitySlider.Value = Math.Clamp(mainWindow.Settings.CustomEffectIntensity, 10, 100);
                    CustomEffectIntensityValueText.Text = $"{(int)CustomEffectIntensitySlider.Value}%";
                }
                break;

            case DisplayMode.VideoSync:
            default:
                StaticColorPanel.Visibility = Visibility.Collapsed;
                WledEffectsPanel.Visibility = Visibility.Collapsed;
                AudioReactivePanel.Visibility = Visibility.Collapsed;
                CustomEffectsPanel.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void UpdateSegmentedModeButtons(DisplayMode activeMode)
    {
        Brush activeBg = Application.Current.Resources.TryGetValue("M3PrimaryBrush", out object? p) && p is Brush pb
            ? pb
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 59, 130, 246));
        Brush activeFg = Application.Current.Resources.TryGetValue("M3OnPrimaryBrush", out object? op) && op is Brush opb
            ? opb
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255));
        Brush inactiveBg = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        Brush inactiveFg = Application.Current.Resources.TryGetValue("M3OnSurfaceVariantBrush", out object? ov) && ov is Brush ovb
            ? ovb
            : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 200, 200, 210));

        (Button Btn, DisplayMode Mode)[] buttons =
        {
            (VideoSyncModeButton, DisplayMode.VideoSync),
            (StaticColorModeButton, DisplayMode.StaticColor),
            (WledEffectsModeButton, DisplayMode.WledEffects),
            (AudioReactiveModeButton, DisplayMode.AudioReactive),
            (CustomEffectsModeButton, DisplayMode.CustomEffects)
        };

        foreach ((Button btn, DisplayMode mode) in buttons)
        {
            bool isActive = mode == activeMode;
            btn.Background = isActive ? activeBg : inactiveBg;
            btn.Foreground = isActive ? activeFg : inactiveFg;
            btn.BorderThickness = new Thickness(0);
        }
    }

    private void UpdatePreviewOverlayInfo()
    {
        if (mainWindow is null)
        {
            return;
        }

        string modeLabel = mainWindow.Settings.ActiveDisplayMode switch
        {
            DisplayMode.StaticColor => "Static Color",
            DisplayMode.WledEffects => "WLED Effects",
            DisplayMode.AudioReactive => "Audio Reactive",
            DisplayMode.CustomEffects => "Efekty C#",
            _ => "Video Sync"
        };

        int ledCount = mainWindow.Settings.LedCount;
        int brightness = mainWindow.Settings.MasterBrightnessPercent;
        string fpsPart = mainWindow.EngineHost.IsCapturing
            ? $" · {mainWindow.EngineHost.CaptureFps:F0} FPS"
            : string.Empty;

        WledPreviewControl.SetOverlayInfo(modeLabel, $"{ledCount} LED · {brightness}%{fpsPart}");
    }

    private void HeaderEditLayoutButton_Click(object sender, RoutedEventArgs e)
    {
        DashboardCardHost.ToggleEditMode();
        bool editing = DashboardCardHost.IsEditModeActive;
        HeaderEditLayoutLabel.Text = editing ? "Gotowe" : "Układ";
        HeaderEditLayoutIcon.Glyph = editing ? "\uE73E" : "\uE70F";
        HeaderResetLayoutButton.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HeaderResetLayoutButton_Click(object sender, RoutedEventArgs e)
    {
        DashboardCardHost.ResetLayout();
    }

    private async void BlackoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null)
        {
            return;
        }

        await mainWindow.EngineHost.ToggleBlackoutAsync();
    }

    private void ApplyAudioReactiveEffectToUi(AudioReactiveMode mode)
    {
        SelectAudioEffectInComboBox(mode);

        // Panel kolorów per-pasmo (Bass/Mid/Treble) ma sens tylko dla Multi Color Spectrum -
        // dla pozostałych trybów tylko zajmowałby miejsce bez żadnego efektu. Analogicznie
        // panele Fade Smoothing/Blocks Count/Wavelength Speed i parametry efektu (suwaki z
        // DashboardPage.Audio.cs) są widoczne tylko przy swoim trybie.
        UpdateAudioBandColorsPanelVisibility(mode);
        UpdateAudioEffectSpecificPanelsVisibility(mode);
        UpdateAudioAdvancedParamsVisibility(mode);
        UpdateAudioEffectDescription(mode);
    }

    // Ładuje wszystkie kontrolki rozwijanego panelu konfiguracji (slidery + kolory) z zapisanego
    // AudioReactiveSettings - wywoływane raz przy starcie strony, PRZED podłączeniem handlerów
    // ValueChanged/ColorChanged do stanu "isLoadingUi", żeby ustawienie wartości początkowych
    // nie wywołało niepotrzebnego zapisu/restartu Audio Reactive.
    private void ApplyAudioReactiveSettingsToUi(AudioReactiveSettings audioSettings)
    {
        AudioSensitivitySlider.Value = audioSettings.Sensitivity;
        AudioSensitivityValueText.Text = audioSettings.Sensitivity.ToString("F1");

        AudioDecaySlider.Value = audioSettings.Decay;
        AudioDecayValueText.Text = audioSettings.Decay.ToString("F2");

        AudioBeatThresholdSlider.Value = audioSettings.BeatThreshold;
        AudioBeatThresholdValueText.Text = audioSettings.BeatThreshold.ToString("F2");

        AudioFadeSmoothingSlider.Value = audioSettings.FadeSmoothing;
        AudioFadeSmoothingValueText.Text = audioSettings.FadeSmoothing.ToString("F2");

        AudioBlocksCountSlider.Value = audioSettings.BlocksCount;
        AudioBlocksCountValueText.Text = audioSettings.BlocksCount.ToString();

        AudioWavelengthSpeedSlider.Value = audioSettings.WavelengthSpeed;
        AudioWavelengthSpeedValueText.Text = audioSettings.WavelengthSpeed.ToString("F2");

        AudioPrimaryColorPicker.Color = Windows.UI.Color.FromArgb(
            255, audioSettings.PrimaryColorR, audioSettings.PrimaryColorG, audioSettings.PrimaryColorB);
        SyncColorSwatchButton(AudioPrimaryColorSwatchButton, AudioPrimaryColorPicker.Color);

        AudioSecondaryColorPicker.Color = Windows.UI.Color.FromArgb(
            255, audioSettings.SecondaryColorR, audioSettings.SecondaryColorG, audioSettings.SecondaryColorB);
        SyncColorSwatchButton(AudioSecondaryColorSwatchButton, AudioSecondaryColorPicker.Color);

        AudioBassColorPicker.Color = Windows.UI.Color.FromArgb(
            255, audioSettings.BassColorR, audioSettings.BassColorG, audioSettings.BassColorB);
        SyncColorSwatchButton(AudioBassColorSwatchButton, AudioBassColorPicker.Color);

        AudioMidColorPicker.Color = Windows.UI.Color.FromArgb(
            255, audioSettings.MidColorR, audioSettings.MidColorG, audioSettings.MidColorB);
        SyncColorSwatchButton(AudioMidColorSwatchButton, AudioMidColorPicker.Color);

        AudioTrebleColorPicker.Color = Windows.UI.Color.FromArgb(
            255, audioSettings.TrebleColorR, audioSettings.TrebleColorG, audioSettings.TrebleColorB);
        SyncColorSwatchButton(AudioTrebleColorSwatchButton, AudioTrebleColorPicker.Color);

        SyncAudioAdvancedControls(audioSettings);
    }

    private void UpdateAudioBandColorsPanelVisibility(AudioReactiveMode mode)
    {
        AudioBandColorsPanel.Visibility = mode == AudioReactiveMode.MultiColorSpectrum
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // Analogicznie do UpdateAudioBandColorsPanelVisibility - każdy z 3 nowych paneli
    // (Fade Smoothing / Blocks Count / Wavelength Speed) ma sens tylko dla swojego trybu,
    // żeby nie zaśmiecać panelu konfiguracji parametrami niemającymi znaczenia dla
    // aktualnie wybranego efektu.
    private void UpdateAudioEffectSpecificPanelsVisibility(AudioReactiveMode mode)
    {
        AudioFadeSmoothingPanel.Visibility = mode == AudioReactiveMode.Fade
            ? Visibility.Visible
            : Visibility.Collapsed;

        AudioBlocksCountPanel.Visibility = mode == AudioReactiveMode.Blocks
            ? Visibility.Visible
            : Visibility.Collapsed;

        AudioWavelengthSpeedPanel.Visibility = mode == AudioReactiveMode.Wavelength
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // Odczytuje AudioReactiveSettings z aktualnego stanu kontrolek UI - jedyne miejsce, które
    // "zna" mapowanie kontrolka->pole, żeby handlery ValueChanged/ColorChanged (wiele miejsc)
    // nie duplikowały tej samej konstrukcji obiektu.
    private AudioReactiveSettings ReadAudioReactiveSettingsFromUi()
    {
        // Zaczynamy od kopii aktualnych ustawień, żeby pola ustawiane innymi kontrolkami
        // (suwaki zaawansowane z DashboardPage.Audio.cs) nie były zerowane przy każdej zmianie
        // czułości lub koloru.
        AudioReactiveSettings result =
            (mainWindow?.Settings.AudioReactiveSettings ?? new AudioReactiveSettings()).Clone();

        result.Sensitivity = (float)AudioSensitivitySlider.Value;
        result.Decay = (float)AudioDecaySlider.Value;
        result.BeatThreshold = (float)AudioBeatThresholdSlider.Value;
        result.PrimaryColorR = AudioPrimaryColorPicker.Color.R;
        result.PrimaryColorG = AudioPrimaryColorPicker.Color.G;
        result.PrimaryColorB = AudioPrimaryColorPicker.Color.B;
        result.SecondaryColorR = AudioSecondaryColorPicker.Color.R;
        result.SecondaryColorG = AudioSecondaryColorPicker.Color.G;
        result.SecondaryColorB = AudioSecondaryColorPicker.Color.B;
        result.BassColorR = AudioBassColorPicker.Color.R;
        result.BassColorG = AudioBassColorPicker.Color.G;
        result.BassColorB = AudioBassColorPicker.Color.B;
        result.MidColorR = AudioMidColorPicker.Color.R;
        result.MidColorG = AudioMidColorPicker.Color.G;
        result.MidColorB = AudioMidColorPicker.Color.B;
        result.TrebleColorR = AudioTrebleColorPicker.Color.R;
        result.TrebleColorG = AudioTrebleColorPicker.Color.G;
        result.TrebleColorB = AudioTrebleColorPicker.Color.B;
        result.FadeSmoothing = (float)AudioFadeSmoothingSlider.Value;
        result.BlocksCount = (int)AudioBlocksCountSlider.Value;
        result.WavelengthSpeed = (float)AudioWavelengthSpeedSlider.Value;

        return result;
    }

    private AudioReactiveMode ReadSelectedAudioReactiveModeFromUi()
    {
        if (AudioEffectComboBox.SelectedItem is ComboBoxItem item
            && item.Tag is string tag
            && Enum.TryParse(tag, out AudioReactiveMode mode))
        {
            return mode;
        }

        return AudioReactiveMode.VuMeter;
    }

    private void FpsTimerTick(object? sender, object e)
    {
        UpdateFps();
    }

    private void UpdateFps()
    {
        UpdatePreviewOverlayInfo();
    }

    private void OnStatusChanged(EngineStatusInfo status)
    {
        uiDispatcherQueue.TryEnqueue(() =>
        {
            ApplyStatus(status);
            UpdateFps();
            SyncDisplayModeFromSettings();
        });
    }

    // Dopasowuje przełącznik trybu do ustawień, gdy silnik zmienił tryb poza Dashboardem
    // (np. autostart po załadowaniu strony).
    private void SyncDisplayModeFromSettings()
    {
        if (mainWindow is null || isLoadingUi || isApplyingDisplayMode)
        {
            return;
        }

        isLoadingUi = true;

        try
        {
            ApplyDisplayModeToUi(mainWindow.Settings.ActiveDisplayMode);
        }
        finally
        {
            isLoadingUi = false;
        }

        if (mainWindow.Settings.ActiveDisplayMode == DisplayMode.WledEffects && loadedWledEffects.Count == 0)
        {
            _ = LoadWledEffectsAsync(applyRestoredEffect: false);
        }
    }

    private void ApplyStatus(EngineStatusInfo status)
    {
        StatusInfoBar.Message = status.Message;

        switch (status.State)
        {
            case EngineRunState.Starting:
                StatusInfoBar.Severity = InfoBarSeverity.Informational;
                StatusInfoBar.Title = "Uruchamianie";
                StatusInfoBar.IsOpen = true;
                ToggleButton.IsEnabled = false;
                break;

            case EngineRunState.Running:
                StatusInfoBar.Severity = InfoBarSeverity.Success;
                StatusInfoBar.Title = "Ambilight aktywny";
                StatusInfoBar.IsOpen = true;
                ToggleButton.IsEnabled = true;
                break;

            case EngineRunState.Ambient:
                StatusInfoBar.Severity = InfoBarSeverity.Warning;
                StatusInfoBar.Title = "Tryb ambientowy";
                StatusInfoBar.IsOpen = true;
                ToggleButton.IsEnabled = true;
                break;

            case EngineRunState.Error:
                StatusInfoBar.Severity = InfoBarSeverity.Error;
                StatusInfoBar.Title = "Błąd silnika";
                StatusInfoBar.IsOpen = true;
                ToggleButton.IsEnabled = true;
                break;

            case EngineRunState.Stopped:
            default:
                StatusInfoBar.Severity = InfoBarSeverity.Informational;
                StatusInfoBar.Title = "Silnik zatrzymany";
                StatusInfoBar.IsOpen = true;
                ToggleButton.IsEnabled = true;
                break;
        }

        UpdateToggleButtonContent();
    }

    private void UpdateToggleButtonContent()
    {
        if (mainWindow is null)
        {
            ToggleButton.Content = "Wybierz monitor i uruchom Ambilight";
            return;
        }

        if (mainWindow.EngineHost.CurrentStatus.State == EngineRunState.Starting)
        {
            ToggleButton.Content = "Uruchamianie...";
            return;
        }

        ToggleButton.Content = mainWindow.EngineHost.IsCapturing
            ? "Zatrzymaj Ambilight"
            : "Wybierz monitor i uruchom Ambilight";
    }

    private async void DisplayModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (isLoadingUi || isApplyingDisplayMode || mainWindow is null)
        {
            return;
        }

        if (sender is not Button button || button.Tag is not string modeTag)
        {
            return;
        }

        DisplayMode selectedMode = modeTag switch
        {
            "StaticColor" => DisplayMode.StaticColor,
            "WledEffects" => DisplayMode.WledEffects,
            "AudioReactive" => DisplayMode.AudioReactive,
            "CustomEffects" => DisplayMode.CustomEffects,
            _ => DisplayMode.VideoSync
        };

        if (mainWindow.Settings.ActiveDisplayMode == selectedMode)
        {
            UpdateSegmentedModeButtons(selectedMode);
            return;
        }

        UpdateSegmentedModeButtons(selectedMode);
        UpdatePreviewOverlayInfo();

        isApplyingDisplayMode = true;

        try
        {
            StaticColorPanel.Visibility = selectedMode == DisplayMode.StaticColor
                ? Visibility.Visible
                : Visibility.Collapsed;

            WledEffectsPanel.Visibility = selectedMode == DisplayMode.WledEffects
                ? Visibility.Visible
                : Visibility.Collapsed;

            AudioReactivePanel.Visibility = selectedMode == DisplayMode.AudioReactive
                ? Visibility.Visible
                : Visibility.Collapsed;

            CustomEffectsPanel.Visibility = selectedMode == DisplayMode.CustomEffects
                ? Visibility.Visible
                : Visibility.Collapsed;

            UpdateVideoSyncPanelVisibility(selectedMode);

            switch (selectedMode)
            {
                case DisplayMode.StaticColor:
                    await mainWindow.EngineHost.ApplyStaticColorWithTransitionAsync(
                        mainWindow.Settings.StaticColorR,
                        mainWindow.Settings.StaticColorG,
                        mainWindow.Settings.StaticColorB);

                    break;

                case DisplayMode.WledEffects:
                    mainWindow.Settings.ActiveDisplayMode = DisplayMode.WledEffects;
                    mainWindow.EngineHost.NotifyDisplayModeChanged();

                    // Świadome przełączenie na WLED Effects: przywracamy i wysyłamy ostatni efekt.
                    await LoadWledEffectsAsync(applyRestoredEffect: true);
                    break;

                case DisplayMode.AudioReactive:
                    await mainWindow.EngineHost.ApplyAudioReactiveModeAsync(
                        mainWindow.Settings.AudioReactiveMode,
                        mainWindow.Settings.AudioReactiveSettings);

                    break;

                case DisplayMode.CustomEffects:
                    CustomEffectComboBox.SelectedIndex = (int)mainWindow.Settings.CustomEffect;
                    CustomEffectSpeedSlider.Value = Math.Clamp(mainWindow.Settings.CustomEffectSpeed, 5, 100);
                    CustomEffectSpeedValueText.Text = $"{(int)CustomEffectSpeedSlider.Value}%";
                    CustomEffectIntensitySlider.Value = Math.Clamp(mainWindow.Settings.CustomEffectIntensity, 10, 100);
                    CustomEffectIntensityValueText.Text = $"{(int)CustomEffectIntensitySlider.Value}%";
                    await mainWindow.EngineHost.ApplyCustomEffectsModeAsync();
                    break;

                case DisplayMode.VideoSync:
                default:
                    await mainWindow.EngineHost.ApplyVideoSyncWithTransitionAsync();
                    break;
            }

            mainWindow.SettingsService.Save(mainWindow.Settings);
        }
        catch (Exception ex)
        {
            ApplyStatus(EngineStatusInfo.Error(
                $"Nie udało się przełączyć trybu wyświetlania: {ex.Message}"));
        }
        finally
        {
            isApplyingDisplayMode = false;
        }
    }

    private async void StaticColorPicker_ColorChanged(
        ColorPicker sender,
        ColorChangedEventArgs args)
    {
        SyncColorSwatchButton(StaticColorSwatchButton, args.NewColor);

        if (mainWindow is null || isLoadingUi || isApplyingDisplayMode)
        {
            return;
        }

        mainWindow.Settings.StaticColorR = args.NewColor.R;
        mainWindow.Settings.StaticColorG = args.NewColor.G;
        mainWindow.Settings.StaticColorB = args.NewColor.B;

        mainWindow.SettingsService.Save(mainWindow.Settings);

        if (mainWindow.Settings.ActiveDisplayMode != DisplayMode.StaticColor)
        {
            return;
        }

        await mainWindow.EngineHost.ApplyStaticColorWithTransitionAsync(
            args.NewColor.R,
            args.NewColor.G,
            args.NewColor.B);
    }

    private async void RefreshEffectsButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadWledEffectsAsync();
    }

    // Zmiana wybranego efektu audio-reaktywnego (7 trybów). Jeśli tryb Audio Reactive jest
    // już aktywny, aktualizujemy parametry "na żywo" bez restartu przechwytywania dźwięku
    // (patrz PipelineManager.UpdateAudioReactiveParameters); w przeciwnym razie tylko
    // zapisujemy wybór do ustawień na później.
    // Wspólny handler dla wszystkich sliderów konfiguracji Audio Reactive (Sensitivity/Decay/
    // BeatThreshold) - każdy slider ma osobny handler XAML (żaden wspólny "tag routing" jak
    // przy radio buttonach, bo Slider nie ma własnego pola Tag używanego gdzie indziej), ale
    // wszystkie delegują do tej samej metody zapisu/propagacji.
    private void AudioReactiveSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        AudioSensitivityValueText.Text = AudioSensitivitySlider.Value.ToString("F1");
        AudioDecayValueText.Text = AudioDecaySlider.Value.ToString("F2");
        AudioBeatThresholdValueText.Text = AudioBeatThresholdSlider.Value.ToString("F2");

        PersistAndApplyAudioReactiveSettings();
    }

    private void AudioSensitivitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        AudioReactiveSlider_ValueChanged(sender, e);

    private void AudioDecaySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        AudioReactiveSlider_ValueChanged(sender, e);

    private void AudioBeatThresholdSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        AudioReactiveSlider_ValueChanged(sender, e);

    // Trzy nowe slidery specyficzne dla efektów Fade/Blocks/Wavelength - każdy aktualizuje
    // swój własny TextBlock z wartością (różne formaty: F2 dla ułamkowych, liczba całkowita
    // dla BlocksCount) i deleguje do wspólnego punktu zapisu/propagacji.
    private void AudioFadeSmoothingSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        AudioFadeSmoothingValueText.Text = AudioFadeSmoothingSlider.Value.ToString("F2");
        PersistAndApplyAudioReactiveSettings();
    }

    private void AudioBlocksCountSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        AudioBlocksCountValueText.Text = AudioBlocksCountSlider.Value.ToString("F0");
        PersistAndApplyAudioReactiveSettings();
    }

    private void AudioWavelengthSpeedSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        AudioWavelengthSpeedValueText.Text = AudioWavelengthSpeedSlider.Value.ToString("F2");
        PersistAndApplyAudioReactiveSettings();
    }

    // Każdy z 5 ColorPickerów panelu Audio Reactive (Primary/Secondary/Bass/Mid/Treble) używa
    // TEGO SAMEGO handlera - to jest właśnie fix bugu "miga na biało": kolory Audio Reactive
    // mają teraz własne, niezależne pola w AudioReactiveSettings i NIE nadpisują już
    // StaticColorR/G/B używanych przez tryb Static Color.
    private void AudioReactiveColorPicker_ColorChanged(
        ColorPicker sender,
        ColorChangedEventArgs args)
    {
        // Wspólny handler obsługuje 5 różnych ColorPickerów - mapujemy sender na jego własny
        // przycisk-swatch, żeby nie trzeba pisać 5 osobnych metod tylko po to, by zaktualizować tło.
        Button? matchingSwatch = sender.Name switch
        {
            nameof(AudioPrimaryColorPicker) => AudioPrimaryColorSwatchButton,
            nameof(AudioSecondaryColorPicker) => AudioSecondaryColorSwatchButton,
            nameof(AudioBassColorPicker) => AudioBassColorSwatchButton,
            nameof(AudioMidColorPicker) => AudioMidColorSwatchButton,
            nameof(AudioTrebleColorPicker) => AudioTrebleColorSwatchButton,
            _ => null
        };

        if (matchingSwatch is not null)
        {
            SyncColorSwatchButton(matchingSwatch, args.NewColor);
        }

        if (mainWindow is null || isLoadingUi || isApplyingDisplayMode)
        {
            return;
        }

        PersistAndApplyAudioReactiveSettings();
    }

    // Wspólny punkt zapisu: odczytuje cały stan kontrolek panelu Audio Reactive, zapisuje do
    // AmbilightSettings i - jeśli tryb jest aktywny - propaguje "na żywo" do silnika. Wywoływane
    // przez wszystkie slidery i wszystkie ColorPickery panelu konfiguracji.
    private void PersistAndApplyAudioReactiveSettings()
    {
        if (mainWindow is null)
        {
            return;
        }

        AudioReactiveSettings audioSettings = ReadAudioReactiveSettingsFromUi();
        mainWindow.Settings.AudioReactiveSettings = audioSettings;
        mainWindow.SettingsService.Save(mainWindow.Settings);

        if (mainWindow.Settings.ActiveDisplayMode != DisplayMode.AudioReactive)
        {
            return;
        }

        mainWindow.EngineHost.UpdateAudioReactiveParameters(
            mainWindow.Settings.AudioReactiveMode,
            audioSettings);
    }
    private async Task LoadPresetsAutomaticallyAsync()
    {
        if (mainWindow is null)
        {
            return;
        }

        try
        {
            loadedPresets = await presetService.GetPresetsAsync(mainWindow.Settings.EspIpAddress);

            WledPresetComboBox.ItemsSource = loadedPresets;
            SelectActiveWledPresetInComboBox();

            if (loadedPresets.Count > 0)
            {
                PresetsCountText.Text = $"{loadedPresets.Count} wczytanych";
            PresetsInfoBar.Visibility = Visibility.Collapsed;
            PresetsInfoBar.IsOpen = false;
            }
            // Brak presetów przy automatycznym ładowaniu nie pokazuje błędu - urządzenie
            // mogło być offline przy starcie aplikacji; użytkownik może kliknąć
            // "Wczytaj presety" ręcznie, kiedy WLED będzie dostępne.
        }
        catch (Exception)
        {
            // Cichy fallback - błąd połączenia przy automatycznym ładowaniu nie
            // powinien przeszkadzać w korzystaniu z reszty Dashboardu.
        }
    }
    private async void LoadPresetsButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null)
        {
            return;
        }

        LoadPresetsButton.IsEnabled = false;
        PresetsInfoBar.Visibility = Visibility.Visible;
        PresetsInfoBar.IsOpen = true;
        PresetsInfoBar.Severity = InfoBarSeverity.Informational;
        PresetsInfoBar.Message = "Wczytywanie presetów z urządzenia...";

        try
        {
            loadedPresets = await presetService.GetPresetsAsync(mainWindow.Settings.EspIpAddress);

            WledPresetComboBox.ItemsSource = loadedPresets;
            SelectActiveWledPresetInComboBox();

            if (loadedPresets.Count == 0)
            {
                PresetsCountText.Text = "0 wczytanych";
                PresetsInfoBar.Severity = InfoBarSeverity.Warning;
                PresetsInfoBar.Message = "Nie znaleziono żadnych zapisanych presetów na urządzeniu WLED.";
            }
            else
            {
                PresetsCountText.Text = $"{loadedPresets.Count} wczytanych";
                PresetsInfoBar.Visibility = Visibility.Collapsed;
                PresetsInfoBar.IsOpen = false;
            }
        }
        catch (Exception ex)
        {
            PresetsInfoBar.Severity = InfoBarSeverity.Error;
            PresetsInfoBar.Message = $"Błąd podczas komunikacji z WLED: {ex.Message}";
        }
        finally
        {
            LoadPresetsButton.IsEnabled = true;
        }
    }

    private void WledPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WledPresetComboBox.SelectedItem is not WledPresetInfo selected)
        {
            ActivatePresetButton.IsEnabled = false;
            SelectedPresetDetailsText.Text = string.Empty;
            return;
        }

        ActivatePresetButton.IsEnabled = true;

        SelectedPresetDetailsText.Text = selected.IsPlaylist
            ? $"Playlista: {selected.Playlist!.PresetSequence.Count} kroków, powtórzeń: " +
              $"{(selected.Playlist.RepeatCount == 0 ? "w kółko" : selected.Playlist.RepeatCount.ToString())}."
            : $"Preset numer {selected.PresetId}.";
    }

    private async void ActivatePresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null || WledPresetComboBox.SelectedItem is not WledPresetInfo selected)
        {
            return;
        }

        ActivatePresetButton.IsEnabled = false;

        try
        {
            // Aktywacja przez silnik zapamiętuje aktywny preset w ustawieniach
            // (ActiveWledPresetId), żeby restart, wybudzenie i powrót z trybu ambient
            // przywracały preset, a nie ostatni surowy efekt FX.
            bool success = await mainWindow.EngineHost.ActivateWledPresetAsync(selected.PresetId);

            PresetsInfoBar.IsOpen = true;

            if (success)
            {
                mainWindow.SettingsService.Save(mainWindow.Settings);

                PresetsInfoBar.Severity = InfoBarSeverity.Success;
                PresetsInfoBar.Message = $"Aktywowano „{selected.DisplayName}”.";
            }
            else
            {
                PresetsInfoBar.Severity = InfoBarSeverity.Error;
                PresetsInfoBar.Message = "Nie udało się aktywować presetu. Urządzenie może być offline.";
            }
        }
        finally
        {
            ActivatePresetButton.IsEnabled = true;
        }
    }
    // Zaznacza w liście aktywny preset zapamiętany w ustawieniach (bez aktywowania go ponownie -
    // sama zmiana zaznaczenia tylko odblokowuje przycisk "Aktywuj").
    private void SelectActiveWledPresetInComboBox()
    {
        if (mainWindow?.Settings.ActiveWledPresetId is not int activePresetId)
        {
            return;
        }

        WledPresetInfo? activePreset = loadedPresets.FirstOrDefault(p => p.PresetId == activePresetId);

        if (activePreset is not null)
        {
            WledPresetComboBox.SelectedItem = activePreset;
        }
    }

    private void SetUiBusy(bool isBusy)
    {
        WledEffectComboBox.IsEnabled = !isBusy;
        WledPaletteComboBox.IsEnabled = !isBusy;
        EffectSpeedSlider.IsEnabled = !isBusy;
        EffectIntensitySlider.IsEnabled = !isBusy;
        RefreshEffectsButton.IsEnabled = !isBusy;
    }

    // applyRestoredEffect = true: po wczytaniu list przywrócony ostatni efekt jest wysyłany do WLED
    // (przełączenie trybu). false: tylko odświeżamy listy i UI, nie ruszając stanu urządzenia
    // (wejście na stronę, ręczne odświeżenie), dzięki czemu aktywny preset zostaje nietknięty.
    private async Task LoadWledEffectsAsync(bool applyRestoredEffect = false)
    {
        if (mainWindow is null)
        {
            return;
        }

        SetUiBusy(true);

        StatusInfoBar.IsOpen = true;
        StatusInfoBar.Severity = InfoBarSeverity.Informational;
        StatusInfoBar.Title = "WLED Effects";
        StatusInfoBar.Message = "Wczytywanie listy efektów z urządzenia...";

        bool previousLoadingState = isLoadingUi;
        isLoadingUi = true;

        bool effectRestored = false;

        try
        {
            WledEffectComboBox.PlaceholderText = "Wczytywanie efektów...";
            WledEffectComboBox.Items.Clear();
            WledPaletteComboBox.Items.Clear();

            loadedWledEffects = await mainWindow.EngineHost.GetAvailableWledEffectsAsync();
            loadedWledPalettes = await mainWindow.EngineHost.GetAvailableWledPalettesAsync();
            loadedEffectMetadata = await mainWindow.EngineHost.GetWledEffectMetadataAsync();

            if (loadedWledEffects.Count == 0)
            {
                WledEffectComboBox.PlaceholderText = "Nie udało się wczytać efektów";
                StatusInfoBar.Severity = InfoBarSeverity.Error;
                StatusInfoBar.Message =
                    "Nie udało się połączyć z urządzeniem WLED. Sprawdź adres IP i połączenie sieciowe.";

                return;
            }

            PopulateEffectComboBox();
            PopulatePaletteComboBox();

            effectRestored = RestoreLastEffectState();

            WledEffectComboBox.PlaceholderText = "Wybierz efekt";
            StatusInfoBar.Severity = InfoBarSeverity.Success;
            StatusInfoBar.Message =
                $"Wczytano {loadedWledEffects.Count} efektów i {loadedWledPalettes.Count} palet z urządzenia WLED.";
        }
        catch (Exception ex)
        {
            WledEffectComboBox.PlaceholderText = "Błąd wczytywania efektów";
            StatusInfoBar.Severity = InfoBarSeverity.Error;
            StatusInfoBar.Message = $"Błąd podczas komunikacji z WLED: {ex.Message}";
        }
        finally
        {
            isLoadingUi = previousLoadingState;
            SetUiBusy(false);
        }

        // Jeśli ostatnio aktywowano preset/playlistę WLED, przy świadomym przełączeniu na tryb
        // WLED Effects odtwarzamy preset zamiast surowego efektu FX.
        if (applyRestoredEffect
            && mainWindow is not null
            && mainWindow.Settings.ActiveWledPresetId is int restoredPresetId)
        {
            await mainWindow.EngineHost.ActivateWledPresetAsync(restoredPresetId, setDisplayMode: true);
            return;
        }

        if (effectRestored && applyRestoredEffect)
        {
            effectApplyCts?.Cancel();
            effectApplyCts?.Dispose();

            effectApplyCts = new CancellationTokenSource();

            await ApplyCurrentEffectAsync(effectApplyCts.Token);
        }
    }

    private bool RestoreLastEffectState()
    {
        if (mainWindow is null)
        {
            return false;
        }

        var settings = mainWindow.Settings;

        int effectPosition = effectIndexMap.IndexOf(settings.LastWledEffectId);
        if (effectPosition >= 0)
        {
            WledEffectComboBox.SelectedIndex = effectPosition;
        }

        int palettePosition = paletteIndexMap.IndexOf(settings.LastWledPaletteId);
        if (palettePosition >= 0)
        {
            WledPaletteComboBox.SelectedIndex = palettePosition;
        }

        EffectSpeedSlider.Value = settings.LastWledSpeed;
        EffectSpeedValueText.Text = settings.LastWledSpeed.ToString();

        EffectIntensitySlider.Value = settings.LastWledIntensity;
        EffectIntensityValueText.Text = settings.LastWledIntensity.ToString();

        EffectBrightnessSlider.Value = settings.LastWledBrightness;
        EffectBrightnessValueText.Text = settings.LastWledBrightness.ToString();

        EffectPrimaryColorPicker.Color = Windows.UI.Color.FromArgb(
            255,
            settings.LastWledPrimaryColorR,
            settings.LastWledPrimaryColorG,
            settings.LastWledPrimaryColorB);
        SyncColorSwatchButton(EffectPrimaryColorSwatchButton, EffectPrimaryColorPicker.Color);

        EffectSecondaryColorPicker.Color = Windows.UI.Color.FromArgb(
            255,
            settings.LastWledSecondaryColorR,
            settings.LastWledSecondaryColorG,
            settings.LastWledSecondaryColorB);
        SyncColorSwatchButton(EffectSecondaryColorSwatchButton, EffectSecondaryColorPicker.Color);

        ApplyEffectMetadataToUi();

        return effectPosition >= 0;
    }

    private void PopulateEffectComboBox()
    {
        var entries = new List<(string DisplayName, string SortKey, int OriginalIndex)>();

        for (int index = 0; index < loadedWledEffects.Count; index++)
        {
            string rawName = loadedWledEffects[index];

            if (string.Equals(rawName, "RSVD", StringComparison.OrdinalIgnoreCase) ||
                rawName.Trim() == "-")
            {
                continue;
            }

            bool requiresMatrix =
                index < loadedEffectMetadata.Count &&
                loadedEffectMetadata[index].RequiresMatrix2D;

            string displayName = requiresMatrix
                ? $"{rawName} ⬛ (matryca 2D)"
                : rawName;

            entries.Add((displayName, rawName, index));
        }

        entries.Sort((left, right) =>
            string.Compare(left.SortKey, right.SortKey, StringComparison.OrdinalIgnoreCase));

        effectIndexMap = entries.Select(entry => entry.OriginalIndex).ToList();

        foreach (var entry in entries)
        {
            WledEffectComboBox.Items.Add(entry.DisplayName);
        }
    }

    private void PopulatePaletteComboBox()
    {
        var entries = new List<(string Name, int OriginalIndex)>();

        for (int index = 0; index < loadedWledPalettes.Count; index++)
        {
            entries.Add((loadedWledPalettes[index], index));
        }

        entries.Sort((left, right) =>
            string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

        paletteIndexMap = entries.Select(entry => entry.OriginalIndex).ToList();

        foreach (var entry in entries)
        {
            WledPaletteComboBox.Items.Add(entry.Name);
        }
    }

    private async Task ApplyCurrentEffectAsync(CancellationToken cancellationToken)
    {
        int selectedEffectPosition = WledEffectComboBox.SelectedIndex;

        if (selectedEffectPosition < 0 ||
            selectedEffectPosition >= effectIndexMap.Count ||
            mainWindow is null)
        {
            return;
        }

        int fxId = effectIndexMap[selectedEffectPosition];

        int speed = (int)EffectSpeedSlider.Value;
        int intensity = (int)EffectIntensitySlider.Value;

        int selectedPalettePosition = WledPaletteComboBox.SelectedIndex;

        int paletteId =
            selectedPalettePosition >= 0 &&
            selectedPalettePosition < paletteIndexMap.Count
                ? paletteIndexMap[selectedPalettePosition]
                : 0;

        int brightness = (int)EffectBrightnessSlider.Value;
        int custom1 = (int)Custom1Slider.Value;
        int custom2 = (int)Custom2Slider.Value;
        int custom3 = (int)Custom3Slider.Value;

        bool check1 = Check1CheckBox.IsChecked ?? false;
        bool check2 = Check2CheckBox.IsChecked ?? false;
        bool check3 = Check3CheckBox.IsChecked ?? false;

        var primaryColor = (
            EffectPrimaryColorPicker.Color.R,
            EffectPrimaryColorPicker.Color.G,
            EffectPrimaryColorPicker.Color.B);

        var secondaryColor = (
            EffectSecondaryColorPicker.Color.R,
            EffectSecondaryColorPicker.Color.G,
            EffectSecondaryColorPicker.Color.B);

        try
        {
            var settings = mainWindow.Settings;

            settings.SelectedWledEffectId = fxId.ToString();
            settings.ActiveWledPresetId = null;
            settings.LastWledEffectId = fxId;
            settings.LastWledPaletteId = paletteId;
            settings.LastWledSpeed = speed;
            settings.LastWledIntensity = intensity;
            settings.LastWledBrightness = brightness;

            settings.LastWledPrimaryColorR = primaryColor.Item1;
            settings.LastWledPrimaryColorG = primaryColor.Item2;
            settings.LastWledPrimaryColorB = primaryColor.Item3;

            settings.LastWledSecondaryColorR = secondaryColor.Item1;
            settings.LastWledSecondaryColorG = secondaryColor.Item2;
            settings.LastWledSecondaryColorB = secondaryColor.Item3;

            settings.LastWledCustom1 = custom1;
            settings.LastWledCustom2 = custom2;
            settings.LastWledCustom3 = custom3;

            settings.LastWledCheck1 = check1;
            settings.LastWledCheck2 = check2;
            settings.LastWledCheck3 = check3;

            mainWindow.SettingsService.Save(settings);

            bool success = await mainWindow.EngineHost.ActivateWledEffectAsync(
                fxId,
                speed,
                intensity,
                paletteId,
                primaryColor,
                secondaryColor,
                brightness,
                custom1,
                custom2,
                custom3,
                check1,
                check2,
                check3,
                cancellationToken);

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (!success)
            {
                StatusInfoBar.IsOpen = true;
                StatusInfoBar.Severity = InfoBarSeverity.Error;
                StatusInfoBar.Title = "WLED Effects";
                StatusInfoBar.Message =
                    "Nie udało się zastosować efektu. Urządzenie może być offline.";
            }
        }
        catch (OperationCanceledException)
        {
            // Poprzednie żądanie efektu zostało zastąpione nowszym.
        }
    }

    private void RequestApplyEffectDebounced()
    {
        if (mainWindow is null)
        {
            return;
        }

        effectDebounceTimer ??= uiDispatcherQueue.CreateTimer();
        effectDebounceTimer.Stop();

        effectApplyCts?.Cancel();
        effectApplyCts?.Dispose();

        effectApplyCts = new CancellationTokenSource();

        effectDebounceTimer.Interval = EffectDebounceDelay;
        effectDebounceTimer.IsRepeating = false;

        effectDebounceTimer.Tick -= OnEffectDebounceTick;
        effectDebounceTimer.Tick += OnEffectDebounceTick;
        effectDebounceTimer.Start();
    }

    private void OnEffectDebounceTick(object? sender, object e)
    {
        effectDebounceTimer?.Stop();

        CancellationToken token = effectApplyCts?.Token ?? CancellationToken.None;

        _ = ApplyCurrentEffectAsync(token);
    }

    private void WledEffectComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (mainWindow is null)
        {
            return;
        }

        ApplyEffectMetadataToUi();

        if (isLoadingUi)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void EffectComboBox_DropDownOpened(object sender, object e)
    {
        if (WledEffectComboBox.SelectedIndex < 0)
        {
            return;
        }

        uiDispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            var container = WledEffectComboBox.ContainerFromIndex(
                WledEffectComboBox.SelectedIndex) as FrameworkElement;

            container?.StartBringIntoView(
                new BringIntoViewOptions { VerticalAlignmentRatio = 0.0 });
        });
    }

    private void PaletteComboBox_DropDownOpened(object sender, object e)
    {
        if (WledPaletteComboBox.SelectedIndex < 0)
        {
            return;
        }

        uiDispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            var container = WledPaletteComboBox.ContainerFromIndex(
                WledPaletteComboBox.SelectedIndex) as FrameworkElement;

            container?.StartBringIntoView(
                new BringIntoViewOptions { VerticalAlignmentRatio = 0.0 });
        });
    }

    private void ApplyEffectMetadataToUi()
    {
        int selectedPosition = WledEffectComboBox.SelectedIndex;

        if (selectedPosition < 0 || selectedPosition >= effectIndexMap.Count)
        {
            Matrix2DWarningBar.IsOpen = false;
            return;
        }

        int index = effectIndexMap[selectedPosition];

        if (index >= loadedEffectMetadata.Count)
        {
            Matrix2DWarningBar.IsOpen = false;
            return;
        }

        var metadata = loadedEffectMetadata[index];

        Matrix2DWarningBar.IsOpen = metadata.RequiresMatrix2D;

        bool previousLoadingState = isLoadingUi;
        isLoadingUi = true;

        try
        {
            Custom1Panel.Visibility =
                metadata.HasCustom1 ? Visibility.Visible : Visibility.Collapsed;

            Custom1Label.Text = metadata.Custom1Label;

            Custom2Panel.Visibility =
                metadata.HasCustom2 ? Visibility.Visible : Visibility.Collapsed;

            Custom2Label.Text = metadata.Custom2Label;

            Custom3Panel.Visibility =
                metadata.HasCustom3 ? Visibility.Visible : Visibility.Collapsed;

            Custom3Label.Text = metadata.Custom3Label;

            Check1CheckBox.Visibility =
                metadata.HasCheck1 ? Visibility.Visible : Visibility.Collapsed;

            Check1CheckBox.Content = metadata.Check1Label;

            Check2CheckBox.Visibility =
                metadata.HasCheck2 ? Visibility.Visible : Visibility.Collapsed;

            Check2CheckBox.Content = metadata.Check2Label;

            Check3CheckBox.Visibility =
                metadata.HasCheck3 ? Visibility.Visible : Visibility.Collapsed;

            Check3CheckBox.Content = metadata.Check3Label;

            WledPaletteComboBox.Visibility =
                metadata.HasPalette ? Visibility.Visible : Visibility.Collapsed;

            if (mainWindow is null)
            {
                return;
            }

            int custom1 = ParseDefaultOrFallback(
                metadata,
                "c1",
                mainWindow.Settings.LastWledCustom1);

            int custom2 = ParseDefaultOrFallback(
                metadata,
                "c2",
                mainWindow.Settings.LastWledCustom2);

            int custom3 = ParseDefaultOrFallback(
                metadata,
                "c3",
                mainWindow.Settings.LastWledCustom3);

            Custom1Slider.Value = custom1;
            Custom1ValueText.Text = custom1.ToString();

            Custom2Slider.Value = custom2;
            Custom2ValueText.Text = custom2.ToString();

            Custom3Slider.Value = custom3;
            Custom3ValueText.Text = custom3.ToString();

            Check1CheckBox.IsChecked = ParseDefaultBoolOrFallback(
                metadata,
                "o1",
                mainWindow.Settings.LastWledCheck1);

            Check2CheckBox.IsChecked = ParseDefaultBoolOrFallback(
                metadata,
                "o2",
                mainWindow.Settings.LastWledCheck2);

            Check3CheckBox.IsChecked = ParseDefaultBoolOrFallback(
                metadata,
                "o3",
                mainWindow.Settings.LastWledCheck3);
        }
        finally
        {
            isLoadingUi = previousLoadingState;
        }
    }

    private static int ParseDefaultOrFallback(
        WledEffectMetadata metadata,
        string key,
        int fallback)
    {
        return metadata.Defaults.TryGetValue(key, out string? value) &&
               int.TryParse(value, out int parsed)
            ? parsed
            : fallback;
    }

    private static bool ParseDefaultBoolOrFallback(
        WledEffectMetadata metadata,
        string key,
        bool fallback)
    {
        return metadata.Defaults.TryGetValue(key, out string? value) && value == "1"
            ? true
            : fallback;
    }

    private void Custom1Slider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        Custom1ValueText.Text = ((int)e.NewValue).ToString();

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void Custom2Slider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        Custom2ValueText.Text = ((int)e.NewValue).ToString();

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void Custom3Slider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        Custom3ValueText.Text = ((int)e.NewValue).ToString();

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void CheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void WledPaletteComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void EffectPrimaryColorPicker_ColorChanged(
        ColorPicker sender,
        ColorChangedEventArgs args)
    {
        SyncColorSwatchButton(EffectPrimaryColorSwatchButton, args.NewColor);

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void EffectSecondaryColorPicker_ColorChanged(
        ColorPicker sender,
        ColorChangedEventArgs args)
    {
        SyncColorSwatchButton(EffectSecondaryColorSwatchButton, args.NewColor);

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void EffectSpeedSlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        EffectSpeedValueText.Text = ((int)e.NewValue).ToString();

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void EffectIntensitySlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        EffectIntensityValueText.Text = ((int)e.NewValue).ToString();

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private void EffectBrightnessSlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs e)
    {
        EffectBrightnessValueText.Text = ((int)e.NewValue).ToString();

        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        RequestApplyEffectDebounced();
    }

    private async void ToggleButtonClick(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null)
        {
            ApplyStatus(EngineStatusInfo.Error(
                "Brak dostępu do głównego okna aplikacji."));

            return;
        }

        try
        {
            if (mainWindow.EngineHost.IsCapturing)
            {
                mainWindow.EngineHost.StopCapture();
            }
            else
            {
                IntPtr hwnd = WindowNative.GetWindowHandle(mainWindow);

                await mainWindow.EngineHost.StartCaptureAsync(hwnd);
            }

            ApplyStatus(mainWindow.EngineHost.CurrentStatus);
            UpdateFps();
        }
        catch (Exception ex)
        {
            ApplyStatus(EngineStatusInfo.Error(
                $"Błąd przełączania silnika: {ex.Message}"));

            UpdateFps();
        }
    }
    private async void MasterBrightnessSlider_ValueChanged(
    object sender,
    RangeBaseValueChangedEventArgs e)
    {
        int brightnessPercent = (int)Math.Round(e.NewValue);

        MasterBrightnessValueText.Text = $"{brightnessPercent}%";

        if (mainWindow is null ||
            isLoadingUi ||
            isApplyingMasterBrightness)
        {
            return;
        }

        isApplyingMasterBrightness = true;

        try
        {
            bool applied = await mainWindow.EngineHost
                .SetMasterBrightnessPercentAsync(brightnessPercent);

            if (applied)
            {
                mainWindow.SettingsService.Save(mainWindow.Settings);
            }
        }
        catch (Exception ex)
        {
            ApplyStatus(EngineStatusInfo.Error(
                $"Nie udało się zmienić jasności głównej: {ex.Message}"));
        }
        finally
        {
            isApplyingMasterBrightness = false;
        }
    }
    private void RefreshScenesList()
    {
        if (mainWindow is null)
        {
            return;
        }

        ScenesItemsControl.ItemsSource = null;
        ScenesItemsControl.ItemsSource = mainWindow.Settings.Scenes;

        NoScenesText.Visibility = mainWindow.Settings.Scenes.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void SaveSceneButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null)
        {
            return;
        }

        var nameTextBox = new TextBox
        {
            PlaceholderText = "Np. Gaming, Film wieczorem, Relaks...",
            MaxLength = 60
        };

        var saveDialog = new ContentDialog
        {
            Title = "Zapisz bieżącą scenę",
            Content = nameTextBox,
            PrimaryButtonText = "Zapisz",
            CloseButtonText = "Anuluj",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.XamlRoot
        };

        // Blokada zapisu pustej nazwy - przycisk "Zapisz" staje się aktywny dopiero,
        // gdy użytkownik wpisze co najmniej jeden niepusty znak.
        saveDialog.IsPrimaryButtonEnabled = false;

        nameTextBox.TextChanged += (_, _) =>
        {
            saveDialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(nameTextBox.Text);
        };

        ContentDialogResult result = await saveDialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        string sceneName = nameTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(sceneName))
        {
            return;
        }

        try
        {
            mainWindow.EngineHost.SaveCurrentScene(sceneName);
            mainWindow.SettingsService.Save(mainWindow.Settings);

            RefreshScenesList();

            StatusInfoBar.IsOpen = true;
            StatusInfoBar.Severity = InfoBarSeverity.Success;
            StatusInfoBar.Title = "Quick Palette";
            StatusInfoBar.Message = $"Zapisano scenę „{sceneName}”.";
        }
        catch (Exception ex)
        {
            StatusInfoBar.IsOpen = true;
            StatusInfoBar.Severity = InfoBarSeverity.Error;
            StatusInfoBar.Title = "Quick Palette";
            StatusInfoBar.Message = $"Nie udało się zapisać sceny: {ex.Message}";
        }
    }

    private async void RunSceneButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null || sender is not Button button || button.Tag is not string sceneId)
        {
            return;
        }

        SceneProfile? scene = mainWindow.Settings.Scenes.Find(s =>
            string.Equals(s.SceneId, sceneId, StringComparison.Ordinal));

        if (scene is null)
        {
            return;
        }

        button.IsEnabled = false;

        try
        {
            bool applied = await mainWindow.EngineHost.ApplySceneAsync(scene);

            if (applied)
            {
                // Odświeżamy stan radiobuttonów/paneli, żeby UI Dashboardu odzwierciedlał
                // tryb przywrócony przez scenę (np. przełączenie z WLED Effects na Static Color).
                isLoadingUi = true;

                try
                {
                    ApplyDisplayModeToUi(mainWindow.Settings.ActiveDisplayMode);

                    MasterBrightnessSlider.Value = mainWindow.Settings.MasterBrightnessPercent;
                    MasterBrightnessValueText.Text = $"{mainWindow.Settings.MasterBrightnessPercent}%";

                    if (mainWindow.Settings.ActiveDisplayMode == DisplayMode.StaticColor)
                    {
                        StaticColorPicker.Color = Windows.UI.Color.FromArgb(
                            255,
                            mainWindow.Settings.StaticColorR,
                            mainWindow.Settings.StaticColorG,
                            mainWindow.Settings.StaticColorB);
                        SyncColorSwatchButton(StaticColorSwatchButton, StaticColorPicker.Color);
                    }

                    if (mainWindow.Settings.ActiveDisplayMode == DisplayMode.AudioReactive)
                    {
                        ApplyAudioReactiveEffectToUi(mainWindow.Settings.AudioReactiveMode);
                        ApplyAudioReactiveSettingsToUi(mainWindow.Settings.AudioReactiveSettings);
                    }
                }
                finally
                {
                    isLoadingUi = false;
                }

                mainWindow.SettingsService.Save(mainWindow.Settings);

                StatusInfoBar.IsOpen = true;
                StatusInfoBar.Severity = InfoBarSeverity.Success;
                StatusInfoBar.Title = "Quick Palette";
                StatusInfoBar.Message = $"Uruchomiono scenę „{scene.Name}”.";
            }
            else
            {
                StatusInfoBar.IsOpen = true;
                StatusInfoBar.Severity = InfoBarSeverity.Error;
                StatusInfoBar.Title = "Quick Palette";
                StatusInfoBar.Message = $"Nie udało się uruchomić sceny „{scene.Name}”.";
            }
        }
        catch (Exception ex)
        {
            StatusInfoBar.IsOpen = true;
            StatusInfoBar.Severity = InfoBarSeverity.Error;
            StatusInfoBar.Title = "Quick Palette";
            StatusInfoBar.Message = $"Błąd podczas uruchamiania sceny: {ex.Message}";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void DeleteSceneButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null || sender is not Button button || button.Tag is not string sceneId)
        {
            return;
        }

        SceneProfile? scene = mainWindow.Settings.Scenes.Find(s =>
            string.Equals(s.SceneId, sceneId, StringComparison.Ordinal));

        if (scene is null)
        {
            return;
        }

        var confirmDialog = new ContentDialog
        {
            Title = "Usunąć scenę?",
            Content = $"Scena „{scene.Name}” zostanie trwale usunięta z Quick Palette.",
            PrimaryButtonText = "Usuń",
            CloseButtonText = "Anuluj",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot
        };

        ContentDialogResult result = await confirmDialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        bool removed = mainWindow.EngineHost.DeleteScene(sceneId);

        if (removed)
        {
            mainWindow.SettingsService.Save(mainWindow.Settings);
            RefreshScenesList();

            StatusInfoBar.IsOpen = true;
            StatusInfoBar.Severity = InfoBarSeverity.Informational;
            StatusInfoBar.Title = "Quick Palette";
            StatusInfoBar.Message = $"Usunięto scenę „{scene.Name}”.";
        }
    }

    private void CustomEffectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null) return;

        mainWindow.Settings.CustomEffect = CustomEffectComboBox.SelectedIndex switch
        {
            1 => AmbilightEngine.Core.SystemState.CustomAmbientEffect.Aurora,
            2 => AmbilightEngine.Core.SystemState.CustomAmbientEffect.Wave,
            3 => AmbilightEngine.Core.SystemState.CustomAmbientEffect.CpuThermal,
            _ => AmbilightEngine.Core.SystemState.CustomAmbientEffect.Fireplace
        };
        mainWindow.SettingsService.Save(mainWindow.Settings);
    }

    private void CustomEffectSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (CustomEffectSpeedValueText is not null && CustomEffectSpeedSlider is not null)
        {
            CustomEffectSpeedValueText.Text = $"{(int)Math.Round(CustomEffectSpeedSlider.Value)}%";
        }
        if (CustomEffectIntensityValueText is not null && CustomEffectIntensitySlider is not null)
        {
            CustomEffectIntensityValueText.Text = $"{(int)Math.Round(CustomEffectIntensitySlider.Value)}%";
        }

        if (isLoadingUi || mainWindow is null) return;

        mainWindow.Settings.CustomEffectSpeed = (int)Math.Round(CustomEffectSpeedSlider!.Value);
        mainWindow.Settings.CustomEffectIntensity = (int)Math.Round(CustomEffectIntensitySlider!.Value);
        mainWindow.SettingsService.Save(mainWindow.Settings);
    }
}