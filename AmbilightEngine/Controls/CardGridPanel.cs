using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AmbilightEngine.Controls
{
    // Panel układający karty w siatce typu "masonry" z obsługą rozmiarów jak w widgetach:
    // - liczba kolumn zależy od szerokości (wąskie okno: 1, średnie: 2, szerokie: 3),
    // - karta może zajmować kilka kolumn (ColumnSpan) i mieć stałą wysokość wyrażoną
    //   w jednostkach (HeightUnits; 0 = wysokość dopasowana do zawartości),
    // - kolejność układu wynika z OrderIndex, a nie z pozycji w Children - dzięki temu
    //   przestawianie kart w trakcie przeciągania nie usuwa elementów z drzewa wizualnego
    //   (usunięcie przerwałoby przechwycenie wskaźnika myszy).
    //
    // Algorytm: karty są układane po kolei; każda trafia w miejsce (kolumnę lub zestaw sąsiednich
    // kolumn), gdzie dotychczasowa zawartość kończy się najwyżej. Remis wygrywa lewa kolumna.
    public sealed class CardGridPanel : Panel
    {
        public const double RowUnitHeight = 80.0;
        public const int MaxHeightUnits = 40;

        private const double SingleColumnMaxWidth = 760.0;
        private const double TwoColumnMaxWidth = 1340.0;
        private const double FallbackWidth = 800.0;

        public static readonly DependencyProperty ColumnSpanProperty =
            DependencyProperty.RegisterAttached(
                "ColumnSpan",
                typeof(int),
                typeof(CardGridPanel),
                new PropertyMetadata(1, OnChildLayoutPropertyChanged));

        public static readonly DependencyProperty HeightUnitsProperty =
            DependencyProperty.RegisterAttached(
                "HeightUnits",
                typeof(int),
                typeof(CardGridPanel),
                new PropertyMetadata(0, OnChildLayoutPropertyChanged));

        public static readonly DependencyProperty OrderIndexProperty =
            DependencyProperty.RegisterAttached(
                "OrderIndex",
                typeof(int),
                typeof(CardGridPanel),
                new PropertyMetadata(0, OnChildLayoutPropertyChanged));

        public static int GetColumnSpan(DependencyObject element) => (int)element.GetValue(ColumnSpanProperty);

        public static void SetColumnSpan(DependencyObject element, int value) => element.SetValue(ColumnSpanProperty, value);

        public static int GetHeightUnits(DependencyObject element) => (int)element.GetValue(HeightUnitsProperty);

        public static void SetHeightUnits(DependencyObject element, int value) => element.SetValue(HeightUnitsProperty, value);

        public static int GetOrderIndex(DependencyObject element) => (int)element.GetValue(OrderIndexProperty);

        public static void SetOrderIndex(DependencyObject element, int value) => element.SetValue(OrderIndexProperty, value);

        private static void OnChildLayoutPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            if (sender is FrameworkElement element && element.Parent is CardGridPanel panel)
            {
                panel.InvalidateMeasure();
            }
        }

        private readonly Dictionary<UIElement, Rect> placements = new();
        private double spacing = 24.0;

        // Odstęp między kartami (w poziomie i w pionie).
        public double Spacing
        {
            get => spacing;
            set
            {
                spacing = value < 0 ? 0 : value;
                InvalidateMeasure();
            }
        }

        // Aktualna liczba kolumn - wyliczana z szerokości podczas pomiaru.
        public int ColumnCount { get; private set; } = 2;

        // Aktualna szerokość pojedynczej kolumny w pikselach.
        public double ColumnWidth { get; private set; }

        // Zwraca położenie karty (we współrzędnych panelu) wyliczone w ostatnim pomiarze.
        public bool TryGetPlacement(UIElement child, out Rect placement)
        {
            return placements.TryGetValue(child, out placement);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            placements.Clear();

            double width = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
                ? FallbackWidth
                : availableSize.Width;

            int columns = width < SingleColumnMaxWidth ? 1 : (width < TwoColumnMaxWidth ? 2 : 3);
            double columnWidth = (width - ((columns - 1) * spacing)) / columns;

            ColumnCount = columns;
            ColumnWidth = columnWidth;

            var columnBottoms = new double[columns];
            bool anyChild = false;

            List<UIElement> orderedChildren = Children
                .Where(child => child.Visibility == Visibility.Visible)
                .OrderBy(child => GetOrderIndex(child))
                .ToList();

            foreach (UIElement child in orderedChildren)
            {
                int span = Math.Clamp(GetColumnSpan(child), 1, columns);
                int units = Math.Clamp(GetHeightUnits(child), 0, MaxHeightUnits);

                double childWidth = (span * columnWidth) + ((span - 1) * spacing);
                double fixedHeight = units > 0
                    ? (units * RowUnitHeight) + ((units - 1) * spacing)
                    : double.PositiveInfinity;

                child.Measure(new Size(childWidth, fixedHeight));

                double childHeight = units > 0 ? fixedHeight : child.DesiredSize.Height;

                int bestColumn = 0;
                double bestTop = double.MaxValue;

                for (int startColumn = 0; startColumn <= columns - span; startColumn++)
                {
                    double top = 0;

                    for (int column = startColumn; column < startColumn + span; column++)
                    {
                        top = Math.Max(top, columnBottoms[column]);
                    }

                    if (top < bestTop - 0.5)
                    {
                        bestTop = top;
                        bestColumn = startColumn;
                    }
                }

                for (int column = bestColumn; column < bestColumn + span; column++)
                {
                    columnBottoms[column] = bestTop + childHeight + spacing;
                }

                placements[child] = new Rect(
                    bestColumn * (columnWidth + spacing),
                    bestTop,
                    childWidth,
                    childHeight);

                anyChild = true;
            }

            double totalHeight = anyChild ? Math.Max(0, columnBottoms.Max() - spacing) : 0;

            return new Size(width, totalHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (UIElement child in Children)
            {
                if (placements.TryGetValue(child, out Rect placement))
                {
                    child.Arrange(placement);
                }
                else
                {
                    child.Arrange(new Rect(0, 0, 0, 0));
                }
            }

            return finalSize;
        }
    }
}
