using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AmbilightEngine.Controls
{
    // Panel układający karty w równej, responsywnej siatce wierszowej:
    // - liczba kolumn zależy od szerokości (wąskie okno: 1, średnie: 2, szerokie: 3), z limitem MaxColumns,
    // - karty w tym samym wierszu mają identyczną wysokość (górne i dolne krawędzie równe co do piksela),
    // - osamotniona karta w wierszu (np. nieparzysta liczba kart) automatycznie rozciąga się na całą szerokość,
    //   dzięki czemu nie powstają puste dziury ani "schodki" między kafelkami,
    // - kolejność układu wynika z OrderIndex, a nie z pozycji w Children (drag&drop nie zrywa capture myszy).
    public sealed class CardGridPanel : Panel
    {
        public const double RowUnitHeight = 80.0;
        public const int MaxHeightUnits = 40;

        private const double SingleColumnMaxWidth = 900.0;
        private const double TwoColumnMaxWidth = 1400.0;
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

        public static readonly DependencyProperty SpacingProperty =
            DependencyProperty.Register(
                nameof(Spacing),
                typeof(double),
                typeof(CardGridPanel),
                new PropertyMetadata(16.0, OnPanelLayoutPropertyChanged));

        public static readonly DependencyProperty MaxColumnsProperty =
            DependencyProperty.Register(
                nameof(MaxColumns),
                typeof(int),
                typeof(CardGridPanel),
                new PropertyMetadata(3, OnPanelLayoutPropertyChanged));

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

        private static void OnPanelLayoutPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            if (sender is CardGridPanel panel)
            {
                panel.InvalidateMeasure();
            }
        }

        private readonly Dictionary<UIElement, Rect> placements = new();

        public double Spacing
        {
            get => (double)GetValue(SpacingProperty);
            set => SetValue(SpacingProperty, value);
        }

        public int MaxColumns
        {
            get => (int)GetValue(MaxColumnsProperty);
            set => SetValue(MaxColumnsProperty, value);
        }

        public int ColumnCount { get; private set; } = 2;
        public double ColumnWidth { get; private set; }

        public bool TryGetPlacement(UIElement child, out Rect placement)
        {
            return placements.TryGetValue(child, out placement);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            placements.Clear();

            double spacing = Math.Max(0, Spacing);
            double width = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
                ? FallbackWidth
                : availableSize.Width;

            int columns = width < SingleColumnMaxWidth ? 1 : (width < TwoColumnMaxWidth ? 2 : 3);
            columns = Math.Min(columns, Math.Clamp(MaxColumns, 1, 3));

            double columnWidth = Math.Max(0, (width - ((columns - 1) * spacing)) / columns);

            ColumnCount = columns;
            ColumnWidth = columnWidth;

            List<UIElement> orderedChildren = Children
                .Where(child => child.Visibility == Visibility.Visible)
                .OrderBy(child => GetOrderIndex(child))
                .ToList();

            if (orderedChildren.Count == 0)
            {
                return new Size(width, 0);
            }

            // 1. Podziel karty na równe wiersze poziome z poszanowaniem ColumnSpan.
            var rows = new List<List<(UIElement Child, int Span)>>();
            var currentRow = new List<(UIElement Child, int Span)>();
            int currentRowSpan = 0;

            foreach (UIElement child in orderedChildren)
            {
                int span = Math.Clamp(GetColumnSpan(child), 1, columns);

                if (currentRow.Count > 0 && currentRowSpan + span > columns)
                {
                    rows.Add(currentRow);
                    currentRow = new List<(UIElement Child, int Span)>();
                    currentRowSpan = 0;
                }

                currentRow.Add((child, span));
                currentRowSpan += span;
            }

            if (currentRow.Count > 0)
            {
                rows.Add(currentRow);
            }

            // 2. Dla każdego wiersza: jeśli karta jest sama, rozciągnij ją na pełną szerokość;
            //    następnie wyrównaj wysokość wszystkich kart w wierszu do najwyższej z nich.
            double y = 0;

            foreach (var row in rows)
            {
                int totalSpan = row.Sum(item => item.Span);

                // Rozciągnij ostatni element, jeśli wiersz nie wypełnia całej szerokości
                // (eliminuje puste dziury po prawej stronie dla pojedynczej karty lub nieparzystej liczby kart).
                int extraSpan = columns - totalSpan;
                var measured = new List<(UIElement Child, int StartCol, int Span, double ChildWidth, double DesiredHeight)>(row.Count);

                int colCursor = 0;
                double rowHeight = 0;

                for (int i = 0; i < row.Count; i++)
                {
                    UIElement child = row[i].Child;
                    int span = row[i].Span;

                    if (extraSpan > 0 && row.Count == 1)
                    {
                        span = columns;
                    }
                    else if (extraSpan > 0 && i == row.Count - 1)
                    {
                        span += extraSpan;
                    }

                    double childWidth = Math.Max(0, (span * columnWidth) + ((span - 1) * spacing));
                    int units = Math.Clamp(GetHeightUnits(child), 0, MaxHeightUnits);
                    double fixedHeight = units > 0
                        ? (units * RowUnitHeight) + ((units - 1) * spacing)
                        : 0;

                    child.Measure(new Size(childWidth, double.PositiveInfinity));
                    double desiredH = units > 0
                        ? Math.Max(fixedHeight, child.DesiredSize.Height)
                        : child.DesiredSize.Height;

                    rowHeight = Math.Max(rowHeight, desiredH);
                    measured.Add((child, colCursor, span, childWidth, desiredH));
                    colCursor += span;
                }

                // Rozciągamy wysokości w wierszu TYLKO wtedy, gdy różnica między najniższą a najwyższą kartą
                // jest niewielka (<= 110 px). Gdy jedna karta jest dużo niższa (np. zwinięta lub 1 dropdown),
                // zostawiamy jej naturalną wysokość — bez ogromnych pustych prostokątów pod spodem.
                double minDesiredH = measured.Count > 0 ? measured.Min(m => m.DesiredHeight) : 0;
                bool equalizeHeights = measured.Count > 1 && (rowHeight - minDesiredH) <= 110.0;

                foreach (var item in measured)
                {
                    double targetHeight = equalizeHeights ? rowHeight : item.DesiredHeight;

                    if (item.Child is FrameworkElement fe)
                    {
                        fe.VerticalAlignment = equalizeHeights ? VerticalAlignment.Stretch : VerticalAlignment.Top;
                    }

                    double x = item.StartCol * (columnWidth + spacing);
                    placements[item.Child] = new Rect(x, y, item.ChildWidth, targetHeight);
                }

                y += rowHeight + spacing;
            }

            double totalHeight = Math.Max(0, y - spacing);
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
