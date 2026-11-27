using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Pages
{
    public sealed partial class SettingsMqttPage : Page
    {
        private MainWindow? mainWindow;
        private bool isLoading;
        private bool cardLayoutAttached;

        public SettingsMqttPage()
        {
            this.InitializeComponent();
            Loaded += SettingsMqttPage_Loaded;
        }

        private void SettingsMqttPage_Loaded(object sender, RoutedEventArgs e)
        {
            AttachCardLayout();
            LoadSettingsToUi();
        }

        // Karty tej strony są przestawialne i mają zmienianą wielkość (RearrangeableCardHost).
        // Układ zapisuje się osobno dla każdej strony pod kluczem "SettingsMqtt".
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
                "SettingsMqtt",
                window,
                (nameof(PodstawowaKonfiguracjaCard), PodstawowaKonfiguracjaCard),
                (nameof(UwierzytelnianieCard), UwierzytelnianieCard));
        }

        private void LoadSettingsToUi()
        {
            mainWindow = (Application.Current as App)?.MainAppWindow;
            if (mainWindow is null)
            {
                return;
            }

            isLoading = true;
            try
            {
                var s = mainWindow.Settings;
                MqttEnabledCheckBox.IsChecked = s.MqttEnabled;
                MqttHostBox.Text = s.MqttHost ?? string.Empty;
                MqttPortBox.Value = s.MqttPort is >= 1 and <= 65535 ? s.MqttPort : 1883;
                MqttClientIdBox.Text = s.MqttClientId ?? string.Empty;
                MqttTopicPrefixBox.Text = s.MqttTopicPrefix ?? "ambilight";
                MqttUsernameBox.Text = s.MqttUsername ?? string.Empty;
                MqttPasswordBox.Password = s.MqttPassword ?? string.Empty;
                MqttRetainStatusCheckBox.IsChecked = s.MqttRetainStatus;
                MqttDiscoveryEnabledCheckBox.IsChecked = s.MqttDiscoveryEnabled;
                MqttDiscoveryPrefixBox.Text = string.IsNullOrWhiteSpace(s.MqttDiscoveryPrefix)
                    ? "homeassistant"
                    : s.MqttDiscoveryPrefix;

                if (mainWindow.MqttService?.IsConnected == true)
                {
                    ShowInfo("MQTT", $"Połączono z brokerem {s.MqttHost}:{s.MqttPort}.", InfoBarSeverity.Success);
                }
            }
            finally
            {
                isLoading = false;
            }
        }

        private void SaveSettings()
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            try
            {
                mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
            }
            catch (Exception ex)
            {
                ShowInfo("MQTT", $"Nie udało się zapisać ustawień: {ex.Message}", InfoBarSeverity.Error);
            }
        }

        private void ShowInfo(string title, string message, InfoBarSeverity severity)
        {
            if (MqttInfoBar is null)
            {
                return;
            }

            MqttInfoBar.IsOpen = true;
            MqttInfoBar.Title = title;
            MqttInfoBar.Message = message;
            MqttInfoBar.Severity = severity;
        }

        private void MqttEnabledCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttEnabled = true;
            SaveSettings();
            ShowInfo("MQTT", "Obsługa MQTT została włączona. Kliknij „Zapisz i połącz z MQTT”, aby nawiązać połączenie.", InfoBarSeverity.Informational);
        }

        private void MqttEnabledCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttEnabled = false;
            SaveSettings();
            ShowInfo("MQTT", "Obsługa MQTT została wyłączona.", InfoBarSeverity.Informational);
        }

        private void MqttHostBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttHost = MqttHostBox.Text?.Trim() ?? string.Empty;
            SaveSettings();
        }

        private void MqttPortBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (isLoading || mainWindow is null || double.IsNaN(args.NewValue))
            {
                return;
            }

            mainWindow.Settings.MqttPort = Math.Clamp((int)Math.Round(args.NewValue), 1, 65535);
            SaveSettings();
        }

        private void MqttClientIdBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttClientId = MqttClientIdBox.Text?.Trim() ?? string.Empty;
            SaveSettings();
        }

        private void MqttTopicPrefixBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttTopicPrefix = MqttTopicPrefixBox.Text?.Trim() ?? "ambilight";
            SaveSettings();
        }

        private void MqttUsernameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttUsername = MqttUsernameBox.Text?.Trim() ?? string.Empty;
            SaveSettings();
        }

        private void MqttPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttPassword = MqttPasswordBox.Password ?? string.Empty;
            SaveSettings();
        }

        private void MqttRetainStatusCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttRetainStatus = true;
            SaveSettings();
        }

        private void MqttRetainStatusCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttRetainStatus = false;
            SaveSettings();
        }

        private void MqttDiscoveryEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttDiscoveryEnabled = MqttDiscoveryEnabledCheckBox.IsChecked == true;
            SaveSettings();
        }

        private void MqttDiscoveryPrefixBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null)
            {
                return;
            }

            mainWindow.Settings.MqttDiscoveryPrefix = MqttDiscoveryPrefixBox.Text?.Trim() ?? "homeassistant";
            SaveSettings();
        }

        private async void ApplyMqttButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null)
            {
                return;
            }

            ApplyMqttButton.IsEnabled = false;
            try
            {
                SaveSettings();
                ShowInfo("MQTT", "Łączenie z brokerem MQTT...", InfoBarSeverity.Informational);

                bool connected = await mainWindow.ReloadMqttServiceAsync();
                if (!mainWindow.Settings.MqttEnabled)
                {
                    ShowInfo("MQTT", "Połączenie MQTT zostało rozłączone.", InfoBarSeverity.Informational);
                }
                else if (connected)
                {
                    ShowInfo("MQTT", $"Połączono z brokerem {mainWindow.Settings.MqttHost}:{mainWindow.Settings.MqttPort} i opublikowano Discovery.", InfoBarSeverity.Success);
                }
                else
                {
                    ShowInfo("MQTT", $"Nie udało się połączyć z brokerem {mainWindow.Settings.MqttHost}:{mainWindow.Settings.MqttPort}.", InfoBarSeverity.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowInfo("MQTT", $"Błąd podczas łączenia z MQTT: {ex.Message}", InfoBarSeverity.Error);
            }
            finally
            {
                ApplyMqttButton.IsEnabled = true;
            }
        }

        private async void RepublishDiscoveryButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow?.MqttService is null || !mainWindow.MqttService.IsConnected)
            {
                ShowInfo("Home Assistant Discovery", "Najpierw połącz się z brokerem MQTT.", InfoBarSeverity.Warning);
                return;
            }

            RepublishDiscoveryButton.IsEnabled = false;
            try
            {
                bool ok = await mainWindow.MqttService.PublishDiscoveryConfigsAsync();
                if (ok)
                {
                    await mainWindow.MqttService.PublishFullStateAsync();
                    ShowInfo("Home Assistant Discovery", "Wysłano ponownie konfigurację Discovery (light + select profili) oraz bieżący stan.", InfoBarSeverity.Success);
                }
                else
                {
                    ShowInfo("Home Assistant Discovery", "Nie udało się opublikować konfiguracji Discovery.", InfoBarSeverity.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowInfo("Home Assistant Discovery", $"Błąd publikacji Discovery: {ex.Message}", InfoBarSeverity.Error);
            }
            finally
            {
                RepublishDiscoveryButton.IsEnabled = true;
            }
        }
    }
}
