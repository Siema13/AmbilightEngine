using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Pages
{
    public sealed partial class SettingsStartupPage
    {
        private void LoadShutdownSettingsToUi()
        {
            if (mainWindow is null) return;

            ShutdownWledBehaviorComboBox.SelectedIndex = Math.Clamp((int)mainWindow.Settings.ShutdownWledBehavior, 0, 4);
            UpdateShutdownWledVisibility();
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
                List<WledPresetInfo> presets = await presetService.GetPresetsAsync(mainWindow.Settings.EspIpAddress);
                List<string> effects = await mainWindow.EngineHost.GetAvailableWledEffectsAsync();

                bool prevLoading = isLoadingUi;
                isLoadingUi = true;
                try
                {
                    ShutdownPresetComboBox.ItemsSource = presets;
                    ShutdownPresetComboBox.SelectedItem = presets.Find(p => p.PresetId == mainWindow.Settings.ShutdownWledPresetId);

                    ShutdownEffectComboBox.Items.Clear();
                    for (int i = 0; i < effects.Count; i++)
                    {
                        string name = effects[i]?.Trim() ?? string.Empty;
                        if (string.IsNullOrEmpty(name) || string.Equals(name, "RSVD", StringComparison.OrdinalIgnoreCase) || name == "-")
                        {
                            continue;
                        }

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
                    isLoadingUi = prevLoading;
                }
            }
            catch
            {
            }
        }

        private void ShutdownWledBehaviorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi || mainWindow is null) return;
            mainWindow.Settings.ShutdownWledBehavior = (ShutdownWledBehavior)Math.Clamp(ShutdownWledBehaviorComboBox.SelectedIndex, 0, 4);
            UpdateShutdownWledVisibility();
            mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
        }

        private void ShutdownPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi || mainWindow is null) return;
            if (ShutdownPresetComboBox.SelectedItem is WledPresetInfo preset)
            {
                mainWindow.Settings.ShutdownWledPresetId = preset.PresetId;
                mainWindow.SettingsApplyService.SaveOnly(mainWindow.Settings);
            }
        }

        private void ShutdownEffectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (isLoadingUi || mainWindow is null) return;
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
    }
}
