namespace AmbilightEngine.Core.SystemState
{
    // Algorytm wygładzania czasowego kolorów w trybie Video Sync.
    public enum SmoothingAlgorithm
    {
        // Wykładniczy (EMA): szybka reakcja na początku zmiany, zwalnianie przy jej końcu.
        Ema = 0,

        // Liniowy: stała prędkość zmiany jasności i barwy na klatkę.
        Linear = 1
    }

    // Co mają robić diody, gdy cały obraz jest czarny (wszystkie strefy poniżej progu czerni).
    public enum BlackBehavior
    {
        // Pełne wygaszenie diod.
        TurnOff = 0,

        // Delikatna łuna (bias lighting) w wybranym kolorze i jasności.
        Glow = 1
    }

    // Rozszerzenie AmbilightSettings (klasa jest partial) o ustawienia przetwarzania obrazu:
    // wygładzanie i zachowanie przy czerni. Brak pól w starszym settings.json oznacza wartości
    // domyślne (EMA, wygaszenie), więc dotychczasowe zachowanie się nie zmienia.
    public sealed partial class AmbilightSettings
    {
        public SmoothingAlgorithm SmoothingAlgorithm { get; set; } = SmoothingAlgorithm.Ema;

        public BlackBehavior BlackBehavior { get; set; } = BlackBehavior.TurnOff;

        // Kolor łuny przy czerni (domyślnie biały) i jej jasność w procentach (1-30).
        public byte BlackGlowColorR { get; set; } = 255;

        public byte BlackGlowColorG { get; set; } = 255;

        public byte BlackGlowColorB { get; set; } = 255;

        public int BlackGlowBrightnessPercent { get; set; } = 5;
    }
}
