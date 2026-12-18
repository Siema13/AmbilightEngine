using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AmbilightEngine.Pages
{
    public sealed partial class SettingsPage : Page
    {
        private string activeTag = "general";

        public SettingsPage()
        {
            InitializeComponent();
            Loaded += SettingsPage_Loaded;
        }

        private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
        {
            SelectTab(activeTag);
        }

        private void SettingsTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                SelectTab(tag);
            }
        }

        public void SelectTab(string tag)
        {
            // Mapuj stare tagi zakładek na nowy układ
            if (tag == "wled" || tag == "mqtt")
            {
                tag = "integrations";
            }

            activeTag = tag;
            UpdateTabVisuals();

            switch (tag)
            {
                case "general":
                    NavigateTo(typeof(SettingsGeneralPage));
                    break;
                case "image":
                    NavigateTo(typeof(SettingsImagePage));
                    break;
                case "engine":
                    NavigateTo(typeof(SettingsEnginePage));
                    break;
                case "geometry":
                    NavigateTo(typeof(GeometryPage));
                    break;
                case "startup":
                    NavigateTo(typeof(SettingsStartupPage));
                    break;
                case "integrations":
                    NavigateTo(typeof(SettingsWledPage));
                    break;
                case "hotkeys":
                    NavigateTo(typeof(HotkeysSettingsPage));
                    break;
                default:
                    NavigateTo(typeof(SettingsGeneralPage));
                    break;
            }
        }

        private void UpdateTabVisuals()
        {
            var activeBg = (Brush)Application.Current.Resources["M3PrimaryContainerBrush"];
            var activeFg = (Brush)Application.Current.Resources["M3OnPrimaryContainerBrush"];
            var inactiveBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var inactiveFg = (Brush)Application.Current.Resources["M3OnSurfaceVariantBrush"];

            foreach (UIElement child in SettingsTabBar.Children)
            {
                if (child is Button btn && btn.Tag is string tag)
                {
                    bool isActive = string.Equals(tag, activeTag, StringComparison.Ordinal);
                    btn.Background = isActive ? activeBg : inactiveBg;
                    btn.Foreground = isActive ? activeFg : inactiveFg;
                    btn.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }
        }

        private void NavigateTo(Type pageType)
        {
            if (SettingsContentFrame.CurrentSourcePageType != pageType)
            {
                SettingsContentFrame.Navigate(pageType);
            }
        }
    }
}
