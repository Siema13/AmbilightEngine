using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace AmbilightEngine.Helpers
{
    public static class CardElevationHelper
    {
        public static readonly DependencyProperty ElevationProperty =
            DependencyProperty.RegisterAttached(
                "Elevation",
                typeof(double),
                typeof(CardElevationHelper),
                new PropertyMetadata(0.0, OnElevationChanged));

        public static readonly DependencyProperty GlassCushionProperty =
            DependencyProperty.RegisterAttached(
                "GlassCushion",
                typeof(double),
                typeof(CardElevationHelper),
                new PropertyMetadata(0.0, OnGlassCushionChanged));

        public static void SetElevation(UIElement element, double value)
        {
            element.SetValue(ElevationProperty, value);
        }

        public static double GetElevation(UIElement element)
        {
            return (double)element.GetValue(ElevationProperty);
        }

        public static void SetGlassCushion(UIElement element, double value)
        {
            element.SetValue(GlassCushionProperty, value);
        }

        public static double GetGlassCushion(UIElement element)
        {
            return (double)element.GetValue(GlassCushionProperty);
        }

        private static void OnElevationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is UIElement element && e.NewValue is double elevation)
            {
                element.Translation = new Vector3(0, 0, (float)elevation);
            }
        }

        private static void OnGlassCushionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element || e.NewValue is not double intensity)
            {
                return;
            }

            if (intensity <= 0.0)
            {
                ElementCompositionPreview.SetElementChildVisual(element, null);
                return;
            }

            if (element.IsLoaded)
            {
                AttachGlassCushionVisual(element, intensity);
            }
            else
            {
                RoutedEventHandler? onLoaded = null;
                onLoaded = (_, _) =>
                {
                    element.Loaded -= onLoaded;
                    AttachGlassCushionVisual(element, intensity);
                };
                element.Loaded += onLoaded;
            }
        }

        // Tworzy miekki wewnetrzny blask szkla (efekt poduszki / Liquid Glass) rozchodzacy sie od krawedzi w glab karty bez twardej linii
        private static void AttachGlassCushionVisual(FrameworkElement element, double intensity)
        {
            Visual hostVisual = ElementCompositionPreview.GetElementVisual(element);
            Compositor compositor = hostVisual.Compositor;

            double scale = System.Math.Clamp(intensity, 0.2, 2.0);
            byte topAlpha = (byte)System.Math.Clamp(48 * scale, 12, 92);
            byte leftAlpha = (byte)System.Math.Clamp(28 * scale, 8, 60);
            byte bottomAlpha = (byte)System.Math.Clamp(22 * scale, 6, 48);
            byte rightAlpha = (byte)System.Math.Clamp(14 * scale, 4, 34);

            ContainerVisual container = compositor.CreateContainerVisual();
            ExpressionAnimation bindSize = compositor.CreateExpressionAnimation("host.Size");
            bindSize.SetReferenceParameter("host", hostVisual);
            container.StartAnimation("Size", bindSize);

            // Gorna poswiata wnikajaca w dol
            SpriteVisual topGlow = CreateEdgeGlowVisual(
                compositor,
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                Color.FromArgb(topAlpha, 255, 255, 255),
                Color.FromArgb((byte)(topAlpha / 3), 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255));
            ExpressionAnimation topSize = compositor.CreateExpressionAnimation("Vector2(host.Size.X, Min(34.0, host.Size.Y * 0.45))");
            topSize.SetReferenceParameter("host", hostVisual);
            topGlow.StartAnimation("Size", topSize);
            container.Children.InsertAtTop(topGlow);

            // Lewa poswiata wnikajaca w prawo
            SpriteVisual leftGlow = CreateEdgeGlowVisual(
                compositor,
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                Color.FromArgb(leftAlpha, 255, 255, 255),
                Color.FromArgb((byte)(leftAlpha / 3), 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255));
            ExpressionAnimation leftSize = compositor.CreateExpressionAnimation("Vector2(Min(24.0, host.Size.X * 0.35), host.Size.Y)");
            leftSize.SetReferenceParameter("host", hostVisual);
            leftGlow.StartAnimation("Size", leftSize);
            container.Children.InsertAtTop(leftGlow);

            // Dolne odbicie wnikajace w gore
            SpriteVisual bottomGlow = CreateEdgeGlowVisual(
                compositor,
                new Vector2(0f, 1f),
                new Vector2(0f, 0f),
                Color.FromArgb(bottomAlpha, 255, 255, 255),
                Color.FromArgb((byte)(bottomAlpha / 3), 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255));
            ExpressionAnimation bottomSize = compositor.CreateExpressionAnimation("Vector2(host.Size.X, Min(22.0, host.Size.Y * 0.35))");
            bottomSize.SetReferenceParameter("host", hostVisual);
            bottomGlow.StartAnimation("Size", bottomSize);
            ExpressionAnimation bottomOffset = compositor.CreateExpressionAnimation("Vector3(0.0, Max(0.0, host.Size.Y - Min(22.0, host.Size.Y * 0.35)), 0.0)");
            bottomOffset.SetReferenceParameter("host", hostVisual);
            bottomGlow.StartAnimation("Offset", bottomOffset);
            container.Children.InsertAtTop(bottomGlow);

            // Prawe odbicie wnikajace w lewo
            SpriteVisual rightGlow = CreateEdgeGlowVisual(
                compositor,
                new Vector2(1f, 0f),
                new Vector2(0f, 0f),
                Color.FromArgb(rightAlpha, 255, 255, 255),
                Color.FromArgb((byte)(rightAlpha / 3), 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255));
            ExpressionAnimation rightSize = compositor.CreateExpressionAnimation("Vector2(Min(18.0, host.Size.X * 0.28), host.Size.Y)");
            rightSize.SetReferenceParameter("host", hostVisual);
            rightGlow.StartAnimation("Size", rightSize);
            ExpressionAnimation rightOffset = compositor.CreateExpressionAnimation("Vector3(Max(0.0, host.Size.X - Min(18.0, host.Size.X * 0.28)), 0.0, 0.0)");
            rightOffset.SetReferenceParameter("host", hostVisual);
            rightGlow.StartAnimation("Offset", rightOffset);
            container.Children.InsertAtTop(rightGlow);

            ElementCompositionPreview.SetElementChildVisual(element, container);
        }

        private static SpriteVisual CreateEdgeGlowVisual(
            Compositor compositor,
            Vector2 startPoint,
            Vector2 endPoint,
            Color edgeColor,
            Color midColor,
            Color fadeColor)
        {
            CompositionLinearGradientBrush brush = compositor.CreateLinearGradientBrush();
            brush.MappingMode = CompositionMappingMode.Relative;
            brush.StartPoint = startPoint;
            brush.EndPoint = endPoint;
            brush.ColorStops.Add(compositor.CreateColorGradientStop(0.0f, edgeColor));
            brush.ColorStops.Add(compositor.CreateColorGradientStop(0.32f, midColor));
            brush.ColorStops.Add(compositor.CreateColorGradientStop(1.0f, fadeColor));

            SpriteVisual visual = compositor.CreateSpriteVisual();
            visual.Brush = brush;
            return visual;
        }
    }
}