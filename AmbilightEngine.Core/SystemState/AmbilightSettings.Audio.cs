using System.Collections.Generic;
using AmbilightEngine.Core.Audio;

namespace AmbilightEngine.Core.SystemState
{
    // Rozszerzenie AmbilightSettings (klasa jest partial) o zapisane presety Audio Reactive.
    // Osobny plik, żeby nie powiększać głównego pliku ustawień; System.Text.Json serializuje
    // właściwości ze wszystkich części klasy. Brak pola w starszym settings.json oznacza
    // pustą listę, więc nie jest potrzebna żadna migracja.
    public sealed partial class AmbilightSettings
    {
        public List<AudioReactivePreset> AudioPresets { get; set; } = new();
    }
}
