using System;
using System.Linq;
using System.Windows.Input;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using AmbilightEngine.Models;
using AmbilightEngine.Pages;
using AmbilightEngine.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT;
using WinRT.Interop;
using AmbilightEngine.Views;

namespace AmbilightEngine
{
    public sealed partial class MainWindow : Window
    {
        private readonly StartupRegistrationService startupRegistrationService = new();
        private readonly TrayIconBadgeService trayIconBadgeService = new();
        private EngineRunState? lastTrayBadgeState;
        public GlobalHotkeyService? GlobalHotkeyService { get; private set; }
        public OsdNotificationService? OsdService { get; private set; }
        public AppUpdateCheckResult? LatestAvailableUpdate { get; set; }
        private DesktopAcrylicController? acrylicController;
        private SystemBackdropConfiguration? backdropConfiguration;
        private bool isExitRequested;
        private bool isWindowVisible = true;

        public AmbilightSettings Settings { get; }
        public SettingsService SettingsService { get; }
        public AppEngineHost EngineHost { get; }
        public ISettingsApplyService SettingsApplyService { get; }
        public IWledDiagnosticsService WledDiagnosticsService { get; }
        public ICommand ShowCommand { get; }
        public ICommand ToggleWindowVisibilityCommand { get; }
        public ICommand OpenSettingsCommand { get; }
        public ICommand StartCommand { get; }
        public ICommand StopCommand { get; }
        public ICommand ToggleCommand { get; }
        public ICommand ExitCommand { get; }
        public Services.DynamicThemeService ThemeService { get; } = new Services.DynamicThemeService();

        public MainWindow()
        {
            InitializeComponent();
            Title = "Ambilight Engine";

            // NOWO: H.NotifyIcon w aplikacjach unpackaged (bez MSIX) wymaga jawnego
            // wywołania ForceCreate() - bez tego natywna ikona w zasobniku nigdy nie
            // powstaje. Wywołane zaraz po InitializeComponent, przed resztą
            // inicjalizacji, żeby ikona była gotowa możliwie najwcześniej.
            try
            {
                TrayIcon.ForceCreate();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DIAG] TrayIcon.ForceCreate nie powiodło się: {ex.Message}");
            }

            ShowCommand = new RelayCommand(() => RestoreWindow());
            ToggleWindowVisibilityCommand = new RelayCommand(() => ToggleWindowVisibility());
            OpenSettingsCommand = new RelayCommand(() => OpenSettingsFromTray());
            StartCommand = new RelayCommand(async () => await StartAmbilightAsync());
            StopCommand = new RelayCommand(() => StopAmbilight());
            ToggleCommand = new RelayCommand(async () => await ToggleAmbilightAsync());
            ExitCommand = new RelayCommand(() => ExitApplication());

            SettingsService = new SettingsService();
            Settings = SettingsService.Load();

            EngineHost = new AppEngineHost(Settings);
            SettingsApplyService = new SettingsApplyService(SettingsService, EngineHost);
            WledDiagnosticsService = new WledDiagnosticsService();

            startupRegistrationService.Apply(Settings.StartWithWindows, Settings.StartMinimizedToTray);

            EngineHost.StatusChanged += EngineHost_StatusChanged;
            EngineHost.ProfileChanged += EngineHost_ProfileChanged;
            UpdateGlobalStatus(EngineHost.CurrentStatus);
            RefreshSidebarWledInfo();

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            ApplyConfiguredTheme();
            EnsureAmbientBackdropSubscribed();

            Closed += MainWindow_Closed;
            Activated += MainWindow_Activated;
            Microsoft.Win32.SystemEvents.SessionEnding += OnSystemSessionEnding;

            NavView.SelectedItem = NavView.MenuItems[0];
            ContentFrame.Navigate(typeof(DashboardPage));
            UpdateTrayToolTip(EngineHost.CurrentStatus);
            StartStatusRefreshTimer();

            // NOWOŚĆ: połączenie z WLED (JSON API + DDP) startuje automatycznie razem
            // z aplikacją, niezależnie od tego, czy przechwytywanie ekranu jest aktywne.
            // Dzięki temu podgląd na żywo (WLED Peek) w Dashboard i Ustawieniach działa
            // od razu po otwarciu aplikacji, bez konieczności klikania "Start" na Dashboard.
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            // Skróty globalne: rejestrowane niezależnie od stanu połączenia z WLED, bo hwnd
            // jest już prawidłowy w tym miejscu. SetWindowSubclass (comctl32) współistnieje
            // bezpiecznie z WtsSessionMessageMonitor na tym samym HWND (różne SubclassId).
            InitializeGlobalHotkeys();

            InitializeOsdService();
            InitializeMqttIntegration();
            InitializeWebControlIntegration();
            _ = InitializeWledConnectionOnStartupAsync(hwnd);
            _ = CheckForUpdatesOnStartupAsync();

            // NOWOŚĆ: przy pierwszym uruchomieniu aplikacji (flaga HasCompletedCalibrationOnboarding
            // == false) automatycznie otwiera wizard kalibracji, żeby nowy użytkownik od razu
            // trafiał na dobrze dostrojony obraz. Odpalane raz, po pierwszej aktywacji okna -
            // odpina się od Activated natychmiast po pierwszym wywołaniu.
            Activated += MainWindow_FirstActivationCheckOnboarding;
        }
        // Ustawia kompaktowy rozmiar startowy okna (1040x700) i minimalny (900x600) przez
        // AppWindow.Resize/OverlappedPresenter.PreferredMinimumWidth/Height - to samo API,
        // które DesktopPeekWindow.xaml.cs już używa do własnego, mniejszego okna podglądu.
        // Wartości są w rzeczywistych pikselach ekranu (nie DIP) - przy typowym skalowaniu
        // 100% odpowiadają bezpośrednio wymiarom logicznym zawartości XAML.
        private void SetInitialWindowSize()
        {
            try
            {
                IntPtr hwnd = WindowNative.GetWindowHandle(this);
                WindowId windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
                AppWindow appWindow = AppWindow.GetFromWindowId(windowId);

                string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
                if (System.IO.File.Exists(iconPath))
                {
                    appWindow.SetIcon(iconPath);
                }

                appWindow.Resize(new SizeInt32(1040, 700));

                if (appWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.PreferredMinimumWidth = 900;
                    presenter.PreferredMinimumHeight = 600;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] SetInitialWindowSize: nie udało się ustawić rozmiaru okna: {ex.Message}");
            }
        }

