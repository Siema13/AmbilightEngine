using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace AmbilightEngine.Core.SystemState
{
    // Koperta pliku kopii zapasowej konfiguracji: wersja formatu, data eksportu i same ustawienia.
    public sealed class ConfigurationBackup
    {
        public int FormatVersion { get; set; } = ConfigurationBackupService.CurrentFormatVersion;

        public string AppName { get; set; } = "AmbilightEngine";

        public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;

        public AmbilightSettings Settings { get; set; } = new();
    }

    // Eksport i import całej konfiguracji aplikacji do jednego pliku JSON (profile, skróty, motyw,
    // układy kart, audio, MQTT i pozostałe ustawienia). Logika jest niezależna od interfejsu,
    // więc da się ją wywołać także z CLI.
    public static class ConfigurationBackupService
    {
        public const int CurrentFormatVersion = 1;

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        // Tworzy JSON z kopią konfiguracji. Hasło MQTT jest domyślnie pomijane, żeby plik można było
        // bezpiecznie przenosić między komputerami. Działa na kopii, nie na bieżących ustawieniach.
        public static string CreateBackupJson(AmbilightSettings settings, bool includeSecrets)
        {
            ArgumentNullException.ThrowIfNull(settings);

            string settingsJson = JsonSerializer.Serialize(settings, JsonOptions);
            AmbilightSettings copy = JsonSerializer.Deserialize<AmbilightSettings>(settingsJson)
                ?? throw new InvalidOperationException("Nie udało się skopiować ustawień do eksportu.");

            if (!includeSecrets)
            {
                copy.MqttPassword = string.Empty;
            }

            var backup = new ConfigurationBackup { Settings = copy };

            return JsonSerializer.Serialize(backup, JsonOptions);
        }

        // Odczytuje plik kopii zapasowej. Akceptuje zarówno plik z koperty eksportu, jak i zwykły
        // settings.json. Rzuca JsonException/InvalidDataException z czytelnym komunikatem, gdy plik
        // jest uszkodzony albo pochodzi z nowszej wersji formatu.
        public static AmbilightSettings ParseBackupJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new System.IO.InvalidDataException("Plik jest pusty.");
            }

            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new System.IO.InvalidDataException("Nieprawidłowy format pliku konfiguracji.");
            }

            bool isEnvelope = root.TryGetProperty(nameof(ConfigurationBackup.FormatVersion), out JsonElement versionElement)
                && root.TryGetProperty(nameof(ConfigurationBackup.Settings), out _);

            if (isEnvelope)
            {
                if (versionElement.ValueKind == JsonValueKind.Number
                    && versionElement.GetInt32() > CurrentFormatVersion)
                {
                    throw new System.IO.InvalidDataException(
                        "Plik pochodzi z nowszej wersji aplikacji i nie może zostać zaimportowany.");
                }

                ConfigurationBackup? backup = JsonSerializer.Deserialize<ConfigurationBackup>(json);

                return backup?.Settings
                    ?? throw new System.IO.InvalidDataException("Plik nie zawiera ustawień.");
            }

            return JsonSerializer.Deserialize<AmbilightSettings>(json)
                ?? throw new System.IO.InvalidDataException("Plik nie zawiera ustawień.");
        }

        // Kopiuje wszystkie publiczne, zapisywalne właściwości z importowanych ustawień do żywego
        // obiektu (inne części aplikacji trzymają referencję do tego samego obiektu, więc nie można
        // go podmienić). Puste hasło MQTT w pliku nie kasuje hasła zapisanego na tym komputerze.
        public static void CopySettings(AmbilightSettings source, AmbilightSettings target)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(target);

            string existingMqttPassword = target.MqttPassword;

            PropertyInfo[] properties = typeof(AmbilightSettings)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.CanRead
                    && property.CanWrite
                    && property.GetIndexParameters().Length == 0)
                .ToArray();

            foreach (PropertyInfo property in properties)
            {
                property.SetValue(target, property.GetValue(source));
            }

            if (string.IsNullOrEmpty(target.MqttPassword))
            {
                target.MqttPassword = existingMqttPassword;
            }
        }
    }
}
