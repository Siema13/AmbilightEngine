using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Controls;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Helpers
{
    // Łączy RearrangeableCardHost strony z zapisem układu w AmbilightSettings.CardLayout:
    // rejestruje karty, wczytuje zapisaną kolejność i rozmiary dla danej strony (po kluczu
    // strony) i zapisuje każdą zmianę układu. Dzięki temu każda strona potrzebuje tylko jednego
    // wywołania Attach, zamiast powielać kod z Dashboardu.
    public static class CardLayoutBinder
    {
        public static void Attach(
            RearrangeableCardHost host,
            string pageKey,
            MainWindow window,
            params (string Id, Border Card)[] cards)
        {
            // Odstęp między kartami zapewnia siatka, więc domyślny dolny margines stylu karty
            // (CardStyle) zerujemy - inaczej odstęp w pionie byłby większy niż w poziomie.
            foreach ((string id, Border card) in cards)
            {
                card.Margin = new Thickness(0);
                host.RegisterCard(id, card);
            }

            DashboardLayoutSettings layout = window.Settings.CardLayout;

            IReadOnlyList<string>? savedOrder =
                layout.PageCardOrders.TryGetValue(pageKey, out List<string>? order) ? order : null;

            IReadOnlyDictionary<string, string>? savedSizes =
                layout.PageCardSizes.TryGetValue(pageKey, out Dictionary<string, string>? sizes) ? sizes : null;

            host.ApplyInitialLayout(savedOrder, savedSizes);

            host.LayoutChanged += (newOrder, newSizes) =>
            {
                layout.PageCardOrders[pageKey] = newOrder.ToList();
                layout.PageCardSizes[pageKey] = new Dictionary<string, string>(newSizes);
                window.SettingsService.Save(window.Settings);
            };
        }
    }
}
