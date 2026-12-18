using System;
using System.Collections.Generic;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AmbilightEngine.Pages
{
    public sealed partial class SettingsGeneralPage : Page
    {
        private enum ThemeColorSlot
        {
            Accent,
            WindowBackground,
            ContentBackground,
            CardSurface,
            BackgroundAccent
        }

        private MainWindow? mainWindow;
        private bool isInitializing;
        private ThemeColorSlot currentColorSlot;
        private readonly AppUpdateService updateService = new();
        private string? pendingUpdateUrl;

        public SettingsGeneralPage()
        {
            InitializeComponent();
            Loaded += (_, _) => AttachCardLayout();
            Loaded += SettingsGeneralPage_Loaded;
        }

        // Karty tej strony są przestawialne i mają zmienianą wielkość (RearrangeableCardHost).
        // Układ zapisuje się osobno dla każdej strony pod kluczem "SettingsGeneral".
        private bool cardLayoutAttached;

        private void AttachCardLayout()
        {
            if (cardLayoutAttached)
            {
                return;
            }

            MainWindow? window = (Application.Current as App)?.MainAppWindow;

            if (window is null)
            {
                return;
            }

            cardLayoutAttached = true;

            AmbilightEngine.Helpers.CardLayoutBinder.Attach(
                CardHost,
                "SettingsGeneral",
                window,
                (nameof(ThemePresetCard), ThemePresetCard),
                (nameof(CustomThemeCard), CustomThemeCard),
                (nameof(OsdCard), OsdCard),
                (nameof(WebControlCard), WebControlCard),
                (nameof(AboutCard), AboutCard),
                ("BackupCard", BuildBackupCard()));
        }

        private void SettingsGeneralPage_Loaded(object sender, RoutedEventArgs e)
        {
            mainWindow = (Application.Current as App)?.MainAppWindow;
            if (mainWindow is null)
            {
                return;
            }

            isInitializing = true;

            UseCustomThemeSwitch.IsOn = mainWindow.Settings.UseCustomTheme;

            GlassOpacitySlider.Value = mainWindow.Settings.UiGlassOpacity * 100.0;
            GlassOpacityValueText.Text = $"{(int)Math.Round(mainWindow.Settings.UiGlassOpacity * 100.0)}%";

            BackgroundStyleIntensitySlider.Value = mainWindow.Settings.UiBackgroundStyleIntensity * 100.0;
            BackgroundStyleIntensityValueText.Text = $"{(int)Math.Round(mainWindow.Settings.UiBackgroundStyleIntensity * 100.0)}%";

            CardOpacitySlider.Value = mainWindow.Settings.UiCardOpacity * 100.0;
            CardOpacityValueText.Text = $"{(int)Math.Round(mainWindow.Settings.UiCardOpacity * 100.0)}%";

            CardStyleStrengthSlider.Value = mainWindow.Settings.UiCardStyleStrength * 100.0;
            CardStyleStrengthValueText.Text = $"{(int)Math.Round(mainWindow.Settings.UiCardStyleStrength * 100.0)}%";

            CardBlurSlider.Value = mainWindow.Settings.UiCardBlur * 100.0;
            CardBlurValueText.Text = $"{(int)Math.Round(mainWindow.Settings.UiCardBlur * 100.0)}%";

            ButtonBlurSlider.Value = mainWindow.Settings.UiButtonBlur * 100.0;
            ButtonBlurValueText.Text = $"{(int)Math.Round(mainWindow.Settings.UiButtonBlur * 100.0)}%";

            CustomThemePanel.Visibility = mainWindow.Settings.UseCustomTheme
                ? Visibility.Visible
                : Visibility.Collapsed;

            UpdateThemeModeButtons();
            UpdateCardStyleButtons();
            UpdateThemePresetButtons();
            UpdateBackgroundStyleButtons();
            UpdateColorPreviews();
            OsdEnabledSwitch.IsOn = mainWindow.Settings.OsdEnabled;
            WebControlEnabledSwitch.IsOn = mainWindow.Settings.WebControlEnabled;
            WebControlLanSwitch.IsOn = mainWindow.Settings.WebControlAllowLan;
            WebControlPortBox.Value = mainWindow.Settings.WebControlPort;
            UpdateWebControlUrlsText();
            AppVersionText.Text = $"v{AppVersion.Current}";
            CheckUpdatesOnStartupSwitch.IsOn = mainWindow.Settings.CheckForUpdatesOnStartup;
            if (mainWindow.LatestAvailableUpdate is { IsUpdateAvailable: true } cachedUpdate)
            {
                ApplyUpdateResultToUi(cachedUpdate);
            }
            isInitializing = false;
        }

        private void ThemeModeButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || sender is not Button button || button.Tag is not string mode)
            {
                return;
            }

            mainWindow.Settings.ThemeMode = mode;
            mainWindow.SettingsService.Save(mainWindow.Settings);
            mainWindow.ApplyConfiguredTheme();

            UpdateThemeModeButtons();
            UpdateCardStyleButtons();
            UpdateThemePresetButtons();
            UpdateBackgroundStyleButtons();
        }

        private void UpdateThemeModeButtons()
        {
            if (mainWindow is null)
            {
                return;
            }

            string current = string.IsNullOrWhiteSpace(mainWindow.Settings.ThemeMode)
                ? "Dark"
                : mainWindow.Settings.ThemeMode;

            var activeBg = (Brush)Application.Current.Resources["M3PrimaryBrush"];
            var activeFg = (Brush)Application.Current.Resources["M3OnPrimaryBrush"];
            var inactiveBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var inactiveFg = (Brush)Application.Current.Resources["M3OnSurfaceVariantBrush"];

            Button[] buttons = { ThemeModeDarkButton, ThemeModeLightButton, ThemeModeSystemButton };
            foreach (Button btn in buttons)
            {
                bool active = string.Equals(btn.Tag?.ToString(), current, StringComparison.OrdinalIgnoreCase);
                btn.Background = active ? activeBg : inactiveBg;
                btn.Foreground = active ? activeFg : inactiveFg;
                btn.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            }
        }

        private void ThemePresetButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || sender is not Button button || button.Tag is not string themeName)
            {
                return;
            }

            bool isDarkMode = Services.DynamicThemeService.ResolveIsDarkMode(mainWindow.Settings.ThemeMode);

            mainWindow.Settings.UseCustomTheme = false;
            mainWindow.Settings.AccentThemeName = themeName;

            mainWindow.SettingsService.Save(mainWindow.Settings);

            UseCustomThemeSwitch.IsOn = false;
            CustomThemePanel.Visibility = Visibility.Collapsed;

            mainWindow.ThemeService.ApplyTheme(themeName, isDarkMode, mainWindow.Settings.UiCardStyle);
            mainWindow.UpdateBackdropForCustomTheme(false);

            UpdateThemePresetButtons();
        }

        private void CardStyleButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || sender is not Button button || button.Tag is not string cardStyle)
            {
                return;
            }

            mainWindow.Settings.UiCardStyle = cardStyle;
            mainWindow.SettingsService.Save(mainWindow.Settings);
            mainWindow.ApplyConfiguredTheme();
            UpdateCardStyleButtons();
        }

        private void UpdateCardStyleButtons()
        {
            if (mainWindow is null)
            {
                return;
            }

            string current = string.IsNullOrWhiteSpace(mainWindow.Settings.UiCardStyle)
                ? "Frosted"
                : mainWindow.Settings.UiCardStyle;

            var activeBg = (Brush)Application.Current.Resources["M3PrimaryBrush"];
            var activeFg = (Brush)Application.Current.Resources["M3OnPrimaryBrush"];
            var inactiveBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var inactiveFg = (Brush)Application.Current.Resources["M3OnSurfaceVariantBrush"];

            Button[] buttons = { CardStyleFrostedButton, CardStyleSmokedButton, CardStyleGlass3DButton };
            foreach (Button btn in buttons)
            {
                bool active = string.Equals(btn.Tag?.ToString(), current, StringComparison.OrdinalIgnoreCase);
                btn.Background = active ? activeBg : inactiveBg;
                btn.Foreground = active ? activeFg : inactiveFg;
                btn.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            }
        }

        private void UseCustomThemeSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.UseCustomTheme = UseCustomThemeSwitch.IsOn;
            CustomThemePanel.Visibility = mainWindow.Settings.UseCustomTheme
                ? Visibility.Visible
                : Visibility.Collapsed;

            mainWindow.SettingsService.Save(mainWindow.Settings);
            mainWindow.UpdateBackdropForCustomTheme(mainWindow.Settings.UseCustomTheme);

            if (mainWindow.Settings.UseCustomTheme)
            {
                ApplyCustomThemeLive();
            }
            else
            {
                bool isDarkMode = Services.DynamicThemeService.ResolveIsDarkMode(mainWindow.Settings.ThemeMode);
                mainWindow.ThemeService.ApplyTheme(mainWindow.Settings.AccentThemeName, isDarkMode);
            }

            UpdateThemePresetButtons();
        }

        private void OsdEnabledSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.OsdEnabled = OsdEnabledSwitch.IsOn;
            mainWindow.SettingsService.Save(mainWindow.Settings);
        }

        private async void WebControlSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || isInitializing) return;

            mainWindow.Settings.WebControlEnabled = WebControlEnabledSwitch.IsOn;
            mainWindow.Settings.WebControlAllowLan = WebControlLanSwitch.IsOn;
            mainWindow.SettingsService.Save(mainWindow.Settings);
            UpdateWebControlUrlsText();
            await mainWindow.ReloadWebControlServiceAsync();
        }

        private async void WebControlPortBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (mainWindow is null || isInitializing || double.IsNaN(args.NewValue)) return;

            mainWindow.Settings.WebControlPort = Math.Clamp((int)Math.Round(args.NewValue), 1024, 65535);
            mainWindow.SettingsService.Save(mainWindow.Settings);
            UpdateWebControlUrlsText();
            await mainWindow.ReloadWebControlServiceAsync();
        }

        private void UpdateWebControlUrlsText()
        {
            if (mainWindow is null) return;
            if (!mainWindow.Settings.WebControlEnabled)
            {
                WebControlUrlsText.Text = "Serwer Web wyłączony.";
                return;
            }

            IReadOnlyList<string> urls = Core.Web.WebControlServer.GetAccessibleUrls(
                mainWindow.Settings.WebControlPort,
                mainWindow.Settings.WebControlAllowLan);
            WebControlUrlsText.Text = "Adresy w sieci (wpisz w przeglądarce na telefonie): " + string.Join("   |   ", urls);
        }

        private async void OpenWebUiButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null) return;
            string url = $"http://localhost:{mainWindow.Settings.WebControlPort}";
            await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
        }

        private void CheckUpdatesOnStartupSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || isInitializing) return;
            mainWindow.Settings.CheckForUpdatesOnStartup = CheckUpdatesOnStartupSwitch.IsOn;
            mainWindow.SettingsService.Save(mainWindow.Settings);
        }

        private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
        {
            CheckUpdatesButton.IsEnabled = false;
            DownloadUpdateButton.Visibility = Visibility.Collapsed;
            pendingUpdateUrl = null;
            UpdateStatusText.Text = "Sprawdzanie dostępności aktualizacji na GitHub...";

            try
            {
                AppUpdateCheckResult result = await updateService.CheckForUpdatesAsync(AppVersion.Current);
                if (mainWindow is not null && result.IsSuccess)
                {
                    mainWindow.LatestAvailableUpdate = result.IsUpdateAvailable ? result : null;
                }
                ApplyUpdateResultToUi(result);
            }
            finally
            {
                CheckUpdatesButton.IsEnabled = true;
            }
        }

        private void ApplyUpdateResultToUi(AppUpdateCheckResult result)
        {
            if (!result.IsSuccess)
            {
                DownloadUpdateButton.Visibility = Visibility.Collapsed;
                pendingUpdateUrl = null;
                UpdateStatusText.Text = $"Nie udało się sprawdzić aktualizacji: {result.ErrorMessage}";
                return;
            }

            if (result.IsUpdateAvailable)
            {
                pendingUpdateUrl = string.IsNullOrWhiteSpace(result.DownloadUrl)
                    ? result.ReleaseUrl
                    : result.DownloadUrl;
                DownloadUpdateButton.Visibility = Visibility.Visible;
                DownloadUpdateButton.Content = $"Pobierz v{result.LatestVersion}";
                UpdateStatusText.Text = $"Dostępna nowa wersja: v{result.LatestVersion} (zainstalowana: v{result.CurrentVersion}).";
            }
            else
            {
                DownloadUpdateButton.Visibility = Visibility.Collapsed;
                pendingUpdateUrl = null;
                UpdateStatusText.Text = $"Masz najnowszą wersję (v{result.CurrentVersion}).";
            }
        }

        private async void DownloadUpdateButton_Click(object sender, RoutedEventArgs e)
        {
            string url = string.IsNullOrWhiteSpace(pendingUpdateUrl)
                ? AppUpdateService.ReleasesPageUrl
                : pendingUpdateUrl;
            await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
        }

        private async void OpenReleasesButton_Click(object sender, RoutedEventArgs e)
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(AppUpdateService.ReleasesPageUrl));
        }
        private DispatcherTimer? glassOpacityDebounceTimer;

        private void GlassOpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.UiGlassOpacity = Math.Round(e.NewValue / 100.0, 2);
            GlassOpacityValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
            ScheduleThemeSliderApply();
        }

        private void BackgroundStyleIntensitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.UiBackgroundStyleIntensity = Math.Round(e.NewValue / 100.0, 2);
            BackgroundStyleIntensityValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
            ScheduleThemeSliderApply();
        }

        private void CardOpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.UiCardOpacity = Math.Round(e.NewValue / 100.0, 2);
            CardOpacityValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
            ScheduleThemeSliderApply();
        }

        private void CardStyleStrengthSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.UiCardStyleStrength = Math.Round(e.NewValue / 100.0, 2);
            CardStyleStrengthValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
            ScheduleThemeSliderApply();
        }

        private void CardBlurSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.UiCardBlur = Math.Round(e.NewValue / 100.0, 2);
            CardBlurValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
            ScheduleThemeSliderApply();
        }

        private void ButtonBlurSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (mainWindow is null || isInitializing)
            {
                return;
            }

            mainWindow.Settings.UiButtonBlur = Math.Round(e.NewValue / 100.0, 2);
            ButtonBlurValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
            ScheduleThemeSliderApply();
        }

        private void ScheduleThemeSliderApply()
        {
            glassOpacityDebounceTimer?.Stop();
            glassOpacityDebounceTimer ??= new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            glassOpacityDebounceTimer.Tick -= GlassOpacityDebounceTimer_Tick;
            glassOpacityDebounceTimer.Tick += GlassOpacityDebounceTimer_Tick;
            glassOpacityDebounceTimer.Start();
        }

        private void GlassOpacityDebounceTimer_Tick(object? sender, object e)
        {
            glassOpacityDebounceTimer?.Stop();

            if (mainWindow is null)
            {
                return;
            }

            mainWindow.SettingsService.Save(mainWindow.Settings);
            mainWindow.ApplyConfiguredTheme();
        }

        private void BackgroundStyleButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || isInitializing || sender is not Button button || button.Tag is not string styleName)
            {
                return;
            }

            mainWindow.Settings.CustomBackgroundStyle = styleName;
            mainWindow.SettingsService.Save(mainWindow.Settings);
            mainWindow.UpdateBackdropForCustomTheme(mainWindow.Settings.UseCustomTheme);

            UpdateBackgroundStyleButtons();
            ApplyCustomThemeLive();
        }

        // ===== KOLORY MOTYWU (kafelki + dialog) =====

        private async void AccentColorButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null)
            {
                return;
            }

            currentColorSlot = ThemeColorSlot.Accent;
            // w AccentColorButton_Click
            ColorDialogDescription.Text = "Kolor akcentu interfejsu - przyciski i elementy aktywne we wszystkich kolumnach.";
            DialogColorPicker.Color = Color.FromArgb(
                mainWindow.Settings.CustomAccentA,
                mainWindow.Settings.CustomAccentR,
                mainWindow.Settings.CustomAccentG,
                mainWindow.Settings.CustomAccentB);

            if (await ColorPickerDialog.ShowAsync() == ContentDialogResult.Primary)
            {
                ApplySelectedColorFromDialog();
            }
        }

        private async void WindowBackgroundColorButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null)
            {
                return;
            }

            currentColorSlot = ThemeColorSlot.WindowBackground;
            // w WindowBackgroundColorButton_Click
            ColorDialogDescription.Text = "Bazowy kolor gradientu tła aplikacji (widoczny za interfejsem).";
            DialogColorPicker.Color = Color.FromArgb(
                mainWindow.Settings.CustomWindowBackgroundA,
                mainWindow.Settings.CustomWindowBackgroundR,
                mainWindow.Settings.CustomWindowBackgroundG,
                mainWindow.Settings.CustomWindowBackgroundB);

            if (await ColorPickerDialog.ShowAsync() == ContentDialogResult.Primary)
            {
                ApplySelectedColorFromDialog();
            }
        }

        private async void ContentBackgroundColorButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null)
            {
                return;
            }

            currentColorSlot = ThemeColorSlot.ContentBackground;
            // w ContentBackgroundColorButton_Click
            ColorDialogDescription.Text = "Kolor tła paneli nawigacji (kolumna 1 i kolumna 2 z listą sekcji).";
            DialogColorPicker.Color = Color.FromArgb(
                mainWindow.Settings.CustomContentBackgroundA,
                mainWindow.Settings.CustomContentBackgroundR,
                mainWindow.Settings.CustomContentBackgroundG,
                mainWindow.Settings.CustomContentBackgroundB);

            if (await ColorPickerDialog.ShowAsync() == ContentDialogResult.Primary)
            {
                ApplySelectedColorFromDialog();
            }
        }

        private async void CardSurfaceColorButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null)
            {
                return;
            }

            currentColorSlot = ThemeColorSlot.CardSurface;
            // w CardSurfaceColorButton_Click
            ColorDialogDescription.Text = "Kolor tła kart i paneli w trzeciej kolumnie (suwaki, przełączniki, color pickery).";
            DialogColorPicker.Color = Color.FromArgb(
                mainWindow.Settings.CustomCardSurfaceA,
                mainWindow.Settings.CustomCardSurfaceR,
                mainWindow.Settings.CustomCardSurfaceG,
                mainWindow.Settings.CustomCardSurfaceB);

            if (await ColorPickerDialog.ShowAsync() == ContentDialogResult.Primary)
            {
                ApplySelectedColorFromDialog();
            }
        }

        private async void BackgroundAccentColorButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null)
            {
                return;
            }

            currentColorSlot = ThemeColorSlot.BackgroundAccent;
            ColorDialogDescription.Text = "Kolor akcentu dla stylów tła Aurora, Warm Dusk, Velvet Glow i Studio.";
            DialogColorPicker.Color = Color.FromArgb(
                mainWindow.Settings.CustomBackgroundAccentA,
                mainWindow.Settings.CustomBackgroundAccentR,
                mainWindow.Settings.CustomBackgroundAccentG,
                mainWindow.Settings.CustomBackgroundAccentB);

            if (await ColorPickerDialog.ShowAsync() == ContentDialogResult.Primary)
            {
                ApplySelectedColorFromDialog();
            }
        }

        private void ApplySelectedColorFromDialog()
        {
            if (mainWindow is null || !mainWindow.Settings.UseCustomTheme)
            {
                return;
            }

            Color selected = DialogColorPicker.Color;

            switch (currentColorSlot)
            {
                case ThemeColorSlot.Accent:
                    mainWindow.Settings.CustomAccentA = selected.A;
                    mainWindow.Settings.CustomAccentR = selected.R;
                    mainWindow.Settings.CustomAccentG = selected.G;
                    mainWindow.Settings.CustomAccentB = selected.B;
                    break;

                case ThemeColorSlot.WindowBackground:
                    mainWindow.Settings.CustomWindowBackgroundA = selected.A;
                    mainWindow.Settings.CustomWindowBackgroundR = selected.R;
                    mainWindow.Settings.CustomWindowBackgroundG = selected.G;
                    mainWindow.Settings.CustomWindowBackgroundB = selected.B;
                    mainWindow.UpdateBackdropForCustomTheme(true);
                    break;

                case ThemeColorSlot.ContentBackground:
                    mainWindow.Settings.CustomContentBackgroundA = selected.A;
                    mainWindow.Settings.CustomContentBackgroundR = selected.R;
                    mainWindow.Settings.CustomContentBackgroundG = selected.G;
                    mainWindow.Settings.CustomContentBackgroundB = selected.B;
                    break;

                case ThemeColorSlot.CardSurface:
                    mainWindow.Settings.CustomCardSurfaceA = selected.A;
                    mainWindow.Settings.CustomCardSurfaceR = selected.R;
                    mainWindow.Settings.CustomCardSurfaceG = selected.G;
                    mainWindow.Settings.CustomCardSurfaceB = selected.B;
                    break;

                case ThemeColorSlot.BackgroundAccent:
                    mainWindow.Settings.CustomBackgroundAccentA = selected.A;
                    mainWindow.Settings.CustomBackgroundAccentR = selected.R;
                    mainWindow.Settings.CustomBackgroundAccentG = selected.G;
                    mainWindow.Settings.CustomBackgroundAccentB = selected.B;
                    mainWindow.UpdateBackdropForCustomTheme(true);
                    break;
            }

            mainWindow.SettingsService.Save(mainWindow.Settings);
            UpdateColorPreviews();
            ApplyCustomThemeLive();
        }

        private void UpdateColorPreviews()
        {
            if (mainWindow is null)
            {
                return;
            }

            AccentPreview.Background = new SolidColorBrush(Color.FromArgb(
                mainWindow.Settings.CustomAccentA,
                mainWindow.Settings.CustomAccentR,
                mainWindow.Settings.CustomAccentG,
                mainWindow.Settings.CustomAccentB));

            WindowBackgroundPreview.Background = new SolidColorBrush(Color.FromArgb(
                mainWindow.Settings.CustomWindowBackgroundA,
                mainWindow.Settings.CustomWindowBackgroundR,
                mainWindow.Settings.CustomWindowBackgroundG,
                mainWindow.Settings.CustomWindowBackgroundB));

            ContentBackgroundPreview.Background = new SolidColorBrush(Color.FromArgb(
                mainWindow.Settings.CustomContentBackgroundA,
                mainWindow.Settings.CustomContentBackgroundR,
                mainWindow.Settings.CustomContentBackgroundG,
                mainWindow.Settings.CustomContentBackgroundB));

            CardSurfacePreview.Background = new SolidColorBrush(Color.FromArgb(
                mainWindow.Settings.CustomCardSurfaceA,
                mainWindow.Settings.CustomCardSurfaceR,
                mainWindow.Settings.CustomCardSurfaceG,
                mainWindow.Settings.CustomCardSurfaceB));

            BackgroundAccentPreview.Background = new SolidColorBrush(Color.FromArgb(
                mainWindow.Settings.CustomBackgroundAccentA,
                mainWindow.Settings.CustomBackgroundAccentR,
                mainWindow.Settings.CustomBackgroundAccentG,
                mainWindow.Settings.CustomBackgroundAccentB));
        }

        // ===== PRESET / STYL TŁA — WIZUALNE STANY PRZYCISKÓW =====

        private void UpdateThemePresetButtons()
        {
            if (mainWindow is null)
            {
                return;
            }

            SetThemeButtonState(ThemeIndigoButton, "Indigo");
            SetThemeButtonState(ThemeBlueButton, "Blue");
            SetThemeButtonState(ThemeCyanButton, "Cyan");
            SetThemeButtonState(ThemeTealButton, "Teal");
            SetThemeButtonState(ThemeGreenButton, "Green");
            SetThemeButtonState(ThemeOrangeButton, "Orange");
            SetThemeButtonState(ThemeRoseButton, "Rose");
            SetThemeButtonState(ThemePurpleButton, "Purple");
        }

        private void SetThemeButtonState(Button button, string themeName)
        {
            bool isActive = !mainWindow!.Settings.UseCustomTheme &&
                            string.Equals(
                                mainWindow.Settings.AccentThemeName,
                                themeName,
                                StringComparison.OrdinalIgnoreCase);

            button.Background = (Brush)Application.Current.Resources[isActive ? "M3PrimaryContainerBrush" : "M3InnerTileBrush"];
            button.BorderBrush = (Brush)Application.Current.Resources[isActive ? "M3PrimaryBrush" : "M3GlassBorderBrush"];
            button.BorderThickness = new Thickness(1);
        }

        private void UpdateBackgroundStyleButtons()
        {
            if (mainWindow is null)
            {
                return;
            }

            SetStyleButtonState(PureDarkStyleButton, "PureDark");
            SetStyleButtonState(SoftGradientStyleButton, "SoftGradient");
            SetStyleButtonState(AmbientHaloStyleButton, "AmbientHalo");
            SetStyleButtonState(GraphiteStyleButton, "Graphite");
            SetStyleButtonState(DeepSpaceStyleButton, "DeepSpace");
            SetStyleButtonState(WarmDuskStyleButton, "WarmDusk");
            SetStyleButtonState(AuroraStyleButton, "Aurora");
            SetStyleButtonState(StudioStyleButton, "Studio");
            SetStyleButtonState(ContrastLayeredStyleButton, "ContrastLayered");
            SetStyleButtonState(VelvetGlowStyleButton, "VelvetGlow");
            SetStyleButtonState(NeonMeshStyleButton, "NeonMesh");
            SetStyleButtonState(SunsetGlowStyleButton, "SunsetGlow");
            SetStyleButtonState(EmeraldMistStyleButton, "EmeraldMist");
            SetStyleButtonState(LiquidOrbsStyleButton, "LiquidOrbs");
            SetStyleButtonState(PrismWaveStyleButton, "PrismWave");
            SetStyleButtonState(MidnightBloomStyleButton, "MidnightBloom");
        }

        private void SetStyleButtonState(Button button, string styleName)
        {
            bool isActive = string.Equals(
                mainWindow!.Settings.CustomBackgroundStyle,
                styleName,
                StringComparison.OrdinalIgnoreCase);

            button.Background = (Brush)Application.Current.Resources[isActive ? "M3PrimaryContainerBrush" : "M3InnerTileBrush"];
            button.BorderBrush = (Brush)Application.Current.Resources[isActive ? "M3PrimaryBrush" : "M3GlassBorderBrush"];
            button.BorderThickness = new Thickness(1);
        }

        private void ApplyCustomThemeLive()
        {
            if (mainWindow is null || !mainWindow.Settings.UseCustomTheme)
            {
                return;
            }

            bool isDarkMode = Services.DynamicThemeService.ResolveIsDarkMode(mainWindow.Settings.ThemeMode);
            mainWindow.ThemeService.ApplyCustomTheme(mainWindow.Settings, isDarkMode);
            UpdateThemePresetButtons();
        }
    }
}