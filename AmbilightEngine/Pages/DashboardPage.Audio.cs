using System;
using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Pages;

// Część klasy DashboardPage odpowiedzialna za zaawansowane ustawienia Audio Reactive:
// lista rozwijana efektów, presety oraz suwaki pasm, dynamiki, układu i parametrów efektów.
// Suwaki budowane są w kodzie na podstawie opisu (AudioParam), żeby dodanie kolejnego
// parametru wymagało jednej linijki, a nie kilkudziesięciu linii XAML i osobnego handlera.
public sealed partial class DashboardPage
{
    // Opis pojedynczego suwaka: nagłówek, podpowiedź, zakres, sposób odczytu i zapisu
    // wartości w AudioReactiveSettings oraz lista efektów, dla których suwak jest widoczny
    // (null = zawsze).
    private sealed record AudioParam(
        string Header,
        string Hint,
        double Minimum,
        double Maximum,
        double Step,
        string Format,
        Func<AudioReactiveSettings, double> Get,
        Action<AudioReactiveSettings, double> Set,
        AudioReactiveMode[]? Modes = null);

    private sealed class AudioParamControls
    {
        public required AudioParam Param { get; init; }

        public required Slider Slider { get; init; }

        public required TextBlock ValueText { get; init; }

        public required FrameworkElement Container { get; init; }
    }

    private readonly List<AudioParamControls> audioParamControls = new();
    private ComboBox? audioDirectionComboBox;
    private Expander? audioEffectParamsExpander;
    private bool isSyncingAudioAdvancedUi;