        private void InitializeOsdService()
        {
            try
            {
                OsdService = new OsdNotificationService(Settings, DispatcherQueue);
                System.Diagnostics.Debug.WriteLine("[DIAG] OsdNotificationService zainicjalizowany.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DIAG] Nie udało się zainicjalizować OsdNotificationService: {ex.Message}");
            }
        }

        private async System.Threading.Tasks.Task CheckForUpdatesOnStartupAsync()
        {
            if (!Settings.CheckForUpdatesOnStartup)
            {
                return;
            }

            try
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                var service = new AppUpdateService();
                AppUpdateCheckResult result = await service.CheckForUpdatesAsync(AppVersion.Current).ConfigureAwait(false);
                if (result.IsSuccess && result.IsUpdateAvailable)
                {
                    LatestAvailableUpdate = result;
                    OsdService?.Show("\uE896", "Dostępna aktualizacja", $"Ambilight Engine v{result.LatestVersion}");
                }
            }
            catch
            {
                // Ciche sprawdzenie w tle nie może zakłócać pracy aplikacji.
            }
        }
        private async System.Threading.Tasks.Task InitializeWledConnectionOnStartupAsync(IntPtr hwnd)
        {
            try
            {
                bool connected = await EngineHost.EnsureWledConnectionAsync(hwnd);

                System.Diagnostics.Debug.WriteLine(
                    connected
                        ? "DIAG: Połączenie z WLED nawiązane automatycznie przy starcie aplikacji."
                        : "DIAG: Nie udało się automatycznie połączyć z WLED przy starcie.");

                if (!connected || !Settings.AutoStartAmbilight)
                {
                    return;
                }

                bool started = await StartConfiguredAutoStartModeAsync(hwnd);

                System.Diagnostics.Debug.WriteLine(
                    started
                        ? $"DIAG: Automatycznie uruchomiono tryb: {Settings.AutoStartDisplayMode}."
                        : $"DIAG: Nie udało się automatycznie uruchomić trybu: {Settings.AutoStartDisplayMode}.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"DIAG: Wyjątek podczas automatycznego uruchamiania Ambilight: {ex.Message}");
            }
        }
        private async System.Threading.Tasks.Task<bool> StartConfiguredAutoStartModeAsync(IntPtr hwnd)
        {
            try
            {
                // Tryb startowy: domyślnie ostatnio używany (ActiveDisplayMode zapisany przy
                // zamknięciu aplikacji), albo tryb wybrany jawnie w Ustawieniach > Start.
                // Wcześniej zawsze liczył się tylko AutoStartDisplayMode (domyślnie Video Sync),
                // więc po restarcie startował Video Sync, a Dashboard pokazywał zapisany tryb WLED.
                DisplayMode startMode = Settings.AutoStartUseLastMode
                    ? Settings.ActiveDisplayMode
                    : Settings.AutoStartDisplayMode;

                switch (startMode)
                {
                    case DisplayMode.StaticColor:
                        return await EngineHost.ActivateStaticColorAsync(
                            Settings.StaticColorR,
                            Settings.StaticColorG,
                            Settings.StaticColorB);

                    case DisplayMode.WledEffects:
                        // Jeśli ostatnio aktywny był preset/playlista WLED, przywracamy go
                        // zamiast surowego efektu FX (inaczej po restarcie preset znikał).
                        if (Settings.ActiveWledPresetId is int activePresetId)
                        {
                            return await EngineHost.ActivateWledPresetAsync(activePresetId, setDisplayMode: true);
                        }

                        var primaryColor = (
                            Settings.LastWledPrimaryColorR,
                            Settings.LastWledPrimaryColorG,
                            Settings.LastWledPrimaryColorB);

                        var secondaryColor = (
                            Settings.LastWledSecondaryColorR,
                            Settings.LastWledSecondaryColorG,
                            Settings.LastWledSecondaryColorB);

                        return await EngineHost.ActivateWledEffectAsync(
                            Settings.LastWledEffectId,
                            Settings.LastWledSpeed,
                            Settings.LastWledIntensity,
                            Settings.LastWledPaletteId,
                            primaryColor,
                            secondaryColor,
                            Settings.LastWledBrightness,
                            Settings.LastWledCustom1,
                            Settings.LastWledCustom2,
                            Settings.LastWledCustom3,
                            Settings.LastWledCheck1,
                            Settings.LastWledCheck2,
                            Settings.LastWledCheck3);

                    case DisplayMode.AudioReactive:
                        // Audio Reactive działa w potoku przechwytywania, więc najpierw startujemy
                        // przechwytywanie, a dopiero potem włączamy ostatni efekt audio.
                        if (!await EngineHost.StartCaptureAsync(hwnd))
                        {
                            return false;
                        }

                        return await EngineHost.ApplyAudioReactiveModeAsync(
                            Settings.AudioReactiveMode,
                            Settings.AudioReactiveSettings);

                    case DisplayMode.VideoSync:
                    default:
                        // Potok czyta ActiveDisplayMode na bieżąco, więc przy jawnie wybranym
                        // Video Sync ustawiamy tryb przed startem - inaczej przechwytywanie
                        // ruszyłoby z trybem zapisanym wcześniej (np. WLED Effects).
                        Settings.ActiveDisplayMode = DisplayMode.VideoSync;
                        return await EngineHost.StartCaptureAsync(hwnd);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"DIAG: Błąd podczas uruchamiania trybu autostartu: {ex.Message}");

                return false;
            }
        }
        public bool ShouldStartMinimizedToTray(string[] args)
        {
            if (args.Any(a => string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            // Ręczne uruchomienie .exe zawsze otwiera okno; start ukryty do zasobnika
            // następuje wyłącznie z argumentem --tray (przekazywanym przez autostart Windows).
            return args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
        }

        public void NavigateToSettings()
        {
            NavView.SelectedItem = NavView.MenuItems[2];
            ContentFrame.Navigate(typeof(SettingsPage));
        }

        public void NavigateToProfiles()
        {
            NavView.SelectedItem = NavView.MenuItems[1];
            ContentFrame.Navigate(typeof(ProfilesPage));
        }

        // NOWOŚĆ: nawigacja programowa do wizarda kalibracji (używana przez onboarding
        // przy pierwszym starcie). Szuka pozycji menu po Tag, więc jest odporna na to,
        // w którym miejscu listy dodałeś NavigationViewItem z Tag="calibration_wizard".
        public void NavigateToCalibrationWizard()
        {
            var overlay = new CalibrationOverlayWindow(this);
            overlay.Activate();
        }

        public void StartHiddenToTray()
        {
            HideWindowToTray();
        }

        private DispatcherTimer? statusRefreshTimer;

        public void ApplyConfiguredTheme()
        {
            RootGrid.RequestedTheme = Settings.ThemeMode switch
            {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

            bool isDarkMode = DynamicThemeService.ResolveIsDarkMode(Settings.ThemeMode);

            if (Settings.UseCustomTheme)
            {
                ThemeService.ApplyCustomTheme(Settings, isDarkMode);
            }
            else
            {
                ThemeService.ApplyTheme(
                    Settings.AccentThemeName,
                    isDarkMode,
                    Settings.UiCardStyle,
                    Settings.UiCardStyleStrength,
                    Settings.UiCardBlur,
                    Settings.UiButtonBlur);
            }

            UpdateBackdropForCustomTheme(Settings.UseCustomTheme);

            if (backdropConfiguration is not null)
            {
                backdropConfiguration.Theme = isDarkMode
                    ? SystemBackdropTheme.Dark
                    : SystemBackdropTheme.Light;
            }

            EnsureAmbientBackdropSubscribed();
            AmbientBackdropCanvas?.Invalidate();
        }

        public void RefreshSidebarWledInfo()
        {
            int ledCount = Settings.UseCustomZoneLayout
                ? Settings.TopLedCount + Settings.BottomLedCount + Settings.LeftLedCount + Settings.RightLedCount
                : Settings.LedCount;

            string ip = string.IsNullOrWhiteSpace(Settings.EspIpAddress) ? "Brak IP" : Settings.EspIpAddress;
            NavWledDetailsText.Text = $"{ip} · {ledCount} LED";

            bool isWledConnected = EngineHost.IsRunning;
            NavWledStatusText.Text = isWledConnected ? "Połączono" : "Rozłączono";
            NavWledStatusText.Foreground = isWledConnected
                ? (Brush)Application.Current.Resources["M3SuccessBrush"]
                : (Brush)Application.Current.Resources["M3OnSurfaceVariantBrush"];

            string diag = EngineHost.CaptureDiagnosticsSummary;
            NavCaptureDiagnosticsText.Text = diag
                .Replace("GPU Downscaling: ", "GPU ")
                .Replace("Pełna rozdzielczość: ", "CPU ")
                .Replace("Przechwytywanie nieaktywne", "Capture: wył.");
            ToolTipService.SetToolTip(NavWledStatusCard, diag);
        }

        private void StartStatusRefreshTimer()
        {
            statusRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            statusRefreshTimer.Tick += (_, _) =>
            {
                double fps = EngineHost.CaptureFps > 0 ? EngineHost.CaptureFps : EngineHost.SendFps;
                GlobalFpsText.Text = EngineHost.IsCapturing || EngineHost.CurrentStatus.State == EngineRunState.Running
                    ? $"{Math.Round(fps):0} FPS"
                    : "0 FPS";
                ToolTipService.SetToolTip(
                    GlobalStatusButton,
                    $"Kliknij, aby uruchomić lub zatrzymać Ambilight\n{EngineHost.CaptureDiagnosticsSummary}");
                RefreshSidebarWledInfo();
            };
            statusRefreshTimer.Start();
        }

        private void EngineHost_ProfileChanged(string profileName)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                TitleProfileNameText.Text = string.IsNullOrWhiteSpace(profileName) ? "Domyślny" : profileName;
            });
        }

        // Przełącza pomiędzy systemowym efektem Mica a jednolitym, niestandardowym tłem okna.
        // Wywoływane przy starcie aplikacji oraz za każdym razem, gdy użytkownik zmienia
        // ustawienie "Użyj własnego motywu", kolor tła okna lub styl tła w Ustawieniach ogólnych.
        public void UpdateBackdropForCustomTheme(bool useCustomTheme)
        {
            bool isDarkMode = DynamicThemeService.ResolveIsDarkMode(Settings.ThemeMode);
            double glassOpacity = Math.Clamp(
                Settings.UiGlassOpacity > 1.0 ? Settings.UiGlassOpacity / 100.0 : Settings.UiGlassOpacity,
                0.0,
                1.0);

            TrySetAcrylicBackdrop(useCustomTheme, isDarkMode, glassOpacity);

            if (useCustomTheme)
            {
                // Widoczność gradientu stylu tła kontrolowana niezależnym suwakiem UiBackgroundStyleIntensity,
                // dzięki czemu style tła (Aurora, AmbientHalo itd.) pozostają wyraźne ponad akrylem pulpitu.
                Brush customBrush = BuildCustomBackgroundBrush(isDarkMode);
                double bgIntensity = Math.Clamp(
                    Settings.UiBackgroundStyleIntensity > 1.0
                        ? Settings.UiBackgroundStyleIntensity / 100.0
                        : Settings.UiBackgroundStyleIntensity,
                    0.0,
                    1.0);
                if (acrylicController is not null)
                {
                    customBrush.Opacity = bgIntensity;
                }
                RootGrid.Background = customBrush;
            }
            else
            {
                RootGrid.Background = acrylicController is not null
                    ? new SolidColorBrush(Colors.Transparent)
                    : (Brush)Application.Current.Resources["M3WindowBackgroundBrush"];
            }
        }

        private Brush BuildCustomBackgroundBrush(bool isDarkMode)
        {
            var baseColor = Windows.UI.Color.FromArgb(
                Settings.CustomWindowBackgroundA,
                Settings.CustomWindowBackgroundR,
                Settings.CustomWindowBackgroundG,
                Settings.CustomWindowBackgroundB);

            var accentColor = Windows.UI.Color.FromArgb(
                Settings.CustomBackgroundAccentA,
                Settings.CustomBackgroundAccentR,
                Settings.CustomBackgroundAccentG,
                Settings.CustomBackgroundAccentB);

            if (!isDarkMode)
            {
                baseColor = DynamicThemeService.AdaptSurfaceForThemeMode(baseColor, false, isCard: false);
                return Settings.CustomBackgroundStyle switch
                {
                    "PureDark" => new SolidColorBrush(baseColor),
                    "SoftGradient" => new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 1),
                        GradientStops =
                        {
                            new GradientStop { Color = Lighten(baseColor, 0.25), Offset = 0 },
                            new GradientStop { Color = baseColor, Offset = 1 }
                        }
                    },
                    "AmbientHalo" or "Studio" or "VelvetGlow" => new RadialGradientBrush
                    {
                        Center = new Windows.Foundation.Point(0.5, 0.35),
                        RadiusX = 0.9,
                        RadiusY = 0.9,
                        GradientStops =
                        {
                            new GradientStop { Color = Blend(baseColor, accentColor, 0.14), Offset = 0 },
                            new GradientStop { Color = baseColor, Offset = 0.65 },
                            new GradientStop { Color = Lighten(baseColor, 0.2), Offset = 1 }
                        }
                    },
                    _ => new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 1),
                        GradientStops =
                        {
                            new GradientStop { Color = Lighten(baseColor, 0.2), Offset = 0 },
                            new GradientStop { Color = Blend(baseColor, accentColor, 0.10), Offset = 1 }
                        }
                    }
                };
            }

            return Settings.CustomBackgroundStyle switch
            {
                "PureDark" => new SolidColorBrush(Darken(baseColor, 0.72)),

                "SoftGradient" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = baseColor, Offset = 0 },
                        new GradientStop { Color = Darken(baseColor, 0.35), Offset = 1 }
                    }
                },

                "AmbientHalo" => new RadialGradientBrush
                {
                    GradientStops =
                    {
                        new GradientStop { Color = Lighten(baseColor, 0.15), Offset = 0 },
                        new GradientStop { Color = baseColor, Offset = 0.6 },
                        new GradientStop { Color = Darken(baseColor, 0.4), Offset = 1 }
                    }
                },

                "Graphite" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 0.4),
                    GradientStops =
                    {
                        new GradientStop { Color = Desaturate(Lighten(baseColor, 0.08), 0.6), Offset = 0 },
                        new GradientStop { Color = Desaturate(baseColor, 0.7), Offset = 0.5 },
                        new GradientStop { Color = Desaturate(Darken(baseColor, 0.3), 0.5), Offset = 1 }
                    }
                },

                "DeepSpace" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Darken(baseColor, 0.5), Offset = 0 },
                        new GradientStop { Color = Darken(baseColor, 0.15), Offset = 1 }
                    }
                },

                "WarmDusk" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0.2, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Darken(baseColor, 0.35), Offset = 0 },
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.48), Offset = 0.58 },
                        new GradientStop { Color = Blend(accentColor, Windows.UI.Color.FromArgb(255, 249, 115, 22), 0.35), Offset = 1 }
                    }
                },

                "Aurora" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Darken(baseColor, 0.48), Offset = 0 },
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.56), Offset = 0.4 },
                        new GradientStop { Color = Blend(accentColor, Windows.UI.Color.FromArgb(255, 34, 211, 238), 0.35), Offset = 0.72 },
                        new GradientStop { Color = Darken(baseColor, 0.32), Offset = 1 }
                    }
                },

                "Studio" => new RadialGradientBrush
                {
                    Center = new Windows.Foundation.Point(0.5, 0.32),
                    RadiusX = 0.85,
                    RadiusY = 0.85,
                    GradientStops =
                    {
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.45), Offset = 0 },
                        new GradientStop { Color = baseColor, Offset = 0.52 },
                        new GradientStop { Color = Darken(baseColor, 0.45), Offset = 1 }
                    }
                },

                "ContrastLayered" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Lighten(baseColor, 0.16), Offset = 0 },
                        new GradientStop { Color = Lighten(baseColor, 0.12), Offset = 0.31 },
                        new GradientStop { Color = Darken(baseColor, 0.25), Offset = 0.33 },
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.28), Offset = 0.65 },
                        new GradientStop { Color = Darken(baseColor, 0.58), Offset = 0.67 },
                        new GradientStop { Color = Darken(baseColor, 0.65), Offset = 1 }
                    }
                },

                "VelvetGlow" => new RadialGradientBrush
                {
                    Center = new Windows.Foundation.Point(0.5, 0.5),
                    RadiusX = 0.8,
                    RadiusY = 0.8,
                    GradientStops =
                    {
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.52), Offset = 0 },
                        new GradientStop { Color = Darken(baseColor, 0.42), Offset = 0.6 },
                        new GradientStop { Color = Darken(baseColor, 0.8), Offset = 1 }
                    }
                },

                "NeonMesh" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.55), Offset = 0 },
                        new GradientStop { Color = Darken(baseColor, 0.45), Offset = 0.48 },
                        new GradientStop { Color = Blend(accentColor, Windows.UI.Color.FromArgb(255, 56, 189, 248), 0.35), Offset = 1 }
                    }
                },

                "SunsetGlow" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Blend(Darken(baseColor, 0.25), Windows.UI.Color.FromArgb(255, 194, 65, 12), 0.45), Offset = 0 },
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.55), Offset = 0.52 },
                        new GradientStop { Color = Blend(Darken(baseColor, 0.35), accentColor, 0.7), Offset = 1 }
                    }
                },

                "EmeraldMist" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Blend(baseColor, Windows.UI.Color.FromArgb(255, 16, 185, 129), 0.42), Offset = 0 },
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.38), Offset = 0.5 },
                        new GradientStop { Color = Darken(baseColor, 0.42), Offset = 1 }
                    }
                },

                "LiquidOrbs" => new RadialGradientBrush
                {
                    Center = new Windows.Foundation.Point(0.28, 0.28),
                    RadiusX = 0.9,
                    RadiusY = 0.9,
                    GradientStops =
                    {
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.56), Offset = 0 },
                        new GradientStop { Color = Darken(baseColor, 0.52), Offset = 0.55 },
                        new GradientStop { Color = Darken(baseColor, 0.78), Offset = 1 }
                    }
                },

                "PrismWave" => new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 1),
                    EndPoint = new Windows.Foundation.Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = Darken(baseColor, 0.32), Offset = 0 },
                        new GradientStop { Color = Blend(baseColor, accentColor, 0.52), Offset = 0.48 },
                        new GradientStop { Color = Blend(accentColor, Windows.UI.Color.FromArgb(255, 6, 182, 212), 0.38), Offset = 1 }
                    }
                },

                "MidnightBloom" => new RadialGradientBrush
                {
                    Center = new Windows.Foundation.Point(0.7, 0.25),
                    RadiusX = 0.85,
                    RadiusY = 0.85,
                    GradientStops =
                    {
                        new GradientStop { Color = Blend(accentColor, Lighten(baseColor, 0.25), 0.35), Offset = 0 },
                        new GradientStop { Color = Blend(Darken(baseColor, 0.35), accentColor, 0.28), Offset = 0.55 },
                        new GradientStop { Color = Darken(baseColor, 0.75), Offset = 1 }
                    }
                },

                _ => new SolidColorBrush(baseColor)
            };
        }

        private static Windows.UI.Color Blend(Windows.UI.Color color, Windows.UI.Color target, double t)
        {
            return Windows.UI.Color.FromArgb(
                255,
                (byte)(color.R + (target.R - color.R) * t),
                (byte)(color.G + (target.G - color.G) * t),
                (byte)(color.B + (target.B - color.B) * t));
        }

        private static Windows.UI.Color Desaturate(Windows.UI.Color color, double amount)
        {
            byte gray = (byte)(color.R * 0.299 + color.G * 0.587 + color.B * 0.114);
            return Windows.UI.Color.FromArgb(
                255,
                (byte)(color.R + (gray - color.R) * amount),
                (byte)(color.G + (gray - color.G) * amount),
                (byte)(color.B + (gray - color.B) * amount));
        }

        private static Windows.UI.Color Darken(Windows.UI.Color color, double amount)
        {
            return Windows.UI.Color.FromArgb(
                255,
                (byte)(color.R * (1 - amount)),
                (byte)(color.G * (1 - amount)),
                (byte)(color.B * (1 - amount)));
        }

        private static Windows.UI.Color Lighten(Windows.UI.Color color, double amount)
        {
            return Windows.UI.Color.FromArgb(
                255,
                (byte)(color.R + (255 - color.R) * amount),
                (byte)(color.G + (255 - color.G) * amount),
                (byte)(color.B + (255 - color.B) * amount));
        }

        private void EngineHost_StatusChanged(EngineStatusInfo status)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateGlobalStatus(status);
                UpdateTrayToolTip(status);
            });
        }

        private void UpdateGlobalStatus(EngineStatusInfo status)
        {
            GlobalStatusText.Text = status.State switch
            {
                EngineRunState.Starting => "Uruchamianie",
                EngineRunState.Running => "Aktywny",
                EngineRunState.Ambient => "Ambient",
                EngineRunState.Error => "Błąd",
                _ => "Gotowy"
            };

            Windows.UI.Color dotColor = status.State switch
            {
                EngineRunState.Running => Windows.UI.Color.FromArgb(255, 52, 211, 153),
                EngineRunState.Ambient or EngineRunState.Starting => Windows.UI.Color.FromArgb(255, 251, 191, 36),
                EngineRunState.Error => Windows.UI.Color.FromArgb(255, 248, 113, 113),
                _ => Windows.UI.Color.FromArgb(255, 148, 163, 184)
            };

            GlobalStatusDot.Fill = new SolidColorBrush(dotColor);

            double fps = EngineHost.CaptureFps > 0 ? EngineHost.CaptureFps : EngineHost.SendFps;
            GlobalFpsText.Text = status.State == EngineRunState.Running
                ? $"{Math.Round(fps):0} FPS"
                : "0 FPS";

            RefreshSidebarWledInfo();
        }

        private void UpdateTrayToolTip(EngineStatusInfo status)
        {
            string statusText = status.State switch
            {
                EngineRunState.Starting => "Uruchamianie",
                EngineRunState.Running => "Aktywny",
                EngineRunState.Ambient => "Ambient",
                EngineRunState.Error => "Błąd",
                _ => "Gotowy"
            };

            if (TrayIcon is not null)
            {
                try
                {
                    TrayIcon.ToolTipText = $"Ambilight Engine - {statusText}";
                }
                catch
                {
                    // Ignorujemy błąd aktualizacji podpowiedzi, jeśli ikona w zasobniku nie została utworzona.
                }

                if (lastTrayBadgeState != status.State)
                {
                    lastTrayBadgeState = status.State;
                    _ = UpdateTrayBadgeIconAsync(status.State);
                }
            }
        }

        private async System.Threading.Tasks.Task UpdateTrayBadgeIconAsync(EngineRunState state)
        {
            try
            {
                Uri? iconUri = await trayIconBadgeService.GetIconUriAsync(state);
                if (iconUri is null)
                {
                    return;
                }

                DispatcherQueue.TryEnqueue(() =>
                {
                    if (lastTrayBadgeState != state || TrayIcon is null)
                    {
                        return;
                    }

                    try
                    {
                        TrayIcon.IconSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(iconUri);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[DIAG] UpdateTrayBadgeIconAsync: {ex.Message}");
                    }
                });
            }
            catch
            {
                // Ignorujemy błąd generowania ikony statusu.
            }
        }

        private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
        {
            Activated -= MainWindow_Activated;
            UpdateTrayToolTip(EngineHost.CurrentStatus);
        }

        // NOWOŚĆ: przy pierwszej aktywacji okna sprawdza flagę HasCompletedCalibrationOnboarding
        // i jeśli onboarding nie został jeszcze zakończony, automatycznie otwiera wizard
        // kalibracji. Odpina się od Activated natychmiast, żeby nie odpalać się powtórnie.
        private void MainWindow_FirstActivationCheckOnboarding(object sender, WindowActivatedEventArgs args)
        {
            Activated -= MainWindow_FirstActivationCheckOnboarding;

            if (!Settings.HasCompletedCalibrationOnboarding)
            {
                NavigateToCalibrationWizard();
            }
        }

        private void TrySetAcrylicBackdrop(bool useCustomTheme, bool isDarkMode, double glassOpacity)
        {
            if (!DesktopAcrylicController.IsSupported())
            {
                return;
            }

            if (acrylicController is null)
            {
                backdropConfiguration = new SystemBackdropConfiguration
                {
                    IsInputActive = true,
                    Theme = isDarkMode ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light
                };

                acrylicController = new DesktopAcrylicController
                {
                    Kind = DesktopAcrylicKind.Thin
                };

                acrylicController.AddSystemBackdropTarget(this.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>());
                acrylicController.SetSystemBackdropConfiguration(backdropConfiguration);
            }
            else if (backdropConfiguration is not null)
            {
                backdropConfiguration.Theme = isDarkMode ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
            }

            Windows.UI.Color tintColor = useCustomTheme
                ? Windows.UI.Color.FromArgb(255, Settings.CustomWindowBackgroundR, Settings.CustomWindowBackgroundG, Settings.CustomWindowBackgroundB)
                : (isDarkMode ? Windows.UI.Color.FromArgb(255, 16, 18, 24) : Windows.UI.Color.FromArgb(255, 244, 246, 250));

            if (!isDarkMode && useCustomTheme)
            {
                tintColor = DynamicThemeService.AdaptSurfaceForThemeMode(tintColor, false, isCard: false);
            }

            acrylicController.TintColor = tintColor;
            acrylicController.FallbackColor = tintColor;
            acrylicController.TintOpacity = (float)Math.Clamp(0.65 - (glassOpacity * 0.52), 0.08, 0.72);
            acrylicController.LuminosityOpacity = (float)Math.Clamp(0.55 - (glassOpacity * 0.42), 0.12, 0.65);
        }

        private void DisableBackdrop()
        {
            if (acrylicController is null)
            {
                return;
            }

            acrylicController.RemoveAllSystemBackdropTargets();
            acrylicController.Dispose();
            acrylicController = null;
            backdropConfiguration = null;
        }

        private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (args.SelectedItem is not NavigationViewItem item)
            {
                return;
            }

            string? tag = item.Tag?.ToString();
            if (tag == "dashboard")
            {
                ContentFrame.Navigate(typeof(DashboardPage));
            }
            else if (tag == "settings")
            {
                ContentFrame.Navigate(typeof(SettingsPage));
            }
            else if (tag == "profiles")
            {
                ContentFrame.Navigate(typeof(ProfilesPage));
            }
        }

        public void OpenCalibrationWizard()
        {
            var overlay = new CalibrationOverlayWindow(this);
            overlay.Activate();
        }

        public void OpenProfilesPage()
        {
            if (NavView.MenuItems.Count > 1)
            {
                NavView.SelectedItem = NavView.MenuItems[1];
            }
            ContentFrame.Navigate(typeof(ProfilesPage));
        }

        private bool hasAppliedShutdownHandoff;

        private void OnSystemSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e)
        {
            ExecuteWledShutdownHandoffOnce();
        }

        private void ExecuteWledShutdownHandoffOnce()
        {
            if (hasAppliedShutdownHandoff) return;
            hasAppliedShutdownHandoff = true;

            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(1600));
                System.Threading.Tasks.Task.Run(() => EngineHost.ApplyShutdownWledBehaviorAsync(cts.Token)).Wait(1600);
            }
            catch
            {
            }
        }

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            if (!isExitRequested && Settings.CloseToTray)
            {
                args.Handled = true;
                HideWindowToTray();
                return;
            }

            Microsoft.Win32.SystemEvents.SessionEnding -= OnSystemSessionEnding;
            ExecuteWledShutdownHandoffOnce();

            SettingsService.Save(Settings);
            startupRegistrationService.Apply(Settings.StartWithWindows, Settings.StartMinimizedToTray);
            DisposeMqttIntegration();
            WebService?.Dispose();
            ReleaseAmbientBackdropSubscription();
            EngineHost.Dispose();
            acrylicController?.Dispose();
            OsdService?.Dispose();
        }

        private IDisposable? ambientBackdropSubscription;
        private string? ambientSubscribedIp;
        private readonly Windows.UI.Color[] ambientLedZones = new Windows.UI.Color[6];
        private bool hasAmbientLiveLedColors;
        private long lastAmbientInvalidateTickMs;

        private void EnsureAmbientBackdropSubscribed()
        {
            string? ip = Settings.EspIpAddress;
            if (ambientBackdropSubscription is not null &&
                string.Equals(ambientSubscribedIp, ip, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ReleaseAmbientBackdropSubscription();
            if (string.IsNullOrWhiteSpace(ip))
            {
                return;
            }

            ambientSubscribedIp = ip;
            ambientBackdropSubscription = WledLivePreviewHub.Instance.Subscribe(
                ip,
                OnAmbientBackdropColorsReceived,
                _ => { });
        }

        private void ReleaseAmbientBackdropSubscription()
        {
            ambientBackdropSubscription?.Dispose();
            ambientBackdropSubscription = null;
            ambientSubscribedIp = null;
        }

        private void OnAmbientBackdropColorsReceived(RgbColor[] colors)
        {
            if (colors is null || colors.Length == 0 || !isWindowVisible)
            {
                return;
            }

            long now = Environment.TickCount64;
            if (now - lastAmbientInvalidateTickMs < 48)
            {
                return;
            }

            lastAmbientInvalidateTickMs = now;
            int n = colors.Length;
            int[] sampleIndices =
            {
                0,
                Math.Min(n - 1, n / 6),
                Math.Min(n - 1, n / 3),
                Math.Min(n - 1, n / 2),
                Math.Min(n - 1, (n * 2) / 3),
                Math.Min(n - 1, (n * 5) / 6)
            };

            var sampled = new Windows.UI.Color[6];
            bool anyLit = false;
            for (int i = 0; i < 6; i++)
            {
                RgbColor c = colors[sampleIndices[i]];
                byte max = Math.Max(c.R, Math.Max(c.G, c.B));
                if (max >= 10)
                {
                    anyLit = true;
                }
                sampled[i] = Windows.UI.Color.FromArgb(255, c.R, c.G, c.B);
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                hasAmbientLiveLedColors = anyLit;
                for (int i = 0; i < 6; i++)
                {
                    // Plynne wygladzanie przejsc poświaty pod kartami
                    ambientLedZones[i] = LerpColor(ambientLedZones[i], sampled[i], 0.35f);
                }
                AmbientBackdropCanvas?.Invalidate();
            });
        }

        private void AmbientBackdropCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
        {
            if (!isWindowVisible)
            {
                return;
            }

            float width = (float)sender.ActualWidth;
            float height = (float)sender.ActualHeight;
            if (width <= 2f || height <= 2f)
            {
                return;
            }

            bool isDarkMode = DynamicThemeService.ResolveIsDarkMode(Settings.ThemeMode);
            Windows.UI.Color primaryAccent = GetThemeResourceColor("M3PrimaryColor", Windows.UI.Color.FromArgb(255, 99, 102, 241));
            Windows.UI.Color secondaryAccent = Settings.UseCustomTheme
                ? Windows.UI.Color.FromArgb(255, Settings.CustomBackgroundAccentR, Settings.CustomBackgroundAccentG, Settings.CustomBackgroundAccentB)
                : GetThemeResourceColor("M3TertiaryColor", Windows.UI.Color.FromArgb(255, 236, 72, 153));

            double intensity = Settings.UseCustomTheme
                ? Math.Clamp(Settings.UiBackgroundStyleIntensity > 1.0 ? Settings.UiBackgroundStyleIntensity / 100.0 : Settings.UiBackgroundStyleIntensity, 0.15, 1.0)
                : 0.85;

            if (Settings.UseCustomTheme)
            {
                (primaryAccent, secondaryAccent) = ResolveBackdropOrbColors(Settings.CustomBackgroundStyle, primaryAccent, secondaryAccent);
            }

            byte baseAlpha = (byte)Math.Clamp((isDarkMode ? 105 : 82) * intensity, 26, 150);
            byte ledAlpha = (byte)Math.Clamp((isDarkMode ? 128 : 96) * intensity, 38, 170);

            using var commandList = new CanvasCommandList(sender);
            using (CanvasDrawingSession cl = commandList.CreateDrawingSession())
            {
                if (!Settings.UseCustomTheme || !string.Equals(Settings.CustomBackgroundStyle, "PureDark", StringComparison.OrdinalIgnoreCase))
                {
                    // Bazowe miekkie plamy swiatla motywu i wybranego stylu tla
                    cl.FillEllipse(width * 0.18f, height * 0.24f, width * 0.27f, height * 0.29f,
                        Windows.UI.Color.FromArgb(baseAlpha, primaryAccent.R, primaryAccent.G, primaryAccent.B));
                    cl.FillEllipse(width * 0.82f, height * 0.74f, width * 0.29f, height * 0.31f,
                        Windows.UI.Color.FromArgb((byte)(baseAlpha * 0.90), secondaryAccent.R, secondaryAccent.G, secondaryAccent.B));

                    if (Settings.UseCustomTheme &&
                        (string.Equals(Settings.CustomBackgroundStyle, "LiquidOrbs", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(Settings.CustomBackgroundStyle, "NeonMesh", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(Settings.CustomBackgroundStyle, "PrismWave", StringComparison.OrdinalIgnoreCase)))
                    {
                        cl.FillEllipse(width * 0.54f, height * 0.42f, width * 0.22f, height * 0.24f,
                            Windows.UI.Color.FromArgb((byte)(baseAlpha * 0.75), primaryAccent.R, secondaryAccent.G, secondaryAccent.B));
                    }
                }

                // Rozlana poswiata z aktualnych stref LED Ambilight
                if (hasAmbientLiveLedColors)
                {
                    (float x, float y)[] anchors =
                    {
                        (width * 0.10f, height * 0.50f),
                        (width * 0.28f, height * 0.14f),
                        (width * 0.68f, height * 0.14f),
                        (width * 0.90f, height * 0.48f),
                        (width * 0.70f, height * 0.88f),
                        (width * 0.30f, height * 0.86f)
                    };

                    for (int i = 0; i < 6; i++)
                    {
                        Windows.UI.Color z = ambientLedZones[i];
                        byte max = Math.Max(z.R, Math.Max(z.G, z.B));
                        if (max < 10)
                        {
                            continue;
                        }

                        byte a = (byte)Math.Clamp((max / 255.0) * ledAlpha, 12, ledAlpha);
                        cl.FillEllipse(anchors[i].x, anchors[i].y, width * 0.22f, height * 0.25f,
                            Windows.UI.Color.FromArgb(a, z.R, z.G, z.B));
                    }
                }
            }

            using var blur = new GaussianBlurEffect
            {
                Source = commandList,
                BlurAmount = 40f,
                BorderMode = EffectBorderMode.Soft,
                Optimization = EffectOptimization.Speed
            };
            args.DrawingSession.DrawImage(blur);
        }

        private static (Windows.UI.Color Primary, Windows.UI.Color Secondary) ResolveBackdropOrbColors(
            string? style,
            Windows.UI.Color defaultPrimary,
            Windows.UI.Color defaultSecondary)
        {
            return style switch
            {
                "SunsetGlow" => (Blend(defaultPrimary, Windows.UI.Color.FromArgb(255, 249, 115, 22), 0.55), Blend(defaultSecondary, Windows.UI.Color.FromArgb(255, 236, 72, 153), 0.55)),
                "EmeraldMist" => (Blend(defaultPrimary, Windows.UI.Color.FromArgb(255, 16, 185, 129), 0.55), Blend(defaultSecondary, Windows.UI.Color.FromArgb(255, 20, 184, 166), 0.55)),
                "NeonMesh" => (Blend(defaultPrimary, Windows.UI.Color.FromArgb(255, 56, 189, 248), 0.5), Blend(defaultSecondary, Windows.UI.Color.FromArgb(255, 236, 72, 153), 0.5)),
                "PrismWave" => (Blend(defaultPrimary, Windows.UI.Color.FromArgb(255, 99, 102, 241), 0.45), Blend(defaultSecondary, Windows.UI.Color.FromArgb(255, 6, 182, 212), 0.55)),
                "MidnightBloom" => (Blend(defaultPrimary, Windows.UI.Color.FromArgb(255, 139, 92, 246), 0.5), Blend(defaultSecondary, Windows.UI.Color.FromArgb(255, 244, 63, 94), 0.45)),
                "WarmDusk" => (Blend(defaultPrimary, Windows.UI.Color.FromArgb(255, 245, 158, 11), 0.5), defaultSecondary),
                "Aurora" => (Blend(defaultPrimary, Windows.UI.Color.FromArgb(255, 34, 211, 238), 0.45), Blend(defaultSecondary, Windows.UI.Color.FromArgb(255, 168, 85, 247), 0.5)),
                _ => (defaultPrimary, defaultSecondary)
            };
        }

        private static Windows.UI.Color GetThemeResourceColor(string key, Windows.UI.Color fallback)
        {
            if (Application.Current.Resources.TryGetValue(key, out var val) && val is Windows.UI.Color c)
            {
                return c;
            }
            return fallback;
        }

        private static Windows.UI.Color LerpColor(Windows.UI.Color from, Windows.UI.Color to, float t)
        {
            return Windows.UI.Color.FromArgb(
                255,
                (byte)(from.R + (to.R - from.R) * t),
                (byte)(from.G + (to.G - from.G) * t),
                (byte)(from.B + (to.B - from.B) * t));
        }

        private void InitializeGlobalHotkeys()
        {
            try
            {
                GlobalHotkeyService = new GlobalHotkeyService(this);
                GlobalHotkeyService.LoadFromSettings(Settings.Hotkeys ?? HotkeySettings.CreateDefault());
                GlobalHotkeyService.HotkeyPressed += OnGlobalHotkeyPressed;

                System.Diagnostics.Debug.WriteLine("[DIAG] GlobalHotkeyService zainicjalizowany.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DIAG] Nie udało się zainicjalizować GlobalHotkeyService: {ex.Message}");
            }
        }

        private void OnGlobalHotkeyPressed(string actionId)
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    // NOWOŚĆ: aktywacja profilu aplikacji przez globalny skrót. Sprawdzane
                    // przed switch, bo ActionId profili jest dynamiczny (profile.activate:{Id})
                    // i nie należy do zamkniętego zbioru stałych HotkeyActionIds.
                    if (HotkeyActionIds.TryGetProfileId(actionId, out string profileId))
                    {
                        Core.Models.AppProfile? profile = Settings.Profiles.Find(p =>
                            string.Equals(p.ProfileId, profileId, StringComparison.Ordinal));

                        if (profile is null)
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[DIAG] Skrót profilu: nie znaleziono profilu o ProfileId='{profileId}'.");

                            return;
                        }

                        EngineHost.ActivateProfile(profile, "skrót globalny");

                        OsdService?.Show(
                            "\uE8FC",
                            "Profil aktywny",
                            profile.DisplayName);

                        return;
                    }

                    switch (actionId)
                    {
                        case HotkeyActionIds.ToggleEngine:
                            bool wasCapturing = EngineHost.IsCapturing;
                            await ToggleAmbilightAsync();

                            OsdService?.Show(
                                wasCapturing ? "\uE71A" : "\uE768",
                                wasCapturing ? "Ambilight zatrzymany" : "Ambilight uruchomiony");
                            break;

                        case HotkeyActionIds.CycleMode:
                            bool cycled = await EngineHost.CycleDisplayModeAsync();

                            if (cycled)
                            {
                                string modeLabel = Settings.ActiveDisplayMode switch
                                {
                                    AmbilightEngine.Core.SystemState.DisplayMode.StaticColor => "Static Color",
                                    AmbilightEngine.Core.SystemState.DisplayMode.WledEffects => "WLED Effects",
                                    _ => "Video Sync"
                                };

                                OsdService?.Show("\uE7F4", "Tryb wyświetlania", modeLabel);
                            }
                            break;

                        case HotkeyActionIds.Blackout:
                            bool blackoutToggled = await EngineHost.ToggleBlackoutAsync();

                            if (blackoutToggled)
                            {
                                OsdService?.Show("\uE7E8", "Blackout");
                            }
                            break;

                        case HotkeyActionIds.CycleWhitePreset:
                            int kelvin = EngineHost.CycleWhitePreset();

                            if (kelvin > 0)
                            {
                                OsdService?.Show("\uE706", "Temperatura światła", $"{kelvin}K");
                            }
                            break;

                        case HotkeyActionIds.BrightnessUp:
                            bool increased = await EngineHost.IncreaseMasterBrightnessAsync();

                            if (increased)
                            {
                                OsdService?.Show("\uE706", "Jasność główna", $"{Settings.MasterBrightnessPercent}%");
                            }
                            break;

                        case HotkeyActionIds.BrightnessDown:
                            bool decreased = await EngineHost.DecreaseMasterBrightnessAsync();

                            if (decreased)
                            {
                                OsdService?.Show("\uE706", "Jasność główna", $"{Settings.MasterBrightnessPercent}%");
                            }
                            break;

                        default:
                            System.Diagnostics.Debug.WriteLine($"[DIAG] Nieobsłużona akcja skrótu: {actionId}");
                            break;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[DIAG] Błąd obsługi skrótu {actionId}: {ex.Message}");
                }
            });
        }

        private void RestoreWindow()
        {
            ShowAndFocusWindow();
            isWindowVisible = true;

            if (ContentFrame.Content is null)
            {
                NavView.SelectedItem = NavView.MenuItems[0];
                ContentFrame.Navigate(typeof(DashboardPage));
            }
        }

        private void ToggleWindowVisibility()
        {
            RestoreWindow();
        }

        private void OpenSettingsFromTray()
        {
            ShowAndFocusWindow();
            isWindowVisible = true;
            NavView.SelectedItem = NavView.MenuItems[2];
            ContentFrame.Navigate(typeof(SettingsPage));
        }

        private void ShowDashboardFromTray()
        {
            ShowAndFocusWindow();
            isWindowVisible = true;
            NavView.SelectedItem = NavView.MenuItems[0];
            ContentFrame.Navigate(typeof(DashboardPage));
        }

        private void HideWindowToTray()
        {
            AppWindow.Hide();
            isWindowVisible = false;
            statusRefreshTimer?.Stop();
            ReleaseAmbientBackdropSubscription();
        }

        private void ShowAndFocusWindow()
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            AppWindow.Show();
            AppWindow.MoveInZOrderAtTop();

            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            PInvokeHelpers.ForceForegroundWindow(hwnd);

            Activate();

            isWindowVisible = true;
            statusRefreshTimer?.Start();
            EnsureAmbientBackdropSubscribed();
            AmbientBackdropCanvas?.Invalidate();
        }

        // NOWOŚĆ: te trzy metody sterują TYLKO przechwytywaniem ekranu (StartCaptureAsync/
        // StopCapture) - połączenie z WLED (EngineHost.IsRunning) jest już nawiązane od
        // startu aplikacji i nie jest tu w żaden sposób dotykane.
        private async System.Threading.Tasks.Task StartAmbilightAsync()
        {
            try
            {
                if (EngineHost.IsCapturing)
                {
                    return;
                }

                IntPtr hwnd = WindowNative.GetWindowHandle(this);
                bool started = await EngineHost.StartCaptureAsync(hwnd);
                if (started)
                {
                    System.Diagnostics.Debug.WriteLine("DIAG: Przechwytywanie wystartowało poprawnie.");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine("DIAG: StartCaptureAsync zwrócił false - nie wybrano monitora lub wystąpił błąd inicjalizacji.");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DIAG: Wyjątek w StartAmbilightAsync: {ex.Message}");
            }
        }

        private void StopAmbilight()
        {
            try
            {
                if (!EngineHost.IsCapturing)
                {
                    return;
                }

                EngineHost.StopCapture();
                System.Diagnostics.Debug.WriteLine("DIAG: Przechwytywanie zatrzymane, połączenie z WLED pozostaje aktywne.");
                UpdateTrayToolTip(EngineHost.CurrentStatus);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DIAG: Wyjątek w StopAmbilight: {ex.Message}");
            }
        }

        private async System.Threading.Tasks.Task ToggleAmbilightAsync()
        {
            if (EngineHost.IsCapturing)
            {
                StopAmbilight();
            }
            else
            {
                await StartAmbilightAsync();
            }
        }

        private void ExitApplication()
        {
            isExitRequested = true;
            Close();
        }
    }

    internal static class PInvokeHelpers
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int SW_RESTORE = 9;

        public static void ForceForegroundWindow(IntPtr hwnd)
        {
            ShowWindow(hwnd, SW_RESTORE);
            SetForegroundWindow(hwnd);
        }
    }
}