using System;
using System.Collections.Generic;
using System.Globalization;
using AmbilightEngine.Core.Integrations;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Cli
{
    /// <summary>
    /// Parser argumentów wiersza poleceń dla sterowania z Stream Deck, skryptów i makr.
    /// Obsługuje składnię "--flaga wartość" oraz "--flaga=wartość".
    /// </summary>
    public static class CliArgumentParser
    {
        /// <summary>
        /// Usuwa ścieżkę pliku wykonywalnego (args[0] z Environment.GetCommandLineArgs()),
        /// pozostawiając wyłącznie właściwe argumenty.
        /// </summary>
        public static string[] StripExecutablePath(string[]? rawArgs)
        {
            if (rawArgs is null || rawArgs.Length == 0)
            {
                return Array.Empty<string>();
            }

            string first = rawArgs[0]?.Trim() ?? string.Empty;
            // Usuwamy tylko rzeczywistą ścieżkę/plik wykonywalny (.exe / .dll lub bieżący proces),
            // aby nie wycinać błędnych argumentów pozycyjnych (np. "foo/bar").
            bool isExecutable = !first.StartsWith("-", StringComparison.Ordinal) &&
                (first.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                 first.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                 (!string.IsNullOrEmpty(Environment.ProcessPath) &&
                  string.Equals(first, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)));

            if (isExecutable)
            {
                if (rawArgs.Length == 1)
                {
                    return Array.Empty<string>();
                }

                string[] sliced = new string[rawArgs.Length - 1];
                Array.Copy(rawArgs, 1, sliced, 0, sliced.Length);
                return sliced;
            }

            return rawArgs;
        }

        public static CliCommand Parse(string[]? args)
        {
            var command = new CliCommand();
            if (args is null || args.Length == 0)
            {
                return command;
            }

            string[] tokens = StripExecutablePath(args);
            for (int i = 0; i < tokens.Length; i++)
            {
                string rawToken = tokens[i]?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(rawToken))
                {
                    continue;
                }

                string flag = rawToken;
                string? inlineValue = null;

                int eqIndex = rawToken.IndexOf('=');
                if (eqIndex > 0 && rawToken.StartsWith("-", StringComparison.Ordinal))
                {
                    flag = rawToken[..eqIndex];
                    inlineValue = rawToken[(eqIndex + 1)..];
                }

                string normalizedFlag = flag.ToLowerInvariant();

                switch (normalizedFlag)
                {
                    case "--profile":
                    case "-p":
                    {
                        if (!TryConsumeValue(tokens, ref i, inlineValue, out string val))
                        {
                            command.Errors.Add("Brak nazwy profilu po fladze --profile.");
                        }
                        else
                        {
                            command.ProfileName = val;
                        }
                        break;
                    }

                    case "--mode":
                    case "-m":
                    {
                        if (!TryConsumeValue(tokens, ref i, inlineValue, out string val))
                        {
                            command.Errors.Add("Brak nazwy trybu po fladze --mode.");
                        }
                        else if (HomeAssistantDiscoveryBuilder.TryParseEffectToDisplayMode(val, out DisplayMode mode))
                        {
                            command.Mode = mode;
                        }
                        else
                        {
                            command.Errors.Add($"Nieznany tryb wyświetlania: '{val}'. Dozwolone: VideoSync, StaticColor, WledEffects, AudioReactive.");
                        }
                        break;
                    }

                    case "--brightness":
                    case "-b":
                    {
                        if (!TryConsumeValue(tokens, ref i, inlineValue, out string val, allowNegativeNumber: true))
                        {
                            command.Errors.Add("Brak wartości jasności po fladze --brightness.");
                        }
                        else
                        {
                            string trimmed = val.Trim().TrimEnd('%');
                            if ((trimmed.StartsWith('+') || trimmed.StartsWith('-')) &&
                                int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta))
                            {
                                command.BrightnessDelta = Math.Clamp(delta, -100, 100);
                                command.BrightnessPercent = null;
                            }
                            else if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
                            {
                                command.BrightnessPercent = Math.Clamp(pct, 0, 100);
                                command.BrightnessDelta = null;
                            }
                            else
                            {
                                command.Errors.Add($"Nieprawidłowa wartość jasności: '{val}'. Oczekiwano 0..100 lub +N/-N.");
                            }
                        }
                        break;
                    }

                    case "--color":
                    case "-c":
                    {
                        if (!TryConsumeValue(tokens, ref i, inlineValue, out string val))
                        {
                            command.Errors.Add("Brak koloru po fladze --color.");
                        }
                        else if (TryParseColor(val, out var rgb))
                        {
                            command.StaticColor = rgb;
                        }
                        else
                        {
                            command.Errors.Add($"Nieprawidłowy format koloru: '{val}'. Użyj #RRGGBB lub R,G,B.");
                        }
                        break;
                    }

                    case "--scene":
                    case "-s":
                    {
                        if (!TryConsumeValue(tokens, ref i, inlineValue, out string val))
                        {
                            command.Errors.Add("Brak nazwy sceny po fladze --scene.");
                        }
                        else
                        {
                            command.SceneName = val;
                        }
                        break;
                    }

                    case "--preset":
                    {
                        if (!TryConsumeValue(tokens, ref i, inlineValue, out string val))
                        {
                            command.Errors.Add("Brak numeru presetu po fladze --preset.");
                        }
                        else if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int presetId) && presetId > 0)
                        {
                            command.WledPresetId = presetId;
                        }
                        else
                        {
                            command.Errors.Add($"Nieprawidłowy numer presetu WLED: '{val}'.");
                        }
                        break;
                    }

                    case "--toggle":
                        command.PowerAction = CliPowerAction.Toggle;
                        break;

                    case "--on":
                    case "--start":
                        command.PowerAction = CliPowerAction.On;
                        break;

                    case "--off":
                    case "--stop":
                        command.PowerAction = CliPowerAction.Off;
                        break;

                    case "--blackout":
                        command.Blackout = true;
                        break;

                    case "--show":
                        command.ShowWindow = true;
                        break;

                    case "--tray":
                        command.StartTray = true;
                        break;

                    default:
                        command.Errors.Add($"Nieznany argument: '{rawToken}'.");
                        break;
                }
            }

            return command;
        }

        private static bool TryConsumeValue(
            string[] tokens,
            ref int index,
            string? inlineValue,
            out string value,
            bool allowNegativeNumber = false)
        {
            if (inlineValue is not null)
            {
                value = inlineValue.Trim().Trim('"');
                return !string.IsNullOrWhiteSpace(value);
            }

            if (index + 1 < tokens.Length)
            {
                string next = tokens[index + 1]?.Trim() ?? string.Empty;
                // Nie zjadaj kolejnej flagi (--... ani krótkich flag -p/-m/-b/-c/-s).
                // Wartości ujemne (np. --brightness -10) są dozwolone tylko przy allowNegativeNumber.
                bool isNextFlag = next.StartsWith("--", StringComparison.Ordinal) ||
                                  IsShortFlagToken(next) ||
                                  (next.StartsWith("-", StringComparison.Ordinal) &&
                                   !(allowNegativeNumber && IsNegativeIntegerToken(next)));

                if (!isNextFlag)
                {
                    index++;
                    value = next.Trim('"');
                    return !string.IsNullOrWhiteSpace(value);
                }
            }

            value = string.Empty;
            return false;
        }

        private static bool IsShortFlagToken(string token)
        {
            if (token.Length < 2 || token[0] != '-' || token[1] == '-')
            {
                return false;
            }

            string flagPart = token.Contains('=') ? token[..token.IndexOf('=')] : token;
            return flagPart.Equals("-p", StringComparison.OrdinalIgnoreCase) ||
                   flagPart.Equals("-m", StringComparison.OrdinalIgnoreCase) ||
                   flagPart.Equals("-b", StringComparison.OrdinalIgnoreCase) ||
                   flagPart.Equals("-c", StringComparison.OrdinalIgnoreCase) ||
                   flagPart.Equals("-s", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsNegativeIntegerToken(string token)
        {
            string trimmed = token.TrimEnd('%');
            return trimmed.Length >= 2 &&
                   trimmed[0] == '-' &&
                   int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        }

        internal static bool TryParseColor(string input, out (byte R, byte G, byte B) rgb)
        {
            rgb = default;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string trimmed = input.Trim();

            // Format #RRGGBB lub RRGGBB
            string hex = trimmed.StartsWith('#') ? trimmed[1..] : trimmed;
            if (hex.Length == 6 &&
                byte.TryParse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte hr) &&
                byte.TryParse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte hg) &&
                byte.TryParse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte hb))
            {
                rgb = (hr, hg, hb);
                return true;
            }

            // Format R,G,B
            string[] parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 3 &&
                byte.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r) &&
                byte.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g) &&
                byte.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b))
            {
                rgb = (r, g, b);
                return true;
            }

            return false;
        }
    }
}
