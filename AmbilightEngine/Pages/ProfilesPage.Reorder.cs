using System;
using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Controls;
using AmbilightEngine.Core.Models;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace AmbilightEngine.Pages
{
    // Część klasy ProfilesPage odpowiedzialna za układ listy profili: zmianę kolejności
    // przeciąganiem oraz zmianę szerokości karty profilu (1 lub 2 kolumny siatki).
    //
    // Przeciąganie: karta podąża za wskaźnikiem (RenderTransform), karta pod wskaźnikiem jest
    // podświetlona, a kolejność w kolekcji zmienia się dopiero po puszczeniu przycisku - zmiana
    // kolekcji w trakcie gestu odtworzyłaby kontenery listy i przerwała przechwycenie wskaźnika.
    // Nowa kolejność jest zapisywana razem z resztą zmian przyciskiem "Zapisz zmiany".
    //
    // Szerokość: zapisywana od razu w ustawieniach układu (AmbilightSettings.CardLayout) pod
    // kluczem listy i identyfikatorem profilu, więc przeżywa restart i przenoszenie karty.
    public sealed partial class ProfilesPage
    {
        private const double ProfileDragThreshold = 6.0;
        private const double ProfileDropTargetOpacity = 0.65;
        private const string ProfileListLayoutKey = "ProfilesList";
        private const int MaxProfileColumnSpan = 2;

        private AppProfile? draggedProfile;
        private FrameworkElement? draggedContainer;
        private FrameworkElement? dropTargetContainer;
        private Point profileDragStart;
        private bool profileDragThresholdExceeded;

        // --- Szerokość karty profilu ---

        // Po utworzeniu (lub odtworzeniu po przeniesieniu) karty ustawiamy jej zapisaną szerokość.
        private void ProfileCard_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement card
                || card.DataContext is not AppProfile profile
                || ProfilesList.ContainerFromItem(profile) is not FrameworkElement container)
            {
                return;
            }

            CardGridPanel.SetColumnSpan(container, GetSavedProfileColumnSpan(profile));
        }

        // Przełącza szerokość karty między 1 a 2 kolumnami i zapisuje wybór.
        private void ProfileWidthButton_Click(object sender, RoutedEventArgs e)
        {
            if (mainWindow is null
                || sender is not FrameworkElement button
                || button.DataContext is not AppProfile profile
                || ProfilesList.ContainerFromItem(profile) is not FrameworkElement container)
            {
                return;
            }

            int currentSpan = CardGridPanel.GetColumnSpan(container);
            int nextSpan = currentSpan >= MaxProfileColumnSpan ? 1 : MaxProfileColumnSpan;

            CardGridPanel.SetColumnSpan(container, nextSpan);
            SaveProfileColumnSpan(profile, nextSpan);
        }

        private int GetSavedProfileColumnSpan(AppProfile profile)
        {
            if (mainWindow is null || string.IsNullOrEmpty(profile.ProfileId))
            {
                return 1;
            }

            if (mainWindow.Settings.CardLayout.PageCardSizes.TryGetValue(ProfileListLayoutKey, out Dictionary<string, string>? sizes)
                && sizes.TryGetValue(profile.ProfileId, out string? sizeText))
            {
                string[] parts = sizeText.Split('x');

                if (parts.Length == 2 && int.TryParse(parts[0], out int span))
                {
                    return Math.Clamp(span, 1, MaxProfileColumnSpan);
                }
            }

            return 1;
        }

        private void SaveProfileColumnSpan(AppProfile profile, int span)
        {
            if (mainWindow is null || string.IsNullOrEmpty(profile.ProfileId))
            {
                return;
            }

            var layout = mainWindow.Settings.CardLayout;

            if (!layout.PageCardSizes.TryGetValue(ProfileListLayoutKey, out Dictionary<string, string>? sizes))
            {
                sizes = new Dictionary<string, string>();
                layout.PageCardSizes[ProfileListLayoutKey] = sizes;
            }

            // Domyślną szerokość (1 kolumna) pomijamy w zapisie, tak jak w pozostałych kartach.
            if (span <= 1)
            {
                sizes.Remove(profile.ProfileId);
            }
            else
            {
                sizes[profile.ProfileId] = $"{span}x0";
            }

            mainWindow.SettingsService.Save(mainWindow.Settings);
        }

        // --- Przeciąganie profili ---

        private void ProfileDragHandle_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (draggedProfile is not null
                || sender is not FrameworkElement handle
                || handle.DataContext is not AppProfile profile)
            {
                return;
            }

            // Reagujemy wyłącznie na lewy przycisk myszy (PointerPoint w WinUI 3 jest w Microsoft.UI.Input).
            PointerPoint point = e.GetCurrentPoint(handle);

            if (!point.Properties.IsLeftButtonPressed)
            {
                return;
            }

            if (ProfilesList.ContainerFromItem(profile) is not FrameworkElement container)
            {
                return;
            }

            if (!handle.CapturePointer(e.Pointer))
            {
                return;
            }

            draggedProfile = profile;
            draggedContainer = container;
            dropTargetContainer = null;
            profileDragStart = e.GetCurrentPoint(ProfilesList).Position;
            profileDragThresholdExceeded = false;

            e.Handled = true;
        }

        private void ProfileDragHandle_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (draggedProfile is null || draggedContainer is null)
            {
                return;
            }

            Point position = e.GetCurrentPoint(ProfilesList).Position;
            double deltaX = position.X - profileDragStart.X;
            double deltaY = position.Y - profileDragStart.Y;

            if (!profileDragThresholdExceeded)
            {
                if (Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY)) < ProfileDragThreshold)
                {
                    return;
                }

                profileDragThresholdExceeded = true;

                // Podniesienie karty nad sąsiadów i lekka przezroczystość - sygnał, że gest ruszył.
                Canvas.SetZIndex(draggedContainer, 100);
                draggedContainer.Opacity = 0.9;
                draggedContainer.RenderTransform = new TranslateTransform();
            }

            if (draggedContainer.RenderTransform is TranslateTransform transform)
            {
                transform.X = deltaX;
                transform.Y = deltaY;
            }

            UpdateProfileDropTarget(position);

            e.Handled = true;
        }

        private void ProfileDragHandle_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (draggedProfile is null)
            {
                return;
            }

            AppProfile moved = draggedProfile;
            FrameworkElement? target = dropTargetContainer;
            bool wasDragged = profileDragThresholdExceeded;

            // Stan czyścimy przed zwolnieniem capture - zwolnienie wywołuje PointerCaptureLost,
            // które nie może drugi raz kończyć tego samego gestu.
            ResetProfileDragVisuals();

            if (sender is UIElement handle)
            {
                handle.ReleasePointerCapture(e.Pointer);
            }

            if (wasDragged && target is not null && target.DataContext is AppProfile targetProfile
                && !ReferenceEquals(targetProfile, moved))
            {
                MoveProfile(moved, targetProfile);
            }

            e.Handled = true;
        }

        private void ProfileDragHandle_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            if (draggedProfile is null)
            {
                return;
            }

            ResetProfileDragVisuals();
        }

        // Szuka karty profilu, nad którą jest wskaźnik, i podświetla ją jako cel upuszczenia.
        private void UpdateProfileDropTarget(Point positionInList)
        {
            FrameworkElement? newTarget = null;

            foreach (AppProfile profile in profiles)
            {
                if (ReferenceEquals(profile, draggedProfile)
                    || ProfilesList.ContainerFromItem(profile) is not FrameworkElement container)
                {
                    continue;
                }

                GeneralTransform transform = container.TransformToVisual(ProfilesList);
                Rect bounds = transform.TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));

                if (bounds.Contains(positionInList))
                {
                    newTarget = container;
                    break;
                }
            }

            if (ReferenceEquals(newTarget, dropTargetContainer))
            {
                return;
            }

            if (dropTargetContainer is not null)
            {
                dropTargetContainer.Opacity = 1.0;
            }

            dropTargetContainer = newTarget;

            if (dropTargetContainer is not null)
            {
                dropTargetContainer.Opacity = ProfileDropTargetOpacity;
            }
        }

        private void ResetProfileDragVisuals()
        {
            if (draggedContainer is not null)
            {
                draggedContainer.Opacity = 1.0;
                draggedContainer.RenderTransform = null;
                Canvas.SetZIndex(draggedContainer, 0);
            }

            if (dropTargetContainer is not null)
            {
                dropTargetContainer.Opacity = 1.0;
            }

            draggedProfile = null;
            draggedContainer = null;
            dropTargetContainer = null;
            profileDragThresholdExceeded = false;
        }

        // Przenosi profil na pozycję profilu docelowego (wstawia go w jego miejsce).
        private void MoveProfile(AppProfile moved, AppProfile target)
        {
            int fromIndex = profiles.IndexOf(moved);
            int toIndex = profiles.IndexOf(target);

            if (fromIndex < 0 || toIndex < 0 || fromIndex == toIndex)
            {
                return;
            }

            profiles.Move(fromIndex, toIndex);
            RefreshHotkeyLabels();

            SaveStatusText.Text = "Zmieniono kolejność profili. Kliknij „Zapisz zmiany”, aby ją zachować.";
        }
    }
}
