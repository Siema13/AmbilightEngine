using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.SystemState;
using AmbilightEngine.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Pages
{
    public sealed partial class SettingsWledPage : Page
    {
        private IWledDiagnosticsService? wledDiagnosticsService;
        private MainWindow? mainWindow;
        private CancellationTokenSource? discoveryCts;
        private bool isLoading;
        private bool cardLayoutAttached;

        public SettingsWledPage()
        {
            InitializeComponent();
            Loaded += (_, _) => AttachCardLayout();
            Loaded += SettingsWledPage_Loaded;
            Unloaded += SettingsWledPage_Unloaded;
        }

        // Karty tej strony są przestawialne i mają zmienianą wielkość (RearrangeableCardHost).
        // Układ zapisuje się osobno dla każdej strony pod kluczem "SettingsWled".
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
                "SettingsWled",
                window,
                (nameof(PolaczenieZUrzadzeniemWLEDCard), PolaczenieZUrzadzeniemWLEDCard),
                (nameof(DiagnostykaWLEDCard), DiagnostykaWLEDCard),
                (nameof(ShutdownWledCard), ShutdownWledCard));
        }

        private void SettingsWledPage_Loaded(object sender, RoutedEventArgs e)
        {
            mainWindow = (Application.Current as App)?.MainAppWindow;
            if (mainWindow is null)
            {
                return;
            }

            wledDiagnosticsService = mainWindow.WledDiagnosticsService;

            isLoading = true;
            try
            {
                IpAddressBox.Text = mainWindow.Settings.EspIpAddress ?? string.Empty;
                ShutdownWledBehaviorComboBox.SelectedIndex = Math.Clamp((int)mainWindow.Settings.ShutdownWledBehavior, 0, 4);
                UpdateShutdownWledVisibility();
            }
            finally
            {
                isLoading = false;
            }

            _ = LoadShutdownWledListsAsync();
        }

        private void UpdateShutdownWledVisibility()
        {
            if (mainWindow is null) return;
            ShutdownPresetPanel.Visibility = mainWindow.Settings.ShutdownWledBehavior == ShutdownWledBehavior.ActivatePreset
                ? Visibility.Visible : Visibility.Collapsed;
            ShutdownEffectPanel.Visibility = mainWindow.Settings.ShutdownWledBehavior == ShutdownWledBehavior.ActivateEffect
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task LoadShutdownWledListsAsync()
        {
            if (mainWindow is null || string.IsNullOrWhiteSpace(mainWindow.Settings.EspIpAddress)) return;

            try
            {
                var presetService = new WledPresetService();
                List<Core.Models.WledPresetInfo> presets = await presetService.GetPresetsAsync(mainWindow.Settings.EspIpAddress);
                List<string> effects = await mainWindow.EngineHost.GetAvailableWledEffectsAsync();

                isLoading = true;
                try
                {
                    ShutdownPresetComboBox.ItemsSource = presets;
                    ShutdownPresetComboBox.SelectedItem = presets.Find(p => p.PresetId == mainWindow.Settings.ShutdownWledPresetId);

                    ShutdownEffectComboBox.Items.Clear();
                    for (int i = 0; i < effects.Count; i++)
                    {
                        string name = effects[i]?.Trim() ?? string.Empty;
                        if (string.IsNullOrEmpty(name) || string.Equals(name, "RSVD", StringComparison.OrdinalIgnoreCase) || name == "-")
                            continue;

                        var item = new ComboBoxItem { Content = $"{i}: {name}", Tag = i };
                        ShutdownEffectComboBox.Items.Add(item);
                        if (i == mainWindow.Settings.ShutdownWledEffectId)
                        {
                            ShutdownEffectComboBox.SelectedItem = item;
                        }
                    }
                }
                finally
                {
                    isLoading = false;
                }
            }
            catch
            {
            }
        }

        private void ShutdownWledBehaviorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.ShutdownWledBehavior = (ShutdownWledBehavior)Math.Clamp(ShutdownWledBehaviorComboBox.SelectedIndex, 0, 4);
            UpdateShutdownWledVisibility();
            mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
        }

        private void ShutdownPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            if (ShutdownPresetComboBox.SelectedItem is Core.Models.WledPresetInfo preset)
            {
                mainWindow.Settings.ShutdownWledPresetId = preset.PresetId;
                mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
            }
        }

        private void ShutdownEffectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            if (ShutdownEffectComboBox.SelectedItem is ComboBoxItem item && item.Tag is int fxId)
            {
                mainWindow.Settings.ShutdownWledEffectId = fxId;
                mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
            }
        }

        private async void RefreshShutdownWledListsButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadShutdownWledListsAsync();
        }

        private void SettingsWledPage_Unloaded(object sender, RoutedEventArgs e)
        {
            CancelDiscovery();
        }

        private void CancelDiscovery()
        {
            try
            {
                discoveryCts?.Cancel();
            }
            catch
            {
            }
            finally
            {
                discoveryCts?.Dispose();
                discoveryCts = null;
            }
        }

        private void IpAddressBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            WledDiagnosticStatusText.Text = "Brak danych";
            WledDeviceNameText.Text = "-";
            WledVersionText.Text = "-";
            WledPowerStateText.Text = "-";
            WledBrightnessText.Text = "-";
            WledLedMatchText.Text = "-";

            if (isLoading || mainWindow is null)
            {
                return;
            }

            string ip = IpAddressBox.Text?.Trim() ?? string.Empty;
            if (!string.Equals(mainWindow.Settings.EspIpAddress, ip, StringComparison.Ordinal))
            {
                mainWindow.Settings.EspIpAddress = ip;
                try
                {
                    mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[WLED] Błąd zapisu IP: {ex.Message}");
                }
            }
        }

        private async void TestWledConnectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (wledDiagnosticsService is null)
            {
                return;
            }

            TestWledConnectionButton.IsEnabled = false;
            try
            {
                string ip = IpAddressBox.Text?.Trim() ?? string.Empty;
                bool ok = await wledDiagnosticsService.TestConnectionAsync(ip);
                WledDiagnosticStatusText.Text = ok ? "Połączono" : "Brak połączenia";
            }
            catch (Exception ex)
            {
                WledDiagnosticStatusText.Text = $"Błąd: {ex.Message}";
            }
            finally
            {
                TestWledConnectionButton.IsEnabled = true;
            }
        }

        private async void DiscoverWledButton_Click(object sender, RoutedEventArgs e)
        {
            CancelDiscovery();
            discoveryCts = new CancellationTokenSource();
            CancellationToken ct = discoveryCts.Token;

            DiscoverWledButton.IsEnabled = false;
            DiscoverProgressRing.Visibility = Visibility.Visible;
            DiscoverProgressRing.IsActive = true;
            DiscoveryStatusText.Visibility = Visibility.Visible;
            DiscoveryStatusText.Text = "Skanowanie sieci lokalnej (mDNS _wled._tcp)...";
            DiscoveredWledListView.Visibility = Visibility.Collapsed;
            DiscoveredWledListView.ItemsSource = null;

            try
            {
                using var discoveryService = new WledMdnsDiscoveryService();
                IReadOnlyList<WledDiscoveredDevice> devices = await discoveryService.DiscoverAsync(
                    timeout: TimeSpan.FromMilliseconds(2800),
                    enrichViaHttpInfo: true,
                    cancellationToken: ct);

                if (ct.IsCancellationRequested)
                {
                    return;
                }

                if (devices.Count == 0)
                {
                    DiscoveryStatusText.Text = "Nie znaleziono urządzeń WLED w sieci lokalnej. Sprawdź, czy kontroler jest włączony i w tej samej podsieci.";
                }
                else
                {
                    DiscoveryStatusText.Text = $"Znaleziono urządzenia WLED: {devices.Count}. Kliknij urządzenie na liście, aby ustawić jego adres IP.";
                    DiscoveredWledListView.ItemsSource = devices;
                    DiscoveredWledListView.Visibility = Visibility.Visible;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                DiscoveryStatusText.Text = $"Błąd wykrywania mDNS: {ex.Message}";
            }
            finally
            {
                DiscoverProgressRing.IsActive = false;
                DiscoverProgressRing.Visibility = Visibility.Collapsed;
                DiscoverWledButton.IsEnabled = true;
            }
        }

        private async void DiscoveredWledListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DiscoveredWledListView.SelectedItem is not WledDiscoveredDevice selected)
            {
                return;
            }

            IpAddressBox.Text = selected.IpAddress;
            DiscoveryStatusText.Visibility = Visibility.Visible;
            DiscoveryStatusText.Text = $"Wybrano urządzenie: {selected.DisplayTitle}";

            await RefreshDiagnosticsForIpAsync(selected.IpAddress);
        }

        private async void RefreshWledDiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            string ip = IpAddressBox.Text?.Trim() ?? string.Empty;
            await RefreshDiagnosticsForIpAsync(ip);
        }

        private async Task RefreshDiagnosticsForIpAsync(string ip)
        {
            if (wledDiagnosticsService is null)
            {
                return;
            }

            RefreshWledDiagnosticsButton.IsEnabled = false;
            try
            {
                WledDiagnosticsResult diag = await wledDiagnosticsService.GetDiagnosticsAsync(ip);

                WledDiagnosticStatusText.Text = diag.StatusText;
                WledDeviceNameText.Text = diag.DeviceName;
                WledVersionText.Text = diag.Version;
                WledPowerStateText.Text = diag.PowerState;
                WledBrightnessText.Text = diag.Brightness;
                WledLedMatchText.Text = diag.LedInfo;
            }
            catch (Exception ex)
            {
                WledDiagnosticStatusText.Text = $"Błąd diagnostyki: {ex.Message}";
            }
            finally
            {
                RefreshWledDiagnosticsButton.IsEnabled = true;
            }
        }
    }
}
