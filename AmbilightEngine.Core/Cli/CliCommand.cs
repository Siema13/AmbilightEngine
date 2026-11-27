using System.Collections.Generic;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Cli
{
    public enum CliPowerAction
    {
        None = 0,
        On,
        Off,
        Toggle
    }

    /// <summary>
    /// Sparsowane polecenia z wiersza poleceń (CLI / Stream Deck / makra).
    /// Pojedyncze wywołanie może łączyć wiele flag, np. --mode StaticColor --color #FF8000 --brightness 75.
    /// </summary>
    public sealed class CliCommand
    {
        public string? ProfileName { get; set; }
        public DisplayMode? Mode { get; set; }
        public int? BrightnessPercent { get; set; }
        public int? BrightnessDelta { get; set; }
        public (byte R, byte G, byte B)? StaticColor { get; set; }
        public string? SceneName { get; set; }
        public int? WledPresetId { get; set; }
        public CliPowerAction PowerAction { get; set; } = CliPowerAction.None;
        public bool Blackout { get; set; }
        public bool ShowWindow { get; set; }
        public bool StartTray { get; set; }
        public List<string> Errors { get; } = new();

        public bool HasExecutableAction =>
            !string.IsNullOrWhiteSpace(ProfileName) ||
            Mode.HasValue ||
            BrightnessPercent.HasValue ||
            BrightnessDelta.HasValue ||
            StaticColor.HasValue ||
            !string.IsNullOrWhiteSpace(SceneName) ||
            WledPresetId.HasValue ||
            PowerAction != CliPowerAction.None ||
            Blackout ||
            ShowWindow;

        public bool HasErrors => Errors.Count > 0;
    }

    public sealed class IpcCommandMessage
    {
        public string[] Args { get; set; } = System.Array.Empty<string>();
    }

    public sealed class IpcCommandResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;

        public static IpcCommandResponse Ok(string message = "OK") => new() { Success = true, Message = message };
        public static IpcCommandResponse Fail(string message) => new() { Success = false, Message = message };
    }
}
