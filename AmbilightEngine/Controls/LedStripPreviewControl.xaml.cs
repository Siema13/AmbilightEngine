using System;
using System.Collections.Generic;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace AmbilightEngine.Controls
{
    // Wizualizuje aktualny stan diod LED na kształcie przypominającym monitor.
    // Podgląd kolorów pochodzi z funkcji "Peek" WLED przez WebSocket, współdzielony
    // przez WledLivePreviewHub - WLED serwuje strumień Peek tylko jednemu klientowi
    // naraz, więc wszystkie instancje tej kontrolki (Dashboard, Ekran blokady
    // Bezczynność) muszą korzystać z JEDNEGO fizycznego połączenia per adres IP.
    //
    // WAŻNE: Configure() startuje subskrypcję bezpośrednio, NIE z Loaded - elementy
    // wewnątrz paneli z Visibility="Collapsed" nie odpalają zdarzenia Loaded w WinUI 3.
    //
    // Cykl życia subskrypcji: Unloaded zwalnia subskrypcję (żeby nie trzymać połączenia dla
    // kontrolki, której nie widać), a Loaded odtwarza ją dla zapamiętanego adresu IP. Wcześniej
    // Unloaded tylko zwalniał subskrypcję, a Configure nie wznawiał jej przy tym samym IP, więc
    // po każdym odpięciu kontrolki z drzewa (powrót na zbuforowaną stronę, przeniesienie karty,
    // zmiana jej rozmiaru) podgląd zamierał na ostatnich kolorach.
    public sealed partial class LedStripPreviewControl : UserControl
    {
        private const int NominalScreenWidth = 1920;
        private const int NominalScreenHeight = 1080;

        private const double CanvasScreenRectX = 115;
        private const double CanvasScreenRectY = 76;
        private const double CanvasScreenRectWidth = 470;
        private const double CanvasScreenRectHeight = 256;
        private const double SwatchSize = 9;
        private const double SwatchOffset = 10;
        private const double GlowDiameter = 320;

        private readonly DispatcherQueue dispatcherQueue;
        private readonly List<SolidColorBrush> ledSwatches = new();
        private readonly List<GradientStop> ledGlowInnerStops = new();
        private readonly List<GradientStop> ledGlowMidStops = new();
        private readonly List<GradientStop> ledGlowOuterStops = new();
        private readonly List<GradientStop> bottomStripStops = new();
        private TextBlock? screenModeTextBlock;
        private TextBlock? screenStatsTextBlock;
        private string currentModeOverlayText = "Video Sync";
        private string currentStatsOverlayText = "Podgląd na żywo";

        private IDisposable? hubSubscription;
        private string? lastConfiguredIp;
        private bool hasLoggedCountMismatch;

        public LedStripPreviewControl()
        {
            InitializeComponent();
            dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            Loaded += (_, _) => EnsureSubscribed();
            Unloaded += (_, _) => ReleaseSubscription();
        }

        // Przebudowuje geometrię wizualizacji i (re)łączy podgląd na żywo z aktualnym
        // adresem IP WLED przez współdzielony Hub. Wywołaj po każdej zmianie ustawień
        // geometrii lub adresu IP. Działa natychmiast, niezależnie od stanu Visibility/Loaded.
        public void Configure(AmbilightSettings settings)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[DIAG] LedStripPreviewControl.Configure wywołane, IP={settings.EspIpAddress}");

            RebuildGeometry(settings);

            if (!string.Equals(lastConfiguredIp, settings.EspIpAddress, StringComparison.OrdinalIgnoreCase))
            {
                ReleaseSubscription();
                lastConfiguredIp = settings.EspIpAddress;
            }

            EnsureSubscribed();
        }

        public void SetOverlayInfo(string modeText, string statsText)
        {
            currentModeOverlayText = modeText;
            currentStatsOverlayText = statsText;

            if (screenModeTextBlock is not null)
            {
                screenModeTextBlock.Text = modeText;
            }

            if (screenStatsTextBlock is not null)
            {
                screenStatsTextBlock.Text = statsText;
            }
        }

        // Tworzy subskrypcję huba dla zapamiętanego adresu IP, jeśli jeszcze jej nie ma.
        private void EnsureSubscribed()
        {
            if (hubSubscription is not null || string.IsNullOrWhiteSpace(lastConfiguredIp))
            {
                return;
            }

            System.Diagnostics.Debug.WriteLine(
                $"[DIAG] LedStripPreviewControl: subskrybuję podgląd na żywo, IP={lastConfiguredIp}");

            hubSubscription = WledLivePreviewHub.Instance.Subscribe(
                lastConfiguredIp, OnLiveColorsReceived, OnConnectionStateChanged);
        }

        private void ReleaseSubscription()
        {
            if (hubSubscription is null)
            {
                return;
            }

            System.Diagnostics.Debug.WriteLine("[DIAG] LedStripPreviewControl: zwalniam subskrypcję podglądu.");

            hubSubscription.Dispose();
            hubSubscription = null;
        }

        private void RebuildGeometry(AmbilightSettings settings)
        {
            PreviewCanvas.Children.Clear();
            ledSwatches.Clear();
            ledGlowInnerStops.Clear();
            ledGlowMidStops.Clear();
            ledGlowOuterStops.Clear();

            CaptureZone[] zones = BuildNominalZones(settings);
            var positions = new (double X, double Y)[zones.Length];

            // Warstwa 1 (spód): miękka poświata Ambilight na "ścianie" za monitorem.
            for (int i = 0; i < zones.Length; i++)
            {
                positions[i] = ComputeSwatchPosition(zones[i], settings.SamplingDepth);

                var innerStop = new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.0 };
                var midStop = new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.52 };
                var outerStop = new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 1.0 };

                var radialBrush = new RadialGradientBrush
                {
                    GradientStops = { innerStop, midStop, outerStop }
                };

                var glow = new Ellipse
                {
                    Width = GlowDiameter,
                    Height = GlowDiameter,
                    Fill = radialBrush,
                    IsHitTestVisible = false
                };

                Canvas.SetLeft(glow, positions[i].X - GlowDiameter / 2);
                Canvas.SetTop(glow, positions[i].Y - GlowDiameter / 2);

                PreviewCanvas.Children.Add(glow);
                ledGlowInnerStops.Add(innerStop);
                ledGlowMidStops.Add(midStop);
                ledGlowOuterStops.Add(outerStop);
            }

            // Warstwa 2 (środek): smukła ramka monitora i subtelna podstawa.
            DrawScreenOutline();

            // Warstwa 3 (wierzch): punkty diod na krawędzi, mutowane w miejscu (zero alokacji na klatkę).
            for (int i = 0; i < zones.Length; i++)
            {
                var fillBrush = new SolidColorBrush(Color.FromArgb(255, 22, 22, 28));
                var swatch = new Ellipse
                {
                    Width = SwatchSize,
                    Height = SwatchSize,
                    Fill = fillBrush,
                    Stroke = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                    StrokeThickness = 1,
                    IsHitTestVisible = false
                };

                Canvas.SetLeft(swatch, positions[i].X - SwatchSize / 2);
                Canvas.SetTop(swatch, positions[i].Y - SwatchSize / 2);

                PreviewCanvas.Children.Add(swatch);
                ledSwatches.Add(fillBrush);
            }
        }

        private void DrawScreenOutline()
        {
            var screenRect = new Rectangle
            {
                Width = CanvasScreenRectWidth,
                Height = CanvasScreenRectHeight,
                RadiusX = 14,
                RadiusY = 14,
                Fill = new SolidColorBrush(Color.FromArgb(242, 14, 15, 22)),
                Stroke = new SolidColorBrush(Color.FromArgb(75, 255, 255, 255)),
                StrokeThickness = 1.5
            };

            Canvas.SetLeft(screenRect, CanvasScreenRectX);
            Canvas.SetTop(screenRect, CanvasScreenRectY);
            PreviewCanvas.Children.Add(screenRect);

            // Zawartość wewnątrz ekranu monitora (tryb + metryki + kolorowy pasek LED na dole)
            bottomStripStops.Clear();
            var s0 = new GradientStop { Color = Color.FromArgb(255, 45, 212, 191), Offset = 0.0 };
            var s1 = new GradientStop { Color = Color.FromArgb(255, 129, 140, 248), Offset = 0.5 };
            var s2 = new GradientStop { Color = Color.FromArgb(255, 244, 114, 182), Offset = 1.0 };
            bottomStripStops.Add(s0);
            bottomStripStops.Add(s1);
            bottomStripStops.Add(s2);

            var stripBrush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
                GradientStops = { s0, s1, s2 }
            };

            var contentGrid = new Grid
            {
                Width = CanvasScreenRectWidth - 48,
                Height = CanvasScreenRectHeight - 48,
                IsHitTestVisible = false
            };

            var centerStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8
            };

            screenModeTextBlock = new TextBlock
            {
                Text = currentModeOverlayText,
                FontSize = 16,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(240, 244, 244, 248)),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            screenStatsTextBlock = new TextBlock
            {
                Text = currentStatsOverlayText,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(180, 200, 204, 214)),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var stripBar = new Border
            {
                Height = 5,
                Width = CanvasScreenRectWidth - 110,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 8, 0, 0),
                Background = stripBrush
            };

            centerStack.Children.Add(screenModeTextBlock);
            centerStack.Children.Add(screenStatsTextBlock);
            centerStack.Children.Add(stripBar);
            contentGrid.Children.Add(centerStack);

            Canvas.SetLeft(contentGrid, CanvasScreenRectX + 24);
            Canvas.SetTop(contentGrid, CanvasScreenRectY + 24);
            PreviewCanvas.Children.Add(contentGrid);
        }

        private static CaptureZone[] BuildNominalZones(AmbilightSettings settings)
        {
            if (settings.UseCustomZoneLayout)
            {
                return ZoneMapGenerator.Generate(
                    NominalScreenWidth, NominalScreenHeight,
                    settings.TopLedCount, settings.BottomLedCount,
                    settings.LeftLedCount, settings.RightLedCount,
                    settings.SamplingDepth,
                    settings.ZoneStartCorner, settings.ZoneStripDirection,
                    settings.ZoneShiftOffset, settings.ExcludedLedIndices);
            }

            return ZoneMapGenerator.Generate(
                NominalScreenWidth, NominalScreenHeight, settings.LedCount, settings.SamplingDepth);
        }

        private static (double x, double y) ComputeSwatchPosition(CaptureZone zone, int samplingDepth)
        {
            if (samplingDepth <= 0)
            {
                samplingDepth = 1;
            }

            const double edgeTolerance = 1.0;

            bool touchesTop = zone.Y <= edgeTolerance;
            bool touchesBottom =
                zone.Y + zone.Height >= NominalScreenHeight - edgeTolerance;

            bool touchesLeft = zone.X <= edgeTolerance;
            bool touchesRight =
                zone.X + zone.Width >= NominalScreenWidth - edgeTolerance;

            double normalizedX = Math.Clamp(
                (zone.X + zone.Width / 2.0) / NominalScreenWidth,
                0.0,
                1.0);

            double normalizedY = Math.Clamp(
                (zone.Y + zone.Height / 2.0) / NominalScreenHeight,
                0.0,
                1.0);

            double canvasX = CanvasScreenRectX + normalizedX * CanvasScreenRectWidth;
            double canvasY = CanvasScreenRectY + normalizedY * CanvasScreenRectHeight;

            // Najpierw rozstrzygamy boki pionowe. Dzięki temu narożniki zachowują
            // zgodność z fizycznym obwodem LED, a strefy z przesunięciem nie znikają.
            if (touchesLeft && !touchesTop && !touchesBottom)
            {
                return (CanvasScreenRectX - SwatchOffset, canvasY);
            }

            if (touchesRight && !touchesTop && !touchesBottom)
            {
                return (CanvasScreenRectX + CanvasScreenRectWidth + SwatchOffset, canvasY);
            }

            if (touchesTop)
            {
                return (canvasX, CanvasScreenRectY - SwatchOffset);
            }

            if (touchesBottom)
            {
                return (canvasX, CanvasScreenRectY + CanvasScreenRectHeight + SwatchOffset);
            }

            // Bezpieczny fallback: nigdy nie rysuj elementu poza canvasem.
            return (canvasX, canvasY);
        }

        private void OnLiveColorsReceived(RgbColor[] colors)
        {
            dispatcherQueue.TryEnqueue(() =>
            {
                if (!hasLoggedCountMismatch && colors.Length != ledSwatches.Count)
                {
                    hasLoggedCountMismatch = true;
                    System.Diagnostics.Debug.WriteLine(
                        $"[DIAG] LedStripPreview: NIEZGODNOŚĆ liczby diod - WLED zwraca {colors.Length}, wizualizacja ma {ledSwatches.Count} kwadracików.");
                }

                int count = Math.Min(colors.Length, ledSwatches.Count);

                for (int i = 0; i < count; i++)
                {
                    RgbColor c = colors[i];
                    ledSwatches[i].Color = Color.FromArgb(255, c.R, c.G, c.B);

                    // Mocna, miękka poświata Ambilight za monitorem (reaguje w czasie rzeczywistym).
                    byte maxChannel = Math.Max(c.R, Math.Max(c.G, c.B));
                    byte innerAlpha = maxChannel;
                    byte midAlpha = (byte)Math.Clamp(maxChannel * 195 / 255, 0, 255);

                    ledGlowInnerStops[i].Color = Color.FromArgb(innerAlpha, c.R, c.G, c.B);
                    ledGlowMidStops[i].Color = Color.FromArgb(midAlpha, c.R, c.G, c.B);
                    ledGlowOuterStops[i].Color = Color.FromArgb(0, c.R, c.G, c.B);
                }

                if (count >= 3 && bottomStripStops.Count == 3)
                {
                    RgbColor c0 = colors[0];
                    RgbColor c1 = colors[count / 2];
                    RgbColor c2 = colors[count - 1];
                    bottomStripStops[0].Color = Color.FromArgb(255, c0.R, c0.G, c0.B);
                    bottomStripStops[1].Color = Color.FromArgb(255, c1.R, c1.G, c1.B);
                    bottomStripStops[2].Color = Color.FromArgb(255, c2.R, c2.G, c2.B);
                }
            });
        }

        private void OnConnectionStateChanged(bool isConnected)
        {
            dispatcherQueue.TryEnqueue(() =>
            {
                ConnectionStatusDot.Fill = new SolidColorBrush(
                    isConnected ? Color.FromArgb(255, 60, 200, 90) : Color.FromArgb(255, 200, 60, 60));

                ConnectionStatusText.Text = isConnected
                    ? "Podgląd na żywo: połączono"
                    : "Podgląd na żywo: łączenie z WLED...";
            });
        }
    }
}
