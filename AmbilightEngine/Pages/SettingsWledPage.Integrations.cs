using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Pages
{
    public sealed partial class SettingsWledPage
    {
        private void LoadIntegrationsToUi()
        {
            if (mainWindow is null) return;

            var s = mainWindow.Settings;
            WebControlEnabledSwitch.IsOn = s.WebControlEnabled;
            WebControlLanSwitch.IsOn = s.WebControlAllowLan;
            WebControlPortBox.Value = s.WebControlPort;
            UpdateWebControlUrlsText();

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
                ShowMqttInfo("MQTT", $"Połączono z brokerem {s.MqttHost}:{s.MqttPort}.", InfoBarSeverity.Success);
            }
        }

        private async void WebControlSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null || isLoading) return;

            mainWindow.Settings.WebControlEnabled = WebControlEnabledSwitch.IsOn;
            mainWindow.Settings.WebControlAllowLan = WebControlLanSwitch.IsOn;
            mainWindow.SettingsService.Save(mainWindow.Settings);
            UpdateWebControlUrlsText();
            await mainWindow.ReloadWebControlServiceAsync();
        }

        private async void WebControlPortBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (mainWindow is null || isLoading || double.IsNaN(args.NewValue)) return;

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

        private void SaveMqttSettings()
        {
            if (isLoading || mainWindow is null) return;

            try
            {
                mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
            }
            catch (Exception ex)
            {
                ShowMqttInfo("MQTT", $"Nie udało się zapisać ustawień: {ex.Message}", InfoBarSeverity.Error);
            }
        }

        private void ShowMqttInfo(string title, string message, InfoBarSeverity severity)
        {
            if (MqttInfoBar is null) return;
            MqttInfoBar.IsOpen = true;
            MqttInfoBar.Title = title;
            MqttInfoBar.Message = message;
            MqttInfoBar.Severity = severity;
        }

        private void MqttEnabledCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttEnabled = true;
            SaveMqttSettings();
            ShowMqttInfo("MQTT", "Obsługa MQTT została włączona. Kliknij „Zapisz i połącz”, aby nawiązać połączenie.", InfoBarSeverity.Informational);
        }

        private void MqttEnabledCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttEnabled = false;
            SaveMqttSettings();
            ShowMqttInfo("MQTT", "Obsługa MQTT została wyłączona.", InfoBarSeverity.Informational);
        }

        private void MqttHostBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttHost = MqttHostBox.Text?.Trim() ?? string.Empty;
            SaveMqttSettings();
        }

        private void MqttPortBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (isLoading || mainWindow is null || double.IsNaN(args.NewValue)) return;
            mainWindow.Settings.MqttPort = Math.Clamp((int)Math.Round(args.NewValue), 1, 65535);
            SaveMqttSettings();
        }

        private void MqttClientIdBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttClientId = MqttClientIdBox.Text?.Trim() ?? string.Empty;
            SaveMqttSettings();
        }

        private void MqttTopicPrefixBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttTopicPrefix = MqttTopicPrefixBox.Text?.Trim() ?? "ambilight";
            SaveMqttSettings();
        }

        private void MqttUsernameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttUsername = MqttUsernameBox.Text?.Trim() ?? string.Empty;
            SaveMqttSettings();
        }

        private void MqttPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttPassword = MqttPasswordBox.Password ?? string.Empty;
            SaveMqttSettings();
        }

        private void MqttRetainStatusCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttRetainStatus = true;
            SaveMqttSettings();
        }

        private void MqttRetainStatusCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttRetainStatus = false;
            SaveMqttSettings();
        }

        private void MqttDiscoveryEnabledCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttDiscoveryEnabled = MqttDiscoveryEnabledCheckBox.IsChecked == true;
            SaveMqttSettings();
        }

        private void MqttDiscoveryPrefixBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (isLoading || mainWindow is null) return;
            mainWindow.Settings.MqttDiscoveryPrefix = MqttDiscoveryPrefixBox.Text?.Trim() ?? "homeassistant";
            SaveMqttSettings();
        }

        private async void ApplyMqttButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null) return;

            ApplyMqttButton.IsEnabled = false;
            try
            {
                SaveMqttSettings();
                ShowMqttInfo("MQTT", "Łączenie z brokerem MQTT...", InfoBarSeverity.Informational);

                bool connected = await mainWindow.ReloadMqttServiceAsync();
                if (!mainWindow.Settings.MqttEnabled)
                {
                    ShowMqttInfo("MQTT", "Połączenie MQTT zostało rozłączone.", InfoBarSeverity.Informational);
                }
                else if (connected)
                {
                    ShowMqttInfo("MQTT", $"Połączono z brokerem {mainWindow.Settings.MqttHost}:{mainWindow.Settings.MqttPort} i opublikowano Discovery.", InfoBarSeverity.Success);
                }
                else
                {
                    ShowMqttInfo("MQTT", $"Nie udało się połączyć z brokerem {mainWindow.Settings.MqttHost}:{mainWindow.Settings.MqttPort}.", InfoBarSeverity.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowMqttInfo("MQTT", $"Błąd podczas łączenia z MQTT: {ex.Message}", InfoBarSeverity.Error);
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
                ShowMqttInfo("Home Assistant Discovery", "Najpierw połącz się z brokerem MQTT.", InfoBarSeverity.Warning);
                return;
            }

            RepublishDiscoveryButton.IsEnabled = false;
            try
            {
                bool ok = await mainWindow.MqttService.PublishDiscoveryConfigsAsync();
                if (ok)
                {
                    await mainWindow.MqttService.PublishFullStateAsync();
                    ShowMqttInfo("Home Assistant Discovery", "Wysłano ponownie konfigurację Discovery oraz bieżący stan.", InfoBarSeverity.Success);
                }
                else
                {
                    ShowMqttInfo("Home Assistant Discovery", "Nie udało się opublikować konfiguracji Discovery.", InfoBarSeverity.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowMqttInfo("Home Assistant Discovery", $"Błąd publikacji Discovery: {ex.Message}", InfoBarSeverity.Error);
            }
            finally
            {
                RepublishDiscoveryButton.IsEnabled = true;
            }
        }
    }
}