    private void OpenAudioStudioButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null) return;

        var studio = new AudioStudioWindow(mainWindow, () =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                isLoadingUi = true;
                try
                {
                    ApplyAudioReactiveEffectToUi(mainWindow.Settings.AudioReactiveMode);
                    ApplyAudioReactiveSettingsToUi(mainWindow.Settings.AudioReactiveSettings);
                    RefreshAudioPresetList();
                }
                finally
                {
                    isLoadingUi = false;
                }
            });
        });
        studio.Activate();
    }

    private static readonly Dictionary<AudioReactiveMode, string> AudioEffectDescriptions = new()
    {
        [AudioReactiveMode.VuMeter] = "Cały pasek świeci kolorem podstawowym, a jasność śledzi głośność.",
        [AudioReactiveMode.SpectrumBar] = "Każda dioda pokazuje inne pasmo widma: bas na początku paska, wysokie tony na końcu.",
        [AudioReactiveMode.BeatPulse] = "Pasek błyska kolorem podstawowym na każde uderzenie rytmu i płynnie gaśnie.",
        [AudioReactiveMode.Energy] = "Jasność i kolor płynnie przechodzą od koloru dodatkowego do podstawowego wraz z głośnością.",
        [AudioReactiveMode.Wave] = "Fala przesuwa się po pasku o krok na każde uderzenie rytmu.",
        [AudioReactiveMode.BassStrobe] = "Ostry błysk na uderzenie basu: kolor przeskakuje z dodatkowego na podstawowy i wygasza się.",
        [AudioReactiveMode.MultiColorSpectrum] = "Pasek dzieli się na trzy części (bas, środek, wysokie) w osobnych kolorach pasm.",
        [AudioReactiveMode.Bar] = "Pasek wypełnia się zgodnie z głośnością, ze znacznikiem szczytu opadającym wolno jak w analogowym VU-metrze.",
        [AudioReactiveMode.Scroll] = "Na każde uderzenie rytmu startuje impuls w kolorze dominującego pasma i przesuwa się po pasku.",
        [AudioReactiveMode.Fade] = "Jasność i kolor płynnie „oddychają” zgodnie z wygładzoną głośnością.",
        [AudioReactiveMode.Blocks] = "Na każde uderzenie rytmu pasek dzieli się na losowe bloki kolorów.",
        [AudioReactiveMode.Wavelength] = "Płynny gradient tęczy przesuwa się po pasku - im głośniej, tym szybciej.",
        [AudioReactiveMode.CenterPulse] = "Symetryczny pierścień rozbłysku rozchodzący się przy uderzeniach rytmu.",
        [AudioReactiveMode.VuRainbow] = "Klasyczny tęczowy wskaźnik poziomu głośności z opadającym szczytem.",
        [AudioReactiveMode.FireBeats] = "Płomienie i żar, których wysokość i intensywność reaguje na bas.",
        [AudioReactiveMode.SparkleAudio] = "Iskrzące rozbłyski napędzane wysokimi tonami i uderzeniami rytmu.",
        [AudioReactiveMode.EqualizerBands] = "8 wyraźnych pasm korektora graficznego od basu po wysokie tony.",
        [AudioReactiveMode.MeteorAudio] = "Świecący meteor przyspieszający wraz z głośnością i beatem.",
        [AudioReactiveMode.DualBandClash] = "Bas i wysokie tony napływają z przeciwnych stron i spotykają się na pasku.",
        [AudioReactiveMode.PlasmaAudio] = "Organiczne fale kolorów falujące w rytm muzyki.",
        [AudioReactiveMode.ClassicVu] = "Klasyczny wskaźnik VU (Zielony → Żółty → Czerwony lub własne kolory Start/Środek/Szczyt)."
    };

    // Suwaki sekcji "Pasma i dynamika".
    private static readonly AudioParam[] BandAndDynamicsParams =
    {
        new("Wzmocnienie basu", "Siła pasma basowego (do granicy bas/średnie) w analizie i efektach.",
            0, 3, 0.05, "F2", s => s.BassGain, (s, v) => s.BassGain = (float)v),
        new("Wzmocnienie średnich", "Siła pasma środkowego (wokale, instrumenty).",
            0, 3, 0.05, "F2", s => s.MidGain, (s, v) => s.MidGain = (float)v),
        new("Wzmocnienie wysokich", "Siła pasma wysokich tonów (talerze, syczące spółgłoski).",
            0, 3, 0.05, "F2", s => s.TrebleGain, (s, v) => s.TrebleGain = (float)v),
        new("Granica bas / średnie (Hz)", "Do tej częstotliwości dźwięk liczy się jako bas.",
            60, 600, 10, "F0", s => s.BassMaxHz, (s, v) => s.BassMaxHz = (int)Math.Round(v)),
        new("Granica średnie / wysokie (Hz)", "Powyżej tej częstotliwości dźwięk liczy się jako wysokie tony.",
            800, 8000, 100, "F0", s => s.MidMaxHz, (s, v) => s.MidMaxHz = (int)Math.Round(v)),
        new("Wzmocnienie poziomu", "Dodatkowe wzmocnienie głośności dla efektów reagujących na poziom (VU Meter, Energy, Bar, Fade, Wavelength).",
            0.25, 3, 0.05, "F2", s => s.LevelGain, (s, v) => s.LevelGain = (float)v),
        new("Narastanie - Attack (ms)", "Jak szybko efekt reaguje na wzrost głośności. 0 = natychmiast.",
            0, 400, 5, "F0", s => s.AttackMs, (s, v) => s.AttackMs = (int)Math.Round(v)),
        new("Opadanie - Release (ms)", "Jak wolno efekt opada po spadku głośności. 0 = natychmiast.",
            0, 2000, 10, "F0", s => s.ReleaseMs, (s, v) => s.ReleaseMs = (int)Math.Round(v))
    };

    // Suwaki sekcji "Układ i jasność" (kierunek jest osobną listą rozwijaną).
    private static readonly AudioParam[] LayoutAndBrightnessParams =
    {
        new("Przesunięcie środka / startu (%)", "Obraca układ efektu wzdłuż paska, żeby dokładnie ustawić środek na ekranie.",
            0, 100, 1, "F0", s => s.StripOffsetPercent, (s, v) => s.StripOffsetPercent = (int)Math.Round(v)),
        new("Liczba segmentów", "Efekt jest powielany na tyle odcinków paska.",
            1, 8, 1, "F0", s => s.SegmentCount, (s, v) => s.SegmentCount = (int)Math.Round(v)),
        new("Jasność minimalna (%)", "Stałe, delikatne podświetlenie kolorem podstawowym tam, gdzie efekt jest czarny.",
            0, 80, 1, "F0", s => s.MinBrightnessPercent, (s, v) => s.MinBrightnessPercent = (int)Math.Round(v)),
        new("Jasność maksymalna (%)", "Ogranicza szczytową jasność efektu.",
            10, 100, 1, "F0", s => s.MaxBrightnessPercent, (s, v) => s.MaxBrightnessPercent = (int)Math.Round(v))
    };

    // Suwaki sekcji "Parametry efektu" - widoczne tylko dla wybranego efektu.
    private static readonly AudioParam[] EffectSpecificParams =
    {
        new("Krzywa widma", "1 = liniowo, 2 = logarytmicznie (więcej miejsca dla basu na początku paska).",
            1, 3, 0.1, "F1", s => s.SpectrumCurve, (s, v) => s.SpectrumCurve = (float)v,
            new[] { AudioReactiveMode.SpectrumBar }),
        new("Minimalna jasność (Energy)", "Jasność paska przy ciszy.",
            0, 0.5, 0.01, "F2", s => s.EnergyMinBrightness, (s, v) => s.EnergyMinBrightness = (float)v,
            new[] { AudioReactiveMode.Energy }),
        new("Krok fali na beat", "O ile przesuwa się fala przy każdym uderzeniu rytmu (ułamek paska).",
            0.02, 0.4, 0.01, "F2", s => s.WaveStepPerBeat, (s, v) => s.WaveStepPerBeat = (float)v,
            new[] { AudioReactiveMode.Wave }),
        new("Szerokość fali", "Szerokość fali jako ułamek długości paska.",
            0.05, 0.6, 0.01, "F2", s => s.WaveWidthPercent, (s, v) => s.WaveWidthPercent = (float)v,
            new[] { AudioReactiveMode.Wave }),
        new("Jasność pasm", "Wzmocnienie jasności każdego z trzech pasm.",
            0.5, 3, 0.1, "F1", s => s.MultiColorBoost, (s, v) => s.MultiColorBoost = (float)v,
            new[] { AudioReactiveMode.MultiColorSpectrum }),
        new("Opadanie szczytu (Bar)", "Jak szybko opada znacznik szczytu (część paska na sekundę).",
            0.1, 2, 0.05, "F2", s => s.BarPeakFallPerSecond, (s, v) => s.BarPeakFallPerSecond = (float)v,
            new[] { AudioReactiveMode.Bar }),
        new("Prędkość przewijania", "Ile diod na sekundę pokonuje impuls.",
            4, 60, 1, "F0", s => s.ScrollSpeed, (s, v) => s.ScrollSpeed = (float)v,
            new[] { AudioReactiveMode.Scroll }),
        new("Długość ogona", "Liczba diod w ogonie za impulsem.",
            0, 10, 1, "F0", s => s.ScrollTailLength, (s, v) => s.ScrollTailLength = (int)Math.Round(v),
            new[] { AudioReactiveMode.Scroll }),
        new("Minimalna jasność (Fade)", "Jasność paska przy ciszy.",
            0, 0.5, 0.01, "F2", s => s.FadeMinBrightness, (s, v) => s.FadeMinBrightness = (float)v,
            new[] { AudioReactiveMode.Fade }),
        new("Minimalna jasność (Wavelength)", "Jasność gradientu przy ciszy.",
            0, 0.9, 0.05, "F2", s => s.WavelengthMinValue, (s, v) => s.WavelengthMinValue = (float)v,
            new[] { AudioReactiveMode.Wavelength })
    };

    // Buduje (raz, w konstruktorze strony) sekcje zaawansowanych ustawień audio wewnątrz
    // AudioAdvancedHost zdefiniowanego w XAML.
    private void BuildAudioAdvancedControls()
    {
        try
        {
            AudioAdvancedHost.Children.Clear();
            audioParamControls.Clear();

            AudioAdvancedHost.Children.Add(CreateAudioSection(
                "Pasma i dynamika",
                BandAndDynamicsParams,
                isEffectSpecific: false,
                extraControl: null));

            audioDirectionComboBox = CreateAudioDirectionComboBox();

            AudioAdvancedHost.Children.Add(CreateAudioSection(
                "Układ i jasność",
                LayoutAndBrightnessParams,
                isEffectSpecific: false,
                extraControl: audioDirectionComboBox));

            audioEffectParamsExpander = CreateAudioSection(
                "Parametry efektu",
                EffectSpecificParams,
                isEffectSpecific: true,
                extraControl: null);

            AudioAdvancedHost.Children.Add(audioEffectParamsExpander);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[DIAG] DashboardPage: nie udało się zbudować zaawansowanych ustawień audio: {ex}");
        }
    }

    private Expander CreateAudioSection(
        string header,
        IEnumerable<AudioParam> parameters,
        bool isEffectSpecific,
        FrameworkElement? extraControl)
    {
        var content = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(4, 8, 4, 4)
        };

        if (extraControl is not null)
        {
            content.Children.Add(extraControl);
        }

        foreach (AudioParam parameter in parameters)
        {
            content.Children.Add(CreateAudioParamRow(parameter));
        }

        return new Expander
        {
            Header = header,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = false,
            Content = content,
            Visibility = isEffectSpecific ? Visibility.Collapsed : Visibility.Visible
        };
    }

    private FrameworkElement CreateAudioParamRow(AudioParam parameter)
    {
        var labelRow = new Grid();

        if (FindStyle("SliderLabelRowGridStyle") is Style rowStyle)
        {
            labelRow.Style = rowStyle;
        }

        labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });

        var label = new TextBlock { Text = parameter.Header };

        if (FindStyle("SliderLabelTextStyle") is Style labelStyle)
        {
            label.Style = labelStyle;
        }

        var valueText = new TextBlock();

        if (FindStyle("SliderValueTextStyle") is Style valueStyle)
        {
            valueText.Style = valueStyle;
        }

        Grid.SetColumn(valueText, 1);
        labelRow.Children.Add(label);
        labelRow.Children.Add(valueText);

        var slider = new Slider
        {
            Minimum = parameter.Minimum,
            Maximum = parameter.Maximum,
            StepFrequency = parameter.Step
        };

        var hint = new TextBlock
        {
            Text = parameter.Hint,
            TextWrapping = TextWrapping.Wrap
        };

        if (FindStyle("SectionSubTextStyle") is Style hintStyle)
        {
            hint.Style = hintStyle;
        }

        var container = new StackPanel { Spacing = 8 };
        container.Children.Add(labelRow);
        container.Children.Add(slider);
        container.Children.Add(hint);

        var controls = new AudioParamControls
        {
            Param = parameter,
            Slider = slider,
            ValueText = valueText,
            Container = container
        };

        audioParamControls.Add(controls);

        valueText.Text = parameter.Get(new AudioReactiveSettings()).ToString(parameter.Format);
        slider.Value = parameter.Get(new AudioReactiveSettings());
        slider.ValueChanged += (_, args) => OnAudioAdvancedSliderChanged(controls, args.NewValue);

        return container;
    }

    private ComboBox CreateAudioDirectionComboBox()
    {
        var comboBox = new ComboBox
        {
            Header = "Kierunek efektu",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        // Kolejność pozycji odpowiada wartościom AudioEffectDirection (0..3).
        comboBox.Items.Add("Normalny (od początku paska)");
        comboBox.Items.Add("Odwrócony (od końca paska)");
        comboBox.Items.Add("Od krawędzi do środka");
        comboBox.Items.Add("Od środka na boki");
        comboBox.SelectedIndex = 0;

        comboBox.SelectionChanged += AudioDirectionComboBox_SelectionChanged;

        return comboBox;
    }

    private static Style? FindStyle(string key)
    {
        return Application.Current.Resources.TryGetValue(key, out object? resource)
            ? resource as Style
            : null;
    }

    // Zapisuje zmienioną kopię ustawień i - jeśli Audio Reactive jest aktywny - przekazuje ją
    // na żywo do silnika (bez restartu przechwytywania dźwięku).
    private void CommitAudioSettings(AudioReactiveSettings updated)
    {
        if (mainWindow is null)
        {
            return;
        }

        mainWindow.Settings.AudioReactiveSettings = updated;
        mainWindow.SettingsService.Save(mainWindow.Settings);

        if (mainWindow.Settings.ActiveDisplayMode == DisplayMode.AudioReactive)
        {
            mainWindow.EngineHost.UpdateAudioReactiveParameters(
                mainWindow.Settings.AudioReactiveMode,
                updated);
        }
    }

    private void OnAudioAdvancedSliderChanged(AudioParamControls controls, double value)
    {
        controls.ValueText.Text = value.ToString(controls.Param.Format);

        if (isLoadingUi || isSyncingAudioAdvancedUi || mainWindow is null)
        {
            return;
        }

        AudioReactiveSettings updated = mainWindow.Settings.AudioReactiveSettings.Clone();
        controls.Param.Set(updated, value);

        CommitAudioSettings(updated);
    }

    private void AudioDirectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isLoadingUi || isSyncingAudioAdvancedUi || mainWindow is null || audioDirectionComboBox is null)
        {
            return;
        }

        int index = audioDirectionComboBox.SelectedIndex;

        if (index < 0)
        {
            return;
        }

        AudioReactiveSettings updated = mainWindow.Settings.AudioReactiveSettings.Clone();
        updated.Direction = (AudioEffectDirection)index;

        CommitAudioSettings(updated);
    }

    // Ustawia suwaki i listę kierunku zgodnie z ustawieniami (bez wywoływania zapisu).
    private void SyncAudioAdvancedControls(AudioReactiveSettings audioSettings)
    {
        isSyncingAudioAdvancedUi = true;

        try
        {
            foreach (AudioParamControls controls in audioParamControls)
            {
                double value = controls.Param.Get(audioSettings);

                controls.Slider.Value = value;
                controls.ValueText.Text = value.ToString(controls.Param.Format);
            }

            if (audioDirectionComboBox is not null)
            {
                int index = (int)audioSettings.Direction;
                audioDirectionComboBox.SelectedIndex = index is >= 0 and <= 3 ? index : 0;
            }
        }
        finally
        {
            isSyncingAudioAdvancedUi = false;
        }
    }

    // Pokazuje tylko suwaki parametrów wybranego efektu; cała sekcja znika, gdy efekt nie ma
    // własnych parametrów.
    private void UpdateAudioAdvancedParamsVisibility(AudioReactiveMode mode)
    {
        bool anyVisible = false;

        foreach (AudioParamControls controls in audioParamControls)
        {
            AudioReactiveMode[]? modes = controls.Param.Modes;

            if (modes is null)
            {
                continue;
            }

            bool isVisible = modes.Contains(mode);
            controls.Container.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
            anyVisible |= isVisible;
        }

        if (audioEffectParamsExpander is not null)
        {
            audioEffectParamsExpander.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateAudioEffectDescription(AudioReactiveMode mode)
    {
        AudioEffectDescriptionText.Text = AudioEffectDescriptions.TryGetValue(mode, out string? description)
            ? description
            : string.Empty;
    }

    private void SelectAudioEffectInComboBox(AudioReactiveMode mode)
    {
        string modeName = mode.ToString();

        foreach (object item in AudioEffectComboBox.Items)
        {
            if (item is ComboBoxItem comboBoxItem && comboBoxItem.Tag is string tag && tag == modeName)
            {
                AudioEffectComboBox.SelectedItem = comboBoxItem;
                return;
            }
        }

        AudioEffectComboBox.SelectedIndex = 0;
    }

    // Zmiana efektu na liście rozwijanej: zapis wyboru, odświeżenie widoczności paneli i opisu,
    // a jeśli Audio Reactive jest już aktywny - aktualizacja na żywo bez restartu dźwięku.
    private void AudioEffectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        AudioReactiveMode selectedMode = ReadSelectedAudioReactiveModeFromUi();

        UpdateAudioBandColorsPanelVisibility(selectedMode);
        UpdateAudioEffectSpecificPanelsVisibility(selectedMode);
        UpdateAudioAdvancedParamsVisibility(selectedMode);
        UpdateAudioEffectDescription(selectedMode);

        mainWindow.Settings.AudioReactiveMode = selectedMode;
        mainWindow.SettingsService.Save(mainWindow.Settings);

        if (mainWindow.Settings.ActiveDisplayMode != DisplayMode.AudioReactive)
        {
            return;
        }

        mainWindow.EngineHost.UpdateAudioReactiveParameters(
            selectedMode,
            mainWindow.Settings.AudioReactiveSettings);
    }

    // --- Presety ustawień audio ---

    // Ładuje listę presetów do ComboBoxa i zaznacza preset o podanej nazwie (jeśli podano).
    private void RefreshAudioPresetList(string? selectName = null)
    {
        if (mainWindow is null)
        {
            return;
        }

        bool previousLoadingState = isLoadingUi;
        isLoadingUi = true;

        try
        {
            AudioPresetComboBox.DisplayMemberPath = nameof(AudioReactivePreset.Name);
            AudioPresetComboBox.ItemsSource = null;
            AudioPresetComboBox.ItemsSource = mainWindow.Settings.AudioPresets;

            AudioReactivePreset? toSelect = selectName is null
                ? null
                : mainWindow.Settings.AudioPresets.FirstOrDefault(
                    p => string.Equals(p.Name, selectName, StringComparison.OrdinalIgnoreCase));

            AudioPresetComboBox.SelectedItem = toSelect;
            DeleteAudioPresetButton.IsEnabled = toSelect is not null;
        }
        finally
        {
            isLoadingUi = previousLoadingState;
        }
    }

    private void AudioPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isLoadingUi || mainWindow is null)
        {
            return;
        }

        if (AudioPresetComboBox.SelectedItem is not AudioReactivePreset preset)
        {
            DeleteAudioPresetButton.IsEnabled = false;
            return;
        }

        DeleteAudioPresetButton.IsEnabled = true;

        AudioReactiveSettings applied = preset.Settings.Clone();

        mainWindow.Settings.AudioReactiveMode = preset.Mode;
        mainWindow.Settings.AudioReactiveSettings = applied;
        mainWindow.SettingsService.Save(mainWindow.Settings);

        isLoadingUi = true;

        try
        {
            ApplyAudioReactiveEffectToUi(preset.Mode);
            ApplyAudioReactiveSettingsToUi(applied);
        }
        finally
        {
            isLoadingUi = false;
        }

        if (mainWindow.Settings.ActiveDisplayMode == DisplayMode.AudioReactive)
        {
            mainWindow.EngineHost.UpdateAudioReactiveParameters(preset.Mode, applied);
        }
    }

    private async void SaveAudioPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null)
        {
            return;
        }

        try
        {
            var nameTextBox = new TextBox
            {
                PlaceholderText = "Np. Impreza, Spokojna muzyka, Film...",
                MaxLength = 60
            };

            var saveDialog = new ContentDialog
            {
                Title = "Zapisz preset audio",
                Content = nameTextBox,
                PrimaryButtonText = "Zapisz",
                CloseButtonText = "Anuluj",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
                IsPrimaryButtonEnabled = false
            };

            nameTextBox.TextChanged += (_, _) =>
                saveDialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(nameTextBox.Text);

            if (await saveDialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            string presetName = nameTextBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(presetName))
            {
                return;
            }

            // Preset o tej samej nazwie jest nadpisywany, żeby lista nie zbierała duplikatów.
            mainWindow.Settings.AudioPresets.RemoveAll(
                p => string.Equals(p.Name, presetName, StringComparison.OrdinalIgnoreCase));

            mainWindow.Settings.AudioPresets.Add(new AudioReactivePreset
            {
                Name = presetName,
                Mode = mainWindow.Settings.AudioReactiveMode,
                Settings = mainWindow.Settings.AudioReactiveSettings.Clone()
            });

            mainWindow.SettingsService.Save(mainWindow.Settings);
            RefreshAudioPresetList(presetName);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DIAG] DashboardPage: nie udało się zapisać presetu audio: {ex}");
        }
    }

    private async void DeleteAudioPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindow is null || AudioPresetComboBox.SelectedItem is not AudioReactivePreset preset)
        {
            return;
        }

        try
        {
            var confirmDialog = new ContentDialog
            {
                Title = "Usunąć preset?",
                Content = $"Preset „{preset.Name}” zostanie trwale usunięty.",
                PrimaryButtonText = "Usuń",
                CloseButtonText = "Anuluj",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };

            if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            mainWindow.Settings.AudioPresets.Remove(preset);
            mainWindow.SettingsService.Save(mainWindow.Settings);
            RefreshAudioPresetList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DIAG] DashboardPage: nie udało się usunąć presetu audio: {ex}");
        }
    }
}
