using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Effects
{
    /// <summary>
    /// Zapisany przez użytkownika preset własnego efektu C# (60 FPS).
    /// </summary>
    public sealed class CustomEffectPreset
    {
        public string Name { get; set; } = "Mój efekt";
        public CustomAmbientEffect Effect { get; set; } = CustomAmbientEffect.Wave;
        public int Speed { get; set; } = 50;
        public int Intensity { get; set; } = 75;
        public int Spread { get; set; } = 50;
        public bool ReverseDirection { get; set; }
        public byte PrimaryR { get; set; } = 255;
        public byte PrimaryG { get; set; } = 110;
        public byte PrimaryB { get; set; } = 20;
        public byte SecondaryR { get; set; } = 30;
        public byte SecondaryG { get; set; } = 180;
        public byte SecondaryB { get; set; } = 255;

        public bool IsDiyStudioPreset { get; set; }
        public CustomDiyEffectConfig? DiyConfig { get; set; }

        public override string ToString() => Name;
    }
}
