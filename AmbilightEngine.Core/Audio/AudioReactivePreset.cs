namespace AmbilightEngine.Core.Audio
{
    // Zapisany przez użytkownika zestaw ustawień Audio Reactive (efekt + pełna konfiguracja),
    // wywoływany z listy presetów na Dashboardzie. POCO, serializowane razem z ustawieniami.
    public sealed class AudioReactivePreset
    {
        public string Name { get; set; } = string.Empty;

        public AudioReactiveMode Mode { get; set; } = AudioReactiveMode.VuMeter;

        public AudioReactiveSettings Settings { get; set; } = new();
    }
}
