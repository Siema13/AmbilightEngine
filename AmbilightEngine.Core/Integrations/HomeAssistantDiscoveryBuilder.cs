using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Integrations
{
    /// <summary>
    /// Sparsowana komenda JSON z Home Assistant dla encji MQTT Light (schema: json).
    /// Wszystkie pola są opcjonalne — Home Assistant wysyła tylko zmieniane atrybuty.
    /// </summary>
    public sealed class HomeAssistantLightCommand
    {
        public bool? TurnOn { get; init; }
        public int? BrightnessPercent { get; init; }
        public (byte R, byte G, byte B)? Color { get; init; }
        public DisplayMode? EffectMode { get; init; }
        public string? RawEffect { get; init; }
    }

    /// <summary>
    /// Buduje payloady MQTT Discovery i stanu JSON zgodne ze specyfikacją Home Assistant
    /// (MQTT Light JSON schema + MQTT Select dla profili) oraz parsuje przychodzące komendy.
    /// </summary>
    public static class HomeAssistantDiscoveryBuilder
    {
        public const string EffectVideoSync = "Video Sync";
        public const string EffectStaticColor = "Static Color";
        public const string EffectWledEffects = "WLED Effects";
        public const string EffectAudioReactive = "Audio Reactive";

        private static readonly string[] SupportedEffects =
        {
            EffectVideoSync,
            EffectStaticColor,
            EffectWledEffects,
            EffectAudioReactive
        };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = false
        };

        /// <summary>
        /// Normalizuje identyfikator urządzenia do bezpiecznego formatu Home Assistant ([a-z0-9_-]).
        /// </summary>
        public static string SanitizeNodeId(string? rawId)
        {
            string source = string.IsNullOrWhiteSpace(rawId)
                ? Environment.MachineName
                : rawId.Trim();

            var sb = new StringBuilder(source.Length);
            foreach (char ch in source.ToLowerInvariant())
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-')
                {
                    sb.Append(ch);
                }
                else if (sb.Length > 0 && sb[^1] != '_')
                {
                    sb.Append('_');
                }
            }

            string result = sb.ToString().Trim('_');
            return string.IsNullOrEmpty(result) ? "ambilight_engine" : result;
        }

        public static string NormalizeTopicSegment(string? segment, string fallback)
        {
            string normalized = (segment ?? string.Empty).Trim().Trim('/');
            return string.IsNullOrWhiteSpace(normalized) ? fallback : normalized;
        }

        public static string BuildLightDiscoveryTopic(string discoveryPrefix, string nodeId)
        {
            string prefix = NormalizeTopicSegment(discoveryPrefix, "homeassistant");
            string safeNode = SanitizeNodeId(nodeId);
            return $"{prefix}/light/{safeNode}/config";
        }

        public static string BuildProfileSelectDiscoveryTopic(string discoveryPrefix, string nodeId)
        {
            string prefix = NormalizeTopicSegment(discoveryPrefix, "homeassistant");
            string safeNode = SanitizeNodeId(nodeId);
            return $"{prefix}/select/{safeNode}_profile/config";
        }

        public static string BuildLightStateTopic(string topicPrefix)
            => $"{NormalizeTopicSegment(topicPrefix, "ambilight")}/light/state";

        public static string BuildLightCommandTopic(string topicPrefix)
            => $"{NormalizeTopicSegment(topicPrefix, "ambilight")}/light/set";

        public static string BuildAvailabilityTopic(string topicPrefix)
            => $"{NormalizeTopicSegment(topicPrefix, "ambilight")}/status/connection";

        public static string BuildProfileStateTopic(string topicPrefix)
            => $"{NormalizeTopicSegment(topicPrefix, "ambilight")}/status/profile";

        public static string BuildProfileCommandTopic(string topicPrefix)
            => $"{NormalizeTopicSegment(topicPrefix, "ambilight")}/command/profile";

        public static string BuildHomeAssistantBirthTopic(string discoveryPrefix)
            => $"{NormalizeTopicSegment(discoveryPrefix, "homeassistant")}/status";

        /// <summary>
        /// Buduje konfigurację discovery dla głównej encji światła (light) ze schematem JSON,
        /// obsługą jasności 0..100, koloru RGB oraz listy trybów wyświetlania jako efektów.
        /// </summary>
        public static string BuildLightDiscoveryPayload(
            string topicPrefix,
            string nodeId,
            string? deviceDisplayName = null,
            string? swVersion = null)
        {
            string safeNode = SanitizeNodeId(nodeId);
            var root = new JsonObject
            {
                ["unique_id"] = $"{safeNode}_light",
                ["name"] = "Ambilight",
                ["icon"] = "mdi:television-ambient-light",
                ["schema"] = "json",
                ["state_topic"] = BuildLightStateTopic(topicPrefix),
                ["command_topic"] = BuildLightCommandTopic(topicPrefix),
                ["availability_topic"] = BuildAvailabilityTopic(topicPrefix),
                ["payload_available"] = "online",
                ["payload_not_available"] = "offline",
                ["brightness"] = true,
                ["brightness_scale"] = 100,
                ["supported_color_modes"] = new JsonArray("rgb"),
                ["effect"] = true,
                ["effect_list"] = new JsonArray(SupportedEffects.Select(e => (JsonNode)e).ToArray()),
                ["optimistic"] = false,
                ["device"] = BuildDeviceObject(safeNode, deviceDisplayName, swVersion)
            };

            return root.ToJsonString(JsonOptions);
        }

        /// <summary>
        /// Buduje konfigurację discovery dla encji select pozwalającej wybierać profil z Home Assistant.
        /// </summary>
        public static string BuildProfileSelectDiscoveryPayload(
            string topicPrefix,
            string nodeId,
            IEnumerable<string> profileNames,
            string? deviceDisplayName = null,
            string? swVersion = null)
        {
            string safeNode = SanitizeNodeId(nodeId);
            var uniqueOptions = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (profileNames is not null)
            {
                foreach (string name in profileNames)
                {
                    string trimmed = (name ?? string.Empty).Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed) && seen.Add(trimmed))
                    {
                        uniqueOptions.Add(trimmed);
                    }
                }
            }

            if (uniqueOptions.Count == 0)
            {
                uniqueOptions.Add("Domyślny");
            }

            var root = new JsonObject
            {
                ["unique_id"] = $"{safeNode}_profile",
                ["name"] = "Profil Ambilight",
                ["icon"] = "mdi:palette-swatch",
                ["state_topic"] = BuildProfileStateTopic(topicPrefix),
                ["command_topic"] = BuildProfileCommandTopic(topicPrefix),
                ["availability_topic"] = BuildAvailabilityTopic(topicPrefix),
                ["payload_available"] = "online",
                ["payload_not_available"] = "offline",
                ["options"] = new JsonArray(uniqueOptions.Select(o => (JsonNode)o).ToArray()),
                ["device"] = BuildDeviceObject(safeNode, deviceDisplayName, swVersion)
            };

            return root.ToJsonString(JsonOptions);
        }

        /// <summary>
        /// Buduje bieżący stan JSON encji światła (publikowany na {prefix}/light/state).
        /// </summary>
        public static string BuildLightStatePayload(
            bool isOn,
            int brightnessPercent,
            byte colorR,
            byte colorG,
            byte colorB,
            DisplayMode displayMode)
        {
            int clampedBrightness = Math.Clamp(brightnessPercent, 0, 100);
            var root = new JsonObject
            {
                ["state"] = isOn ? "ON" : "OFF",
                ["brightness"] = clampedBrightness,
                ["color_mode"] = "rgb",
                ["color"] = new JsonObject
                {
                    ["r"] = colorR,
                    ["g"] = colorG,
                    ["b"] = colorB
                },
                ["effect"] = MapDisplayModeToEffect(displayMode)
            };

            return root.ToJsonString(JsonOptions);
        }

        /// <summary>
        /// Parsuje przychodzący payload JSON z {prefix}/light/set (lub proste "ON"/"OFF").
        /// Zwraca null dla pustego lub całkowicie niepoprawnego payloadu.
        /// </summary>
        public static HomeAssistantLightCommand? ParseLightCommand(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
            {
                return null;
            }

            string trimmed = payload.Trim();

            // Kompatybilność wsteczna z prostym tekstem ON/OFF
            if (trimmed.Equals("ON", StringComparison.OrdinalIgnoreCase))
            {
                return new HomeAssistantLightCommand { TurnOn = true };
            }

            if (trimmed.Equals("OFF", StringComparison.OrdinalIgnoreCase))
            {
                return new HomeAssistantLightCommand { TurnOn = false };
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                JsonElement root = doc.RootElement;

                bool? turnOn = null;
                if (root.TryGetProperty("state", out JsonElement stateEl) &&
                    stateEl.ValueKind == JsonValueKind.String)
                {
                    string stateStr = (stateEl.GetString() ?? string.Empty).Trim();
                    if (stateStr.Equals("ON", StringComparison.OrdinalIgnoreCase))
                    {
                        turnOn = true;
                    }
                    else if (stateStr.Equals("OFF", StringComparison.OrdinalIgnoreCase))
                    {
                        turnOn = false;
                    }
                }

                int? brightness = null;
                if (root.TryGetProperty("brightness", out JsonElement brightnessEl))
                {
                    if (brightnessEl.ValueKind == JsonValueKind.Number && brightnessEl.TryGetDouble(out double bVal))
                    {
                        brightness = Math.Clamp((int)Math.Round(bVal), 0, 100);
                    }
                    else if (brightnessEl.ValueKind == JsonValueKind.String &&
                             int.TryParse(brightnessEl.GetString(), out int parsedB))
                    {
                        brightness = Math.Clamp(parsedB, 0, 100);
                    }
                }

                (byte R, byte G, byte B)? color = null;
                if (root.TryGetProperty("color", out JsonElement colorEl) &&
                    colorEl.ValueKind == JsonValueKind.Object)
                {
                    if (TryReadByte(colorEl, "r", out byte r) &&
                        TryReadByte(colorEl, "g", out byte g) &&
                        TryReadByte(colorEl, "b", out byte b))
                    {
                        color = (r, g, b);
                    }
                }

                DisplayMode? effectMode = null;
                string? rawEffect = null;
                if (root.TryGetProperty("effect", out JsonElement effectEl) &&
                    effectEl.ValueKind == JsonValueKind.String)
                {
                    rawEffect = effectEl.GetString()?.Trim();
                    if (TryParseEffectToDisplayMode(rawEffect, out DisplayMode parsedMode))
                    {
                        effectMode = parsedMode;
                    }
                }

                if (turnOn is null && brightness is null && color is null && effectMode is null && string.IsNullOrWhiteSpace(rawEffect))
                {
                    return null;
                }

                return new HomeAssistantLightCommand
                {
                    TurnOn = turnOn,
                    BrightnessPercent = brightness,
                    Color = color,
                    EffectMode = effectMode,
                    RawEffect = rawEffect
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static string MapDisplayModeToEffect(DisplayMode mode) => mode switch
        {
            DisplayMode.VideoSync => EffectVideoSync,
            DisplayMode.StaticColor => EffectStaticColor,
            DisplayMode.WledEffects => EffectWledEffects,
            DisplayMode.AudioReactive => EffectAudioReactive,
            _ => EffectVideoSync
        };

        public static bool TryParseEffectToDisplayMode(string? effect, out DisplayMode mode)
        {
            mode = DisplayMode.VideoSync;
            if (string.IsNullOrWhiteSpace(effect))
            {
                return false;
            }

            string normalized = effect.Trim().Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);

            if (normalized.Equals("VideoSync", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Video", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Ambilight", StringComparison.OrdinalIgnoreCase))
            {
                mode = DisplayMode.VideoSync;
                return true;
            }

            if (normalized.Equals("StaticColor", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Static", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Solid", StringComparison.OrdinalIgnoreCase))
            {
                mode = DisplayMode.StaticColor;
                return true;
            }

            if (normalized.Equals("WledEffects", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Wled", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Effects", StringComparison.OrdinalIgnoreCase))
            {
                mode = DisplayMode.WledEffects;
                return true;
            }

            if (normalized.Equals("AudioReactive", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Audio", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Music", StringComparison.OrdinalIgnoreCase))
            {
                mode = DisplayMode.AudioReactive;
                return true;
            }

            return false;
        }

        private static JsonObject BuildDeviceObject(string safeNode, string? deviceDisplayName, string? swVersion)
        {
            string name = string.IsNullOrWhiteSpace(deviceDisplayName)
                ? $"AmbilightEngine ({Environment.MachineName})"
                : deviceDisplayName.Trim();

            return new JsonObject
            {
                ["identifiers"] = new JsonArray($"ambilightengine_{safeNode}"),
                ["name"] = name,
                ["manufacturer"] = "AmbilightEngine",
                ["model"] = "Windows Ambilight Controller",
                ["sw_version"] = string.IsNullOrWhiteSpace(swVersion) ? "1.0" : swVersion.Trim()
            };
        }

        private static bool TryReadByte(JsonElement obj, string propName, out byte value)
        {
            value = 0;
            if (!obj.TryGetProperty(propName, out JsonElement el))
            {
                return false;
            }

            if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double num))
            {
                value = (byte)Math.Clamp((int)Math.Round(num), 0, 255);
                return true;
            }

            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int parsed))
            {
                value = (byte)Math.Clamp(parsed, 0, 255);
                return true;
            }

            return false;
        }
    }
}
