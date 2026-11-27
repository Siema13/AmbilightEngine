using System;
using System.Linq;
using AmbilightEngine.Core.Effects;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AmbilightEngine.Pages;

public sealed partial class DashboardPage
{
    private bool isSyncingCustomEffectsUi;

    private void SyncCustomEffectsUiFromSettings()
    {
        if (mainWindow is null)
        {
            return;
        }

        isSyncingCustomEffectsUi = true;
        try
        {
            var s = mainWindow.Settings;
            CustomEffectComboBox.SelectedIndex = (int)s.CustomEffect;

            int speed = Math.Clamp(s.CustomEffectSpeed, 5, 100);
            CustomEffectSpeedSlider.Value = speed;
            CustomEffectSpeedValueText.Text = $"{speed}%";

            int intensity = Math.Clamp(s.CustomEffectIntensity, 10, 100);
            CustomEffectIntensitySlider.Value = intensity;
            CustomEffectIntensityValueText.Text = $"{intensity}%";

            int spread = Math.Clamp(s.CustomEffectSpread, 10, 100);
            CustomEffectSpreadSlider.Value = spread;
            CustomEffectSpreadValueText.Text = $"{spread}%";

            CustomEffectReverseToggle.IsOn = s.CustomEffectReverse;

            Color c1 = Color.FromArgb(255, s.CustomEffectPrimaryR, s.CustomEffectPrimaryG, s.CustomEffectPrimaryB);
            Color c2 = Color.FromArgb(255, s.CustomEffectSecondaryR, s.CustomEffectSecondaryG, s.CustomEffectSecondaryB);
            CustomEffectPrimaryPicker.Color = c1;
            CustomEffectSecondaryPicker.Color = c2;
            CustomEffectPrimarySwatchButton.Background = new SolidColorBrush(c1);
            CustomEffectSecondarySwatchButton.Background = new SolidColorBrush(c2);

            RefreshCustomEffectPresetsList();
        }
        finally
        {
            isSyncingCustomEffectsUi = false;
        }
    }

    private void RefreshCustomEffectPresetsList(string? selectName = null)
    {
        if (mainWindow is null) return;

        bool prev = isSyncingCustomEffectsUi;
        isSyncingCustomEffectsUi = true;
        try
        {
            CustomEffectPresetComboBox.Items.Clear();
            foreach (CustomEffectPreset preset in mainWindow.Settings.CustomEffectPresets)
            {
                CustomEffectPresetComboBox.Items.Add(preset);
            }

            if (!string.IsNullOrWhiteSpace(selectName))
            {
                CustomEffectPreset? match = mainWindow.Settings.CustomEffectPresets
                    .FirstOrDefault(p => string.Equals(p.Name, selectName, StringComparison.OrdinalIgnoreCase));
                CustomEffectPresetComboBox.SelectedItem = match;
            }

            DeleteCustomEffectPresetButton.IsEnabled = CustomEffectPresetComboBox.SelectedItem is CustomEffectPreset;
        }
        finally
        {
            isSyncingCustomEffectsUi = prev;
        }
    }

