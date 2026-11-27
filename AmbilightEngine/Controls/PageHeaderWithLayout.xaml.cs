using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AmbilightEngine.Controls
{
    public sealed partial class PageHeaderWithLayout : UserControl
    {
        public static readonly DependencyProperty TitleProperty =
            DependencyProperty.Register(
                nameof(Title),
                typeof(string),
                typeof(PageHeaderWithLayout),
                new PropertyMetadata(string.Empty, OnTitleChanged));

        public static readonly DependencyProperty SubtitleProperty =
            DependencyProperty.Register(
                nameof(Subtitle),
                typeof(string),
                typeof(PageHeaderWithLayout),
                new PropertyMetadata(string.Empty, OnSubtitleChanged));

        public static readonly DependencyProperty CardHostProperty =
            DependencyProperty.Register(
                nameof(CardHost),
                typeof(RearrangeableCardHost),
                typeof(PageHeaderWithLayout),
                new PropertyMetadata(null, OnCardHostChanged));

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string Subtitle
        {
            get => (string)GetValue(SubtitleProperty);
            set => SetValue(SubtitleProperty, value);
        }

        public RearrangeableCardHost? CardHost
        {
            get => (RearrangeableCardHost?)GetValue(CardHostProperty);
            set => SetValue(CardHostProperty, value);
        }

        public PageHeaderWithLayout()
        {
            InitializeComponent();
        }

        private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is PageHeaderWithLayout header)
            {
                header.TitleTextBlock.Text = e.NewValue as string ?? string.Empty;
            }
        }

        private static void OnSubtitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is PageHeaderWithLayout header)
            {
                string text = e.NewValue as string ?? string.Empty;
                header.SubtitleTextBlock.Text = text;
                header.SubtitleTextBlock.Visibility = string.IsNullOrEmpty(text)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        private static void OnCardHostChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is PageHeaderWithLayout header && e.NewValue is RearrangeableCardHost host)
            {
                host.ShowEditBar = false;
                header.SyncEditState(host.IsEditModeActive);
            }
        }

        private void HeaderEditLayoutButton_Click(object sender, RoutedEventArgs e)
        {
            if (CardHost is null)
            {
                return;
            }

            CardHost.ToggleEditMode();
            SyncEditState(CardHost.IsEditModeActive);
        }

        private void HeaderResetLayoutButton_Click(object sender, RoutedEventArgs e)
        {
            CardHost?.ResetLayout();
        }

        private void SyncEditState(bool editing)
        {
            HeaderEditLayoutLabel.Text = editing ? "Gotowe" : "Układ";
            HeaderEditLayoutIcon.Glyph = editing ? "\uE73E" : "\uE70F";
            HeaderResetLayoutButton.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
