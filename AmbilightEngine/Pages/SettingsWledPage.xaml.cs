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
                ShutdownPresetIdBox.Value = Math.Clamp(mainWindow.Settings.ShutdownWledPresetId, 1, 250);
                ShutdownEffectIdBox.Value = Math.Clamp(mainWindow.Settings.ShutdownWledEffectId, 0, 255);
                UpdateShutdownWledVisibility();
            }
            finally
            {
                isLoading = false;
            }
        }

        private void UpdateShutdownWledVisibility()
        {
            if (mainWindow is null) return;
            ShutdownPresetPanel.Visibility = mainWindow.Settings.ShutdownWledBehavior == ShutdownWledBehavior.ActivatePreset
                ? Visibility.Visible : Visibility.Collapsed;
            ShutdownEffectPanel.Visibility = mainWindow.Settings.ShutdownWledBehavior == ShutdownWledBehavior.ActivateEffect
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShutdownWledBehaviorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.ShutdownWledBehavior = (ShutdownWledBehavior)Math.Clamp(ShutdownWledBehaviorComboBox.SelectedIndex, 0, 4);
            UpdateShutdownWledVisibility();
            mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
        }

        private void ShutdownWledTargetBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (isLoading || mainWindow is null || double.IsNaN(args.NewValue)) return;
            mainWindow.Settings.ShutdownWledPresetId = Math.Clamp((int)Math.Round(ShutdownPresetIdBox.Value), 1, 250);
            mainWindow.Settings.ShutdownWledEffectId = Math.Clamp((int)Math.Round(ShutdownEffectIdBox.Value), 0, 255);
            mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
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