    private void OpenEffectsStudioButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null) return;

        var studio = new EffectsStudioWindow(mainWindow, () =>
        {
            DispatcherQueue.TryEnqueue(() => SyncCustomEffectsUiFromSettings());
        });
        studio.Activate();
    }

    private void CustomEffectPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DeleteCustomEffectPresetButton.IsEnabled = CustomEffectPresetComboBox.SelectedItem is CustomEffectPreset;

        if (isSyncingCustomEffectsUi || mainWindow is null) return;
        if (CustomEffectPresetComboBox.SelectedItem is not CustomEffectPreset preset) return;

        var s = mainWindow.Settings;
        if (preset.IsDiyStudioPreset && preset.DiyConfig is not null)
        {
            s.UseDiyStudioEffect = true;
            s.ActiveDiyEffectConfig = preset.DiyConfig;
        }
        else
        {
            s.UseDiyStudioEffect = false;
            s.CustomEffect = preset.Effect;
            s.CustomEffectSpeed = preset.Speed;
            s.CustomEffectIntensity = preset.Intensity;
            s.CustomEffectSpread = preset.Spread;
            s.CustomEffectReverse = preset.ReverseDirection;
            s.CustomEffectPrimaryR = preset.PrimaryR;
            s.CustomEffectPrimaryG = preset.PrimaryG;
            s.CustomEffectPrimaryB = preset.PrimaryB;
            s.CustomEffectSecondaryR = preset.SecondaryR;
            s.CustomEffectSecondaryG = preset.SecondaryG;
            s.CustomEffectSecondaryB = preset.SecondaryB;
        }

        mainWindow.SettingsService.Save(s);
        SyncCustomEffectsUiFromSettings();
        RefreshCustomEffectPresetsList(preset.Name);
    }

    private async void SaveCustomEffectPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null) return;

        var nameBox = new TextBox
        {
            PlaceholderText = "Np. Wieczorny kominek, Neonowa fala",
            Text = CustomEffectPresetComboBox.SelectedItem is CustomEffectPreset existing
                ? existing.Name
                : string.Empty
        };

        var dialog = new ContentDialog
        {
            Title = "Zapisz własny efekt jako preset",
            Content = nameBox,
            PrimaryButtonText = "Zapisz",
            CloseButtonText = "Anuluj",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        string name = nameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var s = mainWindow.Settings;
        s.CustomEffectPresets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        s.CustomEffectPresets.Add(new CustomEffectPreset
        {
            Name = name,
            Effect = s.CustomEffect,
            Speed = s.CustomEffectSpeed,
            Intensity = s.CustomEffectIntensity,
            Spread = s.CustomEffectSpread,
            ReverseDirection = s.CustomEffectReverse,
            PrimaryR = s.CustomEffectPrimaryR,
            PrimaryG = s.CustomEffectPrimaryG,
            PrimaryB = s.CustomEffectPrimaryB,
            SecondaryR = s.CustomEffectSecondaryR,
            SecondaryG = s.CustomEffectSecondaryG,
            SecondaryB = s.CustomEffectSecondaryB
        });

        mainWindow.SettingsService.Save(s);
        RefreshCustomEffectPresetsList(name);
    }

    private void DeleteCustomEffectPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null || CustomEffectPresetComboBox.SelectedItem is not CustomEffectPreset preset)
        {
            return;
        }

        mainWindow.Settings.CustomEffectPresets.Remove(preset);
        mainWindow.SettingsService.Save(mainWindow.Settings);
        RefreshCustomEffectPresetsList();
    }

    private void CustomEffectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingCustomEffectsUi || isLoadingUi || mainWindow is null) return;

        mainWindow.Settings.UseDiyStudioEffect = false;
        mainWindow.Settings.CustomEffect = CustomEffectComboBox.SelectedIndex switch
        {
            1 => CustomAmbientEffect.Aurora,
            2 => CustomAmbientEffect.Wave,
            3 => CustomAmbientEffect.CpuThermal,
            4 => CustomAmbientEffect.Pulse,
            5 => CustomAmbientEffect.RainbowFlow,
            _ => CustomAmbientEffect.Fireplace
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
        if (CustomEffectSpreadValueText is not null && CustomEffectSpreadSlider is not null)
        {
            CustomEffectSpreadValueText.Text = $"{(int)Math.Round(CustomEffectSpreadSlider.Value)}%";
        }

        if (isSyncingCustomEffectsUi || isLoadingUi || mainWindow is null) return;

        mainWindow.Settings.CustomEffectSpeed = (int)Math.Round(CustomEffectSpeedSlider!.Value);
        mainWindow.Settings.CustomEffectIntensity = (int)Math.Round(CustomEffectIntensitySlider!.Value);
        mainWindow.Settings.CustomEffectSpread = (int)Math.Round(CustomEffectSpreadSlider!.Value);
        mainWindow.SettingsService.Save(mainWindow.Settings);
    }

    private void CustomEffectReverseToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingCustomEffectsUi || isLoadingUi || mainWindow is null) return;

        mainWindow.Settings.CustomEffectReverse = CustomEffectReverseToggle.IsOn;
        mainWindow.SettingsService.Save(mainWindow.Settings);
    }

    private void CustomEffectPrimaryPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        CustomEffectPrimarySwatchButton.Background = new SolidColorBrush(args.NewColor);
        if (isSyncingCustomEffectsUi || isLoadingUi || mainWindow is null) return;

        mainWindow.Settings.CustomEffectPrimaryR = args.NewColor.R;
        mainWindow.Settings.CustomEffectPrimaryG = args.NewColor.G;
        mainWindow.Settings.CustomEffectPrimaryB = args.NewColor.B;
        mainWindow.SettingsService.Save(mainWindow.Settings);
    }

    private void CustomEffectSecondaryPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        CustomEffectSecondarySwatchButton.Background = new SolidColorBrush(args.NewColor);
        if (isSyncingCustomEffectsUi || isLoadingUi || mainWindow is null) return;

        mainWindow.Settings.CustomEffectSecondaryR = args.NewColor.R;
        mainWindow.Settings.CustomEffectSecondaryG = args.NewColor.G;
        mainWindow.Settings.CustomEffectSecondaryB = args.NewColor.B;
        mainWindow.SettingsService.Save(mainWindow.Settings);
    }
}
