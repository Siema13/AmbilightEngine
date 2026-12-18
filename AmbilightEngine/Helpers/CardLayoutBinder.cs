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
    // strony) i zapisuje każdą zmianę układu.
    public static class CardLayoutBinder
    {
        public static void Attach(
            RearrangeableCardHost host,
            string pageKey,
            MainWindow window,
            params (string Id, Border Card)[] cards)
        {
            var withSpans = cards.Select(c => (c.Id, c.Card, DefaultColumnSpan: 1)).ToArray();
            AttachWithSpans(host, pageKey, window, withSpans);
        }

        public static void AttachWithSpans(
            RearrangeableCardHost host,
            string pageKey,
            MainWindow window,
            params (string Id, Border Card, int DefaultColumnSpan)[] cards)
        {
            // Odstęp między kartami zapewnia siatka, więc domyślny dolny margines stylu karty
            // (CardStyle) zerujemy i ustawiamy Stretch, aby karty w tym samym wierszu miały równą wysokość.
            foreach ((string id, Border card, int defaultSpan) in cards)
            {
                card.Margin = new Thickness(0);
                card.VerticalAlignment = VerticalAlignment.Stretch;
                host.RegisterCard(id, card, defaultSpan);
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
