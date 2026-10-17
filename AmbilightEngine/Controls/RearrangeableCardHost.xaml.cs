using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace AmbilightEngine.Controls
{
    // Wielokrotnego użytku kontener kart z obsługą przenoszenia (drag&drop) i zmiany rozmiaru
    // w trybie edycji. Karty są rejestrowane przez stronę-właściciela jako już zbudowane elementy
    // Border ze stylem CardStyle - kontener zarządza TYLKO ich rozmieszczeniem w siatce
    // (CardGridPanel) oraz nakładką z uchwytami.
    //
    // Każda karta jest opakowywana: Border -> Grid -> [oryginalna zawartość, uchwyt przeciągania,
    // uchwyt zmiany rozmiaru]. Oryginalna zawartość zostaje tym samym obiektem, więc wszystkie
    // referencje x:Name kontrolek WEWNĄTRZ kart (np. StatusText, ToggleButton na Dashboardzie)
    // pozostają w pełni działające. Dopiero karta o STAŁEJ wysokości dostaje ScrollViewer wokół
    // zawartości (żeby przewijać zamiast obcinać) - karty o wysokości automatycznej nie mają
    // dodatkowej warstwy, więc zachowują się dokładnie jak przed wprowadzeniem rozmiarów.
    public sealed partial class RearrangeableCardHost : UserControl
    {
        // Margines martwej strefy (px) - jeśli gest nie przekroczył tej odległości od punktu
        // startowego, traktujemy go jako kliknięcie, nie przesunięcie.
        private const double DragThreshold = 6.0;

        // Znacznik kolumn ze starszego formatu zapisu ("A","C","|","B","D") - wczytywany
        // wyłącznie dla zgodności wstecznej, nowy zapis jest zwykłą listą w kolejności układu.
        private const string LegacyColumnSeparatorToken = "|";
        // Szerokość (px) zarezerwowana po prawej stronie karty o stałej wysokości na pasek przewijania.
        private const double ScrollBarReservedWidth = 16.0;
        private const int NeighborAnimationMs = 220;
        private const int SnapBackAnimationMs = 160;

        // Animacja przesuwania sąsiednich kart (Composition) jest wyłączona domyślnie, dopóki
        // nie potwierdzimy testami, że nie wpływa na obsługę myszy. Zmień na true, aby włączyć.
        private static readonly bool NeighborAnimationsEnabled = false;

        private enum GestureMode
        {
            None,
            Move,
            Resize
        }

        private sealed class CardEntry
        {
            public required string CardId { get; init; }

            public required Border CardBorder { get; init; }

            public required Grid Root { get; init; }

            public required ScrollViewer ScrollHost { get; init; }

            public required Border DragHandle { get; init; }

            public required Border ResizeGrip { get; init; }

            public UIElement? Content { get; init; }

            // Czy zawartość jest aktualnie opakowana w ScrollViewer (karta o stałej wysokości).
            public bool IsScrolling { get; set; }

            // Liczba zajmowanych kolumn (1..3) i wysokość w jednostkach siatki (0 = automatyczna).
            public int ColumnSpan { get; set; } = 1;

            public int HeightUnits { get; set; }
        }

        private readonly Dictionary<string, CardEntry> registeredCards = new();
        private readonly List<string> registrationOrder = new();
        private readonly List<CardEntry> pendingCards = new();
        private readonly List<CardEntry> orderedCards = new();

        private bool isEditModeActive;
        private bool animationsEnabled;

        private GestureMode gestureMode = GestureMode.None;
        private CardEntry? activeEntry;
        private Point gestureStartPosition;
        private Point grabOffset;
        private bool gestureThresholdExceeded;
        private bool layoutChangedDuringGesture;

        // Wywoływane po KAŻDEJ zmianie układu (przestawienie, zmiana rozmiaru, reset) - strona-
        // właściciel zapisuje kolejność kart oraz mapę rozmiarów (CardId -> "kolumnyxwysokość")
        // do AmbilightSettings.CardLayout i wywołuje SettingsService.Save.
        public event Action<IReadOnlyList<string>, IReadOnlyDictionary<string, string>>? LayoutChanged;

        public RearrangeableCardHost()
        {
            InitializeComponent();

            // Diagnostyka (tymczasowa): loguje każde naciśnięcie wskaźnika, które dotrze do
            // kontrolki, razem z elementem, który je odebrał. handledEventsToo = true, żeby
            // widzieć także zdarzenia obsłużone wcześniej (np. przez przycisk).
            AddHandler(
                UIElement.PointerPressedEvent,
                new PointerEventHandler(OnHostPointerPressedForDiagnostics),
                true);
        }

        private void OnHostPointerPressedForDiagnostics(object sender, PointerRoutedEventArgs args)
        {
            string sourceType = args.OriginalSource?.GetType().Name ?? "null";
            string sourceName = (args.OriginalSource as FrameworkElement)?.Name ?? string.Empty;
            Point position = args.GetCurrentPoint(CardsPanel).Position;

            Debug.WriteLine(
                $"[DIAG] RearrangeableCardHost PointerPressed: źródło={sourceType} '{sourceName}', " +
                $"pozycja w panelu=({position.X:F0}, {position.Y:F0}), " +
                $"panel={CardsPanel.ActualWidth:F0}x{CardsPanel.ActualHeight:F0}, kolumny={CardsPanel.ColumnCount}.");
        }

        // Rejestruje kartę w kontenerze. Musi być wywołane dla WSZYSTKICH kart PRZED wywołaniem
        // ApplyInitialLayout - kolejność rejestracji jest używana jako układ domyślny.
        public void RegisterCard(string cardId, Border cardBorder)
        {
            if (string.IsNullOrWhiteSpace(cardId))
            {
                throw new ArgumentException("cardId nie może być pusty.", nameof(cardId));
            }

            ArgumentNullException.ThrowIfNull(cardBorder);

            if (registeredCards.TryGetValue(cardId, out CardEntry? existing)
                && ReferenceEquals(existing.CardBorder, cardBorder))
            {
                if (!pendingCards.Contains(existing))
                {
                    pendingCards.Add(existing);
                }

                return;
            }

            // Karta pochodzi z niewidocznego kontenera-źródła zdefiniowanego w XAML strony
            // i wciąż ma tam rodzica - odpinamy ją, zanim trafi do siatki.
            if (cardBorder.Parent is Panel currentParent)
            {
                currentParent.Children.Remove(cardBorder);
            }

            UIElement? originalContent = cardBorder.Child;
            cardBorder.Child = null;

            // Padding po prawej rezerwuje miejsce na pasek przewijania (w WinUI 3 pasek nakłada się
            // na zawartość), dzięki czemu nie zasłania tekstów, suwaków i przycisków karty.
            var scrollHost = new ScrollViewer
            {
                Padding = new Thickness(0, 0, ScrollBarReservedWidth, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Auto,
                HorizontalScrollMode = ScrollMode.Disabled,
                ZoomMode = ZoomMode.Disabled
            };

            Border dragHandle = CreateDragHandle();
            Border resizeGrip = CreateResizeGrip();

            var root = new Grid();

            if (originalContent is not null)
            {
                root.Children.Add(originalContent);
            }

            root.Children.Add(dragHandle);
            root.Children.Add(resizeGrip);

            cardBorder.Child = root;

            var entry = new CardEntry
            {
                CardId = cardId,
                CardBorder = cardBorder,
                Root = root,
                ScrollHost = scrollHost,
                DragHandle = dragHandle,
                ResizeGrip = resizeGrip,
                Content = originalContent
            };

            AttachGestureHandlers(entry);

            registeredCards[cardId] = entry;

            if (!registrationOrder.Contains(cardId))
            {
                registrationOrder.Add(cardId);
            }

            pendingCards.Add(entry);
        }

        // Rozmieszcza zarejestrowane karty zgodnie z savedOrder (lista CardId w zapisanej
        // kolejności) i savedSizes (CardId -> "kolumnyxwysokość"). Karty spoza savedOrder
        // (nowe, nieznane wcześniej) są dopisywane na koniec w kolejności rejestracji.
        // Starszy zapis ze znacznikiem "|" jest wczytywany przez przeplecenie obu kolumn.
        // Musi być wywołane raz, po zarejestrowaniu wszystkich kart strony.
        public void ApplyInitialLayout(
            IReadOnlyList<string>? savedOrder,
            IReadOnlyDictionary<string, string>? savedSizes = null)
        {
            DisableAllOffsetAnimations();

            List<CardEntry> pool = pendingCards.Count > 0
                ? pendingCards.ToList()
                : orderedCards.ToList();

            var byId = pool.ToDictionary(card => card.CardId, card => card);
            var resolved = new List<CardEntry>();

            foreach (string cardId in ExpandSavedOrder(savedOrder))
            {
                if (byId.Remove(cardId, out CardEntry? found))
                {
                    resolved.Add(found);
                }
            }

            // Karty nieobecne w zapisanej kolejności (nowe od czasu ostatniego zapisu) -
            // dopisywane na koniec w kolejności rejestracji, żeby nigdy nie zniknęły z widoku.
            foreach (CardEntry remaining in pool.Where(card => byId.ContainsKey(card.CardId)))
            {
                resolved.Add(remaining);
            }

            foreach (CardEntry entry in resolved)
            {
                ApplySavedSize(entry, savedSizes);

                if (!CardsPanel.Children.Contains(entry.CardBorder))
                {
                    CardsPanel.Children.Add(entry.CardBorder);
                }
            }

            orderedCards.Clear();
            orderedCards.AddRange(resolved);
            pendingCards.Clear();

            ApplyOrderIndices();
            ApplyAllSizes();
            UpdateEditModeVisuals();
            ScheduleAfterFirstLayout();
        }

        // Zwraca aktualną kolejność CardId w układzie.
        public IReadOnlyList<string> GetCurrentOrder()
        {
            return orderedCards.Select(card => card.CardId).ToList();
        }

        // Zwraca rozmiary kart inne niż domyślny (1 kolumna, wysokość automatyczna).
        public IReadOnlyDictionary<string, string> GetCurrentSizes()
        {
            return orderedCards
                .Where(card => card.ColumnSpan != 1 || card.HeightUnits != 0)
                .ToDictionary(card => card.CardId, card => FormatSize(card.ColumnSpan, card.HeightUnits));
        }

        private static IEnumerable<string> ExpandSavedOrder(IReadOnlyList<string>? savedOrder)
        {
            if (savedOrder is null || savedOrder.Count == 0)
            {
                return Array.Empty<string>();
            }

            int separatorIndex = -1;

            for (int i = 0; i < savedOrder.Count; i++)
            {
                if (savedOrder[i] == LegacyColumnSeparatorToken)
                {
                    separatorIndex = i;
                    break;
                }
            }

            if (separatorIndex < 0)
            {
                return savedOrder.Distinct().ToList();
            }

            List<string> left = savedOrder.Take(separatorIndex).ToList();
            List<string> right = savedOrder
                .Skip(separatorIndex + 1)
                .Where(id => id != LegacyColumnSeparatorToken)
                .ToList();

            var interleaved = new List<string>();

            for (int i = 0; i < Math.Max(left.Count, right.Count); i++)
            {
                if (i < left.Count)
                {
                    interleaved.Add(left[i]);
                }

                if (i < right.Count)
                {
                    interleaved.Add(right[i]);
                }
            }

            return interleaved.Distinct().ToList();
        }

        private static string FormatSize(int columnSpan, int heightUnits)
        {
            return $"{columnSpan}x{heightUnits}";
        }

        private static bool TryParseSize(string? text, out int columnSpan, out int heightUnits)
        {
            columnSpan = 1;
            heightUnits = 0;

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string[] parts = text.Split('x');

            if (parts.Length != 2
                || !int.TryParse(parts[0], out int parsedSpan)
                || !int.TryParse(parts[1], out int parsedUnits))
            {
                return false;
            }

            columnSpan = Math.Clamp(parsedSpan, 1, 3);
            heightUnits = Math.Clamp(parsedUnits, 0, CardGridPanel.MaxHeightUnits);
            return true;
        }

        private static void ApplySavedSize(CardEntry entry, IReadOnlyDictionary<string, string>? savedSizes)
        {
            entry.ColumnSpan = 1;
            entry.HeightUnits = 0;

            if (savedSizes is not null
                && savedSizes.TryGetValue(entry.CardId, out string? sizeText)
                && TryParseSize(sizeText, out int columnSpan, out int heightUnits))
            {
                entry.ColumnSpan = columnSpan;
                entry.HeightUnits = heightUnits;
            }
        }

        private void ApplyOrderIndices()
        {
            for (int i = 0; i < orderedCards.Count; i++)
            {
                CardGridPanel.SetOrderIndex(orderedCards[i].CardBorder, i);
            }
        }

        // Przełącza zawartość karty między trybem "bez przewijania" (wysokość automatyczna)
        // a trybem z ScrollViewer (wysokość stała).
        private static void UpdateScrollHost(CardEntry entry)
        {
            bool needsScrolling = entry.HeightUnits > 0;

            if (needsScrolling == entry.IsScrolling)
            {
                return;
            }

            UIElement? content = entry.Content;

            if (needsScrolling)
            {
                if (content is not null)
                {
                    entry.Root.Children.Remove(content);
                }

                entry.ScrollHost.Content = content;
                entry.Root.Children.Insert(0, entry.ScrollHost);
            }
            else
            {
                entry.Root.Children.Remove(entry.ScrollHost);
                entry.ScrollHost.Content = null;

                if (content is not null)
                {
                    entry.Root.Children.Insert(0, content);
                }
            }

            entry.IsScrolling = needsScrolling;
        }

        private static void ApplyEntrySize(CardEntry entry)
        {
            UpdateScrollHost(entry);

            CardGridPanel.SetColumnSpan(entry.CardBorder, entry.ColumnSpan);
            CardGridPanel.SetHeightUnits(entry.CardBorder, entry.HeightUnits);
        }

        private void ApplyAllSizes()
        {
            foreach (CardEntry entry in orderedCards)
            {
                ApplyEntrySize(entry);
            }
        }

        private void RaiseLayoutChanged()
        {
            LayoutChanged?.Invoke(GetCurrentOrder(), GetCurrentSizes());
        }

        // --- Tryb edycji ---

        private void ToggleEditModeButton_Click(object sender, RoutedEventArgs e)
        {
            isEditModeActive = !isEditModeActive;
            UpdateEditModeVisuals();
        }

        private void ResetLayoutButton_Click(object sender, RoutedEventArgs e)
        {
            orderedCards.Sort((left, right) =>
                registrationOrder.IndexOf(left.CardId).CompareTo(registrationOrder.IndexOf(right.CardId)));

            foreach (CardEntry entry in orderedCards)
            {
                entry.ColumnSpan = 1;
                entry.HeightUnits = 0;
            }

            ApplyOrderIndices();
            ApplyAllSizes();
            RaiseLayoutChanged();
        }

        private void UpdateEditModeVisuals()
        {
            ToggleEditModeButton.Content = isEditModeActive ? "Zakończ edycję" : "🔧 Dostosuj układ";
            EditModeHintText.Visibility = isEditModeActive ? Visibility.Visible : Visibility.Collapsed;
            ResetLayoutButton.Visibility = isEditModeActive ? Visibility.Visible : Visibility.Collapsed;

            Visibility handleVisibility = isEditModeActive ? Visibility.Visible : Visibility.Collapsed;

            foreach (CardEntry entry in registeredCards.Values)
            {
                entry.DragHandle.Visibility = handleVisibility;
                entry.ResizeGrip.Visibility = handleVisibility;
            }
        }

        // --- Tworzenie uchwytów ---

        private Border CreateDragHandle()
        {
            var icon = new TextBlock
            {
                Text = "\u283F",
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["M3OnSecondaryContainerBrush"]
            };

            return new Border
            {
                Style = (Style)Resources["DragHandleBorderStyle"],
                Child = icon,
                Visibility = Visibility.Collapsed
            };
        }

        private Border CreateResizeGrip()
        {
            var icon = new TextBlock
            {
                Text = "\u25E2",
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["M3OnSecondaryContainerBrush"]
            };

            return new Border
            {
                Style = (Style)Resources["ResizeGripBorderStyle"],
                Child = icon,
                Visibility = Visibility.Collapsed
            };
        }

        private void AttachGestureHandlers(CardEntry entry)
        {
            entry.DragHandle.PointerPressed += (s, e) => OnGesturePressed(entry, GestureMode.Move, entry.DragHandle, e);
            entry.DragHandle.PointerMoved += (s, e) => OnGestureMoved(entry, e);
            entry.DragHandle.PointerReleased += (s, e) => OnGestureReleased(entry, entry.DragHandle, e);
            entry.DragHandle.PointerCaptureLost += (s, e) => OnGestureCancelled(entry);

            entry.ResizeGrip.PointerPressed += (s, e) => OnGesturePressed(entry, GestureMode.Resize, entry.ResizeGrip, e);
            entry.ResizeGrip.PointerMoved += (s, e) => OnGestureMoved(entry, e);
            entry.ResizeGrip.PointerReleased += (s, e) => OnGestureReleased(entry, entry.ResizeGrip, e);
            entry.ResizeGrip.PointerCaptureLost += (s, e) => OnGestureCancelled(entry);

            // Dwuklik w uchwyt zmiany rozmiaru przywraca automatyczną wysokość karty.
            entry.ResizeGrip.DoubleTapped += (s, e) =>
            {
                if (!isEditModeActive)
                {
                    return;
                }

                entry.HeightUnits = 0;
                ApplyEntrySize(entry);
                RaiseLayoutChanged();
                e.Handled = true;
            };
        }

        // --- Obsługa gestów (przenoszenie i zmiana rozmiaru) ---

        private void OnGesturePressed(CardEntry entry, GestureMode mode, Border source, PointerRoutedEventArgs args)
        {
            if (!isEditModeActive || activeEntry is not null)
            {
                return;
            }

            // Filtrowanie przycisku myszy: reagujemy WYŁĄCZNIE na lewy przycisk.
            // PointerPoint w WinUI 3 (nie UWP) żyje w Microsoft.UI.Input.
            PointerPoint point = args.GetCurrentPoint(source);

            if (!point.Properties.IsLeftButtonPressed)
            {
                return;
            }

            if (!CardsPanel.TryGetPlacement(entry.CardBorder, out Rect placement))
            {
                return;
            }

            gestureStartPosition = args.GetCurrentPoint(CardsPanel).Position;
            grabOffset = new Point(
                gestureStartPosition.X - placement.X,
                gestureStartPosition.Y - placement.Y);

            activeEntry = entry;
            gestureMode = mode;
            gestureThresholdExceeded = false;
            layoutChangedDuringGesture = false;

            if (!source.CapturePointer(args.Pointer))
            {
                // Capture się nie powiodło (np. wskaźnik przechwycony przez inny element) -
                // wychodzimy z gestu, żeby nie zostać w niekonsystentnym stanie.
                activeEntry = null;
                gestureMode = GestureMode.None;
                return;
            }

            args.Handled = true;
        }

        private void OnGestureMoved(CardEntry entry, PointerRoutedEventArgs args)
        {
            if (activeEntry != entry)
            {
                return;
            }

            Point position = args.GetCurrentPoint(CardsPanel).Position;

            if (!gestureThresholdExceeded)
            {
                double deltaX = position.X - gestureStartPosition.X;
                double deltaY = position.Y - gestureStartPosition.Y;

                if (Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY)) < DragThreshold)
                {
                    return;
                }

                gestureThresholdExceeded = true;

                if (gestureMode == GestureMode.Move)
                {
                    BeginMoveVisuals(entry);
                }
            }

            if (gestureMode == GestureMode.Move)
            {
                UpdateMove(entry, position);
            }
            else if (gestureMode == GestureMode.Resize)
            {
                UpdateResize(entry, position);
            }

            args.Handled = true;
        }

        private void OnGestureReleased(CardEntry entry, Border source, PointerRoutedEventArgs args)
        {
            if (activeEntry != entry)
            {
                return;
            }

            GestureMode finishedMode = gestureMode;
            bool moved = gestureThresholdExceeded;
            bool changed = layoutChangedDuringGesture;

            // Stan czyścimy PRZED zwolnieniem capture - zwolnienie wywołuje PointerCaptureLost,
            // które nie może drugi raz kończyć tego samego gestu.
            activeEntry = null;
            gestureMode = GestureMode.None;
            gestureThresholdExceeded = false;
            layoutChangedDuringGesture = false;

            source.ReleasePointerCapture(args.Pointer);

            if (finishedMode == GestureMode.Move && moved)
            {
                EndMoveVisuals(entry);
            }

            if (changed)
            {
                RaiseLayoutChanged();
            }

            args.Handled = true;
        }

        private void OnGestureCancelled(CardEntry entry)
        {
            if (activeEntry != entry)
            {
                return;
            }

            GestureMode finishedMode = gestureMode;
            bool moved = gestureThresholdExceeded;
            bool changed = layoutChangedDuringGesture;

            activeEntry = null;
            gestureMode = GestureMode.None;
            gestureThresholdExceeded = false;
            layoutChangedDuringGesture = false;

            if (finishedMode == GestureMode.Move && moved)
            {
                EndMoveVisuals(entry);
            }

            if (changed)
            {
                RaiseLayoutChanged();
            }
        }

        private void BeginMoveVisuals(CardEntry entry)
        {
            Border border = entry.CardBorder;

            DisableOffsetAnimation(border);

            // Podnosimy kartę nad sąsiadów i lekko przezroczystość - wyraźny sygnał, że gest ruszył.
            Canvas.SetZIndex(border, 100);
            border.Opacity = 0.9;
            border.RenderTransform = new TranslateTransform();
        }

        private void UpdateMove(CardEntry entry, Point position)
        {
            // 1. Jeśli wskaźnik jest nad inną kartą, przeciągana karta zajmuje jej miejsce w
            //    kolejności. Elementy NIE są usuwane z drzewa (zmieniamy tylko OrderIndex),
            //    więc przechwycenie wskaźnika nie jest przerywane.
            CardEntry? target = FindCardAt(position, entry);

            if (target is not null)
            {
                int fromIndex = orderedCards.IndexOf(entry);
                int toIndex = orderedCards.IndexOf(target);

                if (fromIndex >= 0 && toIndex >= 0 && fromIndex != toIndex)
                {
                    orderedCards.RemoveAt(fromIndex);
                    orderedCards.Insert(toIndex, entry);

                    ApplyOrderIndices();
                    CardsPanel.UpdateLayout();

                    layoutChangedDuringGesture = true;
                }
            }

            // 2. Karta podąża za wskaźnikiem: przesunięcie = pożądana pozycja - pozycja w układzie.
            if (entry.CardBorder.RenderTransform is TranslateTransform transform
                && CardsPanel.TryGetPlacement(entry.CardBorder, out Rect placement))
            {
                transform.X = position.X - grabOffset.X - placement.X;
                transform.Y = position.Y - grabOffset.Y - placement.Y;
            }
        }

        private CardEntry? FindCardAt(Point position, CardEntry excluded)
        {
            foreach (CardEntry candidate in orderedCards)
            {
                if (candidate == excluded)
                {
                    continue;
                }

                if (CardsPanel.TryGetPlacement(candidate.CardBorder, out Rect placement)
                    && placement.Contains(position))
                {
                    return candidate;
                }
            }

            return null;
        }

        private void UpdateResize(CardEntry entry, Point position)
        {
            if (!CardsPanel.TryGetPlacement(entry.CardBorder, out Rect placement))
            {
                return;
            }

            double spacing = CardsPanel.Spacing;
            double columnWidth = CardsPanel.ColumnWidth;

            double desiredWidth = position.X - placement.X;
            double desiredHeight = position.Y - placement.Y;

            int columnSpan = Math.Clamp(
                (int)Math.Round((desiredWidth + spacing) / (columnWidth + spacing)),
                1,
                CardsPanel.ColumnCount);

            int heightUnits = Math.Clamp(
                (int)Math.Round((desiredHeight + spacing) / (CardGridPanel.RowUnitHeight + spacing)),
                1,
                CardGridPanel.MaxHeightUnits);

            if (columnSpan == entry.ColumnSpan && heightUnits == entry.HeightUnits)
            {
                return;
            }

            entry.ColumnSpan = columnSpan;
            entry.HeightUnits = heightUnits;

            ApplyEntrySize(entry);
            CardsPanel.UpdateLayout();

            layoutChangedDuringGesture = true;
        }

        private void EndMoveVisuals(CardEntry entry)
        {
            Border border = entry.CardBorder;

            border.Opacity = 1.0;
            Canvas.SetZIndex(border, 0);

            // Płynne "zatrzaśnięcie" karty w jej nowym miejscu zamiast skoku.
            if (border.RenderTransform is TranslateTransform transform)
            {
                var storyboard = new Storyboard();
                storyboard.Children.Add(CreateSnapBackAnimation(transform, "X"));
                storyboard.Children.Add(CreateSnapBackAnimation(transform, "Y"));
                storyboard.Completed += (s, e) => border.RenderTransform = null;
                storyboard.Begin();
            }

            if (animationsEnabled)
            {
                EnableOffsetAnimation(border);
            }
        }

        private static DoubleAnimation CreateSnapBackAnimation(TranslateTransform transform, string axis)
        {
            var animation = new DoubleAnimation
            {
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(SnapBackAnimationMs)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true
            };

            Storyboard.SetTarget(animation, transform);
            Storyboard.SetTargetProperty(animation, axis);

            return animation;
        }

        // --- Po pierwszym ułożeniu: diagnostyka położenia i (opcjonalnie) animacje ---

        // Animacje włączamy dopiero po pierwszym ułożeniu kart - inaczej przy starcie strony
        // karty "przylatywałyby" z lewego górnego rogu. Dodatkowo logujemy położenie kart.
        private void ScheduleAfterFirstLayout()
        {
            void OnLayoutUpdated(object? sender, object args)
            {
                CardsPanel.LayoutUpdated -= OnLayoutUpdated;

                foreach (CardEntry entry in orderedCards)
                {
                    if (CardsPanel.TryGetPlacement(entry.CardBorder, out Rect placement))
                    {
                        Debug.WriteLine(
                            $"[DIAG] Karta {entry.CardId}: x={placement.X:F0}, y={placement.Y:F0}, " +
                            $"{placement.Width:F0}x{placement.Height:F0}, rozmiar={FormatSize(entry.ColumnSpan, entry.HeightUnits)}.");
                    }
                }

                if (!NeighborAnimationsEnabled)
                {
                    return;
                }

                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    animationsEnabled = true;

                    foreach (CardEntry entry in orderedCards)
                    {
                        EnableOffsetAnimation(entry.CardBorder);
                    }
                });
            }

            CardsPanel.LayoutUpdated += OnLayoutUpdated;
            CardsPanel.InvalidateMeasure();
        }

        private void DisableAllOffsetAnimations()
        {
            animationsEnabled = false;

            if (!NeighborAnimationsEnabled)
            {
                return;
            }

            foreach (CardEntry entry in registeredCards.Values)
            {
                DisableOffsetAnimation(entry.CardBorder);
            }
        }

        private static void EnableOffsetAnimation(UIElement element)
        {
            Visual visual = ElementCompositionPreview.GetElementVisual(element);
            Compositor compositor = visual.Compositor;

            Vector3KeyFrameAnimation offsetAnimation = compositor.CreateVector3KeyFrameAnimation();
            offsetAnimation.Target = "Offset";
            offsetAnimation.InsertExpressionKeyFrame(1.0f, "this.FinalValue");
            offsetAnimation.Duration = TimeSpan.FromMilliseconds(NeighborAnimationMs);

            ImplicitAnimationCollection implicitAnimations = compositor.CreateImplicitAnimationCollection();
            implicitAnimations["Offset"] = offsetAnimation;

            visual.ImplicitAnimations = implicitAnimations;
        }

        private static void DisableOffsetAnimation(UIElement element)
        {
            if (!NeighborAnimationsEnabled)
            {
                return;
            }

            Visual visual = ElementCompositionPreview.GetElementVisual(element);
            visual.ImplicitAnimations = null;
        }
    }
}