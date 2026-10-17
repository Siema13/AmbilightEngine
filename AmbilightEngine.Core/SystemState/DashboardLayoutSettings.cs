using System.Collections.Generic;

namespace AmbilightEngine.Core.SystemState
{
    // Trwały zapis układu kart w kontenerze RearrangeableCardHost. Jeden globalny układ
    // dla całej aplikacji (NIE per-profil) - każda strona z kartami (Dashboard, Profiles,
    // Geometry, Settings...) ma własny wpis w mapach kluczowanych nazwą strony, żeby zmiana
    // układu na jednej stronie nie nadpisywała układu innej.
    //
    // Karty NIEOBECNE na liście kolejności (np. nowo dodana karta po aktualizacji aplikacji,
    // której użytkownik nigdy nie widział w trybie edycji) są dopisywane na koniec przez
    // RearrangeableCardHost przy wczytywaniu.
    public sealed class DashboardLayoutSettings
    {
        // Klucz = PageKey (stała tekstowa identyfikująca stronę, np. "Dashboard", "Profiles").
        // Wartość = lista CardId w kolejności ustawionej przez użytkownika metodą drag&drop.
        public Dictionary<string, List<string>> PageCardOrders { get; set; } = new();

        // Klucz = PageKey. Wartość = mapa CardId -> rozmiar w formacie "{kolumny}x{jednostkiWysokości}",
        // np. "2x3" (dwie kolumny, trzy jednostki wysokości) albo "1x0" (jedna kolumna, wysokość
        // dopasowana do zawartości). Karty o domyślnym rozmiarze nie są zapisywane. Brak mapy
        // w starszym settings.json oznacza domyślne rozmiary wszystkich kart.
        public Dictionary<string, Dictionary<string, string>> PageCardSizes { get; set; } = new();
    }
}
