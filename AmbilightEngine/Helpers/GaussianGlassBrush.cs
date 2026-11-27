using System;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AmbilightEngine.Helpers
{
    /// <summary>
    /// Prawdziwy pędzel szkła z regulowanym rozmyciem Gaussa (CompositionBackdropBrush + Win2D GaussianBlurEffect)
    /// oraz płynnym mieszaniem koloru karty/przycisku (CrossFadeEffect).
    /// </summary>
    public sealed class GaussianGlassBrush : XamlCompositionBrushBase
    {
        public static readonly DependencyProperty BlurAmountProperty =
            DependencyProperty.Register(
                nameof(BlurAmount),
                typeof(double),
                typeof(GaussianGlassBrush),
                new PropertyMetadata(24.0, OnBlurAmountChanged));

        public static readonly DependencyProperty TintColorProperty =
            DependencyProperty.Register(
                nameof(TintColor),
                typeof(Color),
                typeof(GaussianGlassBrush),
                new PropertyMetadata(Color.FromArgb(255, 24, 28, 38), OnTintChanged));

        public static readonly DependencyProperty TintOpacityProperty =
            DependencyProperty.Register(
                nameof(TintOpacity),
                typeof(double),
                typeof(GaussianGlassBrush),
                new PropertyMetadata(0.28, OnTintChanged));

        public double BlurAmount
        {
            get => (double)GetValue(BlurAmountProperty);
            set => SetValue(BlurAmountProperty, value);
        }

        public Color TintColor
        {
            get => (Color)GetValue(TintColorProperty);
            set => SetValue(TintColorProperty, value);
        }

        public double TintOpacity
        {
            get => (double)GetValue(TintOpacityProperty);
            set => SetValue(TintOpacityProperty, value);
        }

        private static void OnBlurAmountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is GaussianGlassBrush brush && brush.CompositionBrush is CompositionEffectBrush effectBrush)
            {
                effectBrush.Properties.InsertScalar("Blur.BlurAmount", (float)Math.Clamp((double)e.NewValue, 0.0, 120.0));
            }
        }

        private static void OnTintChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is GaussianGlassBrush brush && brush.CompositionBrush is CompositionEffectBrush effectBrush)
            {
                Color c = brush.TintColor;
                byte effectiveAlpha = (byte)Math.Clamp(brush.TintOpacity * c.A, 0.0, 240.0);
                effectBrush.Properties.InsertColor("Tint.Color", Color.FromArgb(effectiveAlpha, c.R, c.G, c.B));
            }
        }

        protected override void OnConnected()
        {
            if (CompositionBrush is not null)
            {
                return;
            }

            Compositor compositor = CompositionTarget.GetCompositorForCurrentThread();
            if (compositor is null)
            {
                return;
            }

            FallbackColor = TintColor;

            var backdropSource = new CompositionEffectSourceParameter("Backdrop");

            var blurEffect = new GaussianBlurEffect
            {
                Name = "Blur",
                BlurAmount = (float)Math.Clamp(BlurAmount, 0.0, 120.0),
                BorderMode = EffectBorderMode.Hard,
                Optimization = EffectOptimization.Balanced,
                Source = backdropSource
            };

            Color c = TintColor;
            byte effectiveAlpha = (byte)Math.Clamp(TintOpacity * c.A, 0.0, 240.0);
            var tintSource = new ColorSourceEffect
            {
                Name = "Tint",
                Color = Color.FromArgb(effectiveAlpha, c.R, c.G, c.B)
            };

            var compositeEffect = new CompositeEffect
            {
                Mode = Microsoft.Graphics.Canvas.CanvasComposite.SourceOver,
                Sources = { blurEffect, tintSource }
            };

            CompositionEffectFactory factory = compositor.CreateEffectFactory(
                compositeEffect,
                new[] { "Blur.BlurAmount", "Tint.Color" });

            CompositionEffectBrush effectBrush = factory.CreateBrush();
            effectBrush.SetSourceParameter("Backdrop", compositor.CreateBackdropBrush());

            CompositionBrush = effectBrush;
        }

        protected override void OnDisconnected()
        {
            CompositionBrush?.Dispose();
            CompositionBrush = null;
        }
    }
}
