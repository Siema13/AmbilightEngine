using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AmbilightEngine.Controls
{
    public sealed class WrapPanel : Panel
    {
        public static readonly DependencyProperty HorizontalSpacingProperty =
            DependencyProperty.Register(
                nameof(HorizontalSpacing),
                typeof(double),
                typeof(WrapPanel),
                new PropertyMetadata(0.0, OnSpacingChanged));

        public static readonly DependencyProperty VerticalSpacingProperty =
            DependencyProperty.Register(
                nameof(VerticalSpacing),
                typeof(double),
                typeof(WrapPanel),
                new PropertyMetadata(0.0, OnSpacingChanged));

        public double HorizontalSpacing
        {
            get => (double)GetValue(HorizontalSpacingProperty);
            set => SetValue(HorizontalSpacingProperty, value);
        }

        public double VerticalSpacing
        {
            get => (double)GetValue(VerticalSpacingProperty);
            set => SetValue(VerticalSpacingProperty, value);
        }

        private static void OnSpacingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WrapPanel panel)
            {
                panel.InvalidateMeasure();
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double maxWidth = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
            double x = 0;
            double y = 0;
            double rowHeight = 0;
            double requiredWidth = 0;

            foreach (UIElement child in Children)
            {
                if (child.Visibility == Visibility.Collapsed)
                {
                    continue;
                }

                child.Measure(new Size(maxWidth, availableSize.Height));
                Size desired = child.DesiredSize;

                double nextX = x > 0 ? x + HorizontalSpacing + desired.Width : desired.Width;
                if (x > 0 && nextX > maxWidth)
                {
                    requiredWidth = Math.Max(requiredWidth, x);
                    y += rowHeight + VerticalSpacing;
                    x = desired.Width;
                    rowHeight = desired.Height;
                }
                else
                {
                    x = nextX;
                    rowHeight = Math.Max(rowHeight, desired.Height);
                }
            }

            requiredWidth = Math.Max(requiredWidth, x);
            double totalHeight = rowHeight > 0 ? y + rowHeight : 0;

            return new Size(
                double.IsInfinity(availableSize.Width) ? requiredWidth : Math.Min(requiredWidth, availableSize.Width),
                totalHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double maxWidth = finalSize.Width;
            double x = 0;
            double y = 0;
            double rowHeight = 0;

            foreach (UIElement child in Children)
            {
                if (child.Visibility == Visibility.Collapsed)
                {
                    continue;
                }

                Size desired = child.DesiredSize;
                double itemX = x > 0 ? x + HorizontalSpacing : 0;

                if (x > 0 && itemX + desired.Width > maxWidth)
                {
                    y += rowHeight + VerticalSpacing;
                    itemX = 0;
                    rowHeight = 0;
                }

                child.Arrange(new Rect(itemX, y, Math.Min(desired.Width, maxWidth), desired.Height));
                x = itemX + desired.Width;
                rowHeight = Math.Max(rowHeight, desired.Height);
            }

            return finalSize;
        }
    }
}
