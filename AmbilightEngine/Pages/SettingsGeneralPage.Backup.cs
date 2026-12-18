using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AmbilightEngine.Pages
{
    // Część klasy SettingsGeneralPage: karta "Kopia zapasowa konfiguracji" (eksport i import
    // całej konfiguracji do pliku JSON). Karta jest budowana w kodzie i dołączana do siatki kart
    // razem z kartami z XAML (patrz AttachCardLayout).
    public sealed partial class SettingsGeneralPage
    {
        private CheckBox? includeMqttPasswordCheckBox;
        private TextBlock? backupStatusText;

        private static Style? FindResourceStyle(string key)
        {
            return Application.Current.Resources.TryGetValue(key, out object? resource)
                ? resource as Style
                : null;
        }

        private Border BuildBackupCard()
        {
            var header = new TextBlock { Text = "Kopia zapasowa konfiguracji" };
            var description = new TextBlock
            {
                Text = "Zapisz całą konfigurację (Mapa Pokoju 2D, kalibracja 6-osiowa, sceny, profile, skróty, motyw, " +
                       "układ kart, ustawienia obrazu i audio, MQTT) do jednego pliku albo wczytaj ją z pliku. Po imporcie " +
                       "zalecane jest ponowne uruchomienie aplikacji.",
                TextWrapping = TextWrapping.Wrap
            };

            if (FindResourceStyle("SectionHeaderTextStyle") is Style headerStyle)
            {
                header.Style = headerStyle;
            }

            if (FindResourceStyle("SectionSubTextStyle") is Style subStyle)
            {
                description.Style = subStyle;
            }

            includeMqttPasswordCheckBox = new CheckBox
            {
                Content = "Dołącz hasło MQTT do pliku (domyślnie pomijane)"
            };

            var exportButton = new Button { Content = "Eksportuj konfigurację..." };
            var importButton = new Button { Content = "Importuj konfigurację..." };

            if (FindResourceStyle("MaterialTonalButtonStyle") is Style buttonStyle)
            {
                exportButton.Style = buttonStyle;
                importButton.Style = buttonStyle;
            }

            exportButton.Click += async (_, _) => await ExportConfigurationAsync();
            importButton.Click += async (_, _) => await ImportConfigurationAsync();

            var buttons = new AmbilightEngine.Controls.WrapPanel { HorizontalSpacing = 10, VerticalSpacing = 8 };
            buttons.Children.Add(exportButton);
            buttons.Children.Add(importButton);

            backupStatusText = new TextBlock { TextWrapping = TextWrapping.Wrap };

            if (FindResourceStyle("SectionSubTextStyle") is Style statusStyle)
            {
                backupStatusText.Style = statusStyle;
            }

            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(header);
            content.Children.Add(description);
            content.Children.Add(includeMqttPasswordCheckBox);
            content.Children.Add(buttons);
            content.Children.Add(backupStatusText);

            var card = new Border { Child = content };

            if (FindResourceStyle("CardStyle") is Style cardStyle)
            {
                card.Style = cardStyle;
            }

            return card;
        }

        private void SetBackupStatus(string message)
        {
            if (backupStatusText is not null)
            {
                backupStatusText.Text = message;
            }
        }

        private static MainWindow? GetMainWindow() => (Application.Current as App)?.MainAppWindow;

        private async Task ExportConfigurationAsync()
        {
            MainWindow? window = GetMainWindow();

            if (window is null)
            {
                SetBackupStatus("Nie znaleziono głównego okna aplikacji.");
                return;
            }

            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = $"AmbilightEngine-konfiguracja-{DateTime.Now:yyyyMMdd-HHmm}"
                };

                picker.FileTypeChoices.Add("Konfiguracja Ambilight", new List<string> { ".json" });
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

                StorageFile? file = await picker.PickSaveFileAsync();

                if (file is null)
                {
                    return;
                }

                // Najpierw zapisujemy bieżący stan, żeby plik zawierał ostatnie zmiany.
                window.SettingsService.Save(window.Settings);

                bool includeSecrets = includeMqttPasswordCheckBox?.IsChecked == true;
                string json = ConfigurationBackupService.CreateBackupJson(window.Settings, includeSecrets);

                await FileIO.WriteTextAsync(file, json);

                SetBackupStatus($"Zapisano konfigurację: {file.Path}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] SettingsGeneralPage: błąd eksportu konfiguracji: {ex}");
                SetBackupStatus($"Nie udało się wyeksportować konfiguracji: {ex.Message}");
            }
        }

        private async Task ImportConfigurationAsync()
        {
            MainWindow? window = GetMainWindow();

            if (window is null)
            {
                SetBackupStatus("Nie znaleziono głównego okna aplikacji.");
                return;
            }

            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add(".json");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));

                StorageFile? file = await picker.PickSingleFileAsync();

                if (file is null)
                {
                    return;
                }

                string json = await FileIO.ReadTextAsync(file);
                AmbilightSettings imported = ConfigurationBackupService.ParseBackupJson(json);

                var confirmDialog = new ContentDialog
                {
                    Title = "Zaimportować konfigurację?",
                    Content = "Obecne ustawienia (profile, skróty, motyw, układ kart, obraz, audio, MQTT) " +
                              "zostaną zastąpione zawartością pliku. Tej operacji nie można cofnąć.",
                    PrimaryButtonText = "Importuj",
                    CloseButtonText = "Anuluj",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };

                if (await confirmDialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }

                ConfigurationBackupService.CopySettings(imported, window.Settings);
                window.SettingsService.Save(window.Settings);

                SetBackupStatus("Zaimportowano konfigurację. Uruchom ponownie aplikację, aby zastosować wszystkie zmiany.");

                await OfferRestartAsync(window);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DIAG] SettingsGeneralPage: błąd importu konfiguracji: {ex}");
                SetBackupStatus($"Nie udało się zaimportować konfiguracji: {ex.Message}");
            }
        }

        // Proponuje natychmiastowy restart. Nowy proces startuje z opóźnieniem, żeby poprzedni zdążył
        // zwolnić blokadę pojedynczej instancji.
        private async Task OfferRestartAsync(MainWindow window)
        {
            var restartDialog = new ContentDialog
            {
                Title = "Konfiguracja zaimportowana",
                Content = "Aby wszystkie ustawienia zaczęły działać, aplikacja powinna zostać uruchomiona ponownie.",
                PrimaryButtonText = "Uruchom ponownie teraz",
                CloseButtonText = "Później",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };

            if (await restartDialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            string? executablePath = Environment.ProcessPath;

            if (string.IsNullOrEmpty(executablePath) || !File.Exists(executablePath))
            {
                SetBackupStatus("Nie można ustalić ścieżki aplikacji - uruchom ją ponownie ręcznie.");
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c timeout /t 2 /nobreak >nul & start \"\" \"{executablePath}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });

            window.ExitCommand.Execute(null);
        }
    }
}
