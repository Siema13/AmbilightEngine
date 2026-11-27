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

        private const double CanvasScreenRectX = 92;
        private const double CanvasScreenRectY = 78;
        private const double CanvasScreenRectWidth = 516;
        private const double CanvasScreenRectHeight = 278;
        private const double SwatchSize = 10;
        private const double SwatchOffset = 12;
        private const double GlowDiameter = 165;

        private readonly DispatcherQueue dispatcherQueue;
        private readonly List<SolidColorBrush> ledSwatches = new();
        private readonly List<GradientStop> ledGlowInnerStops = new();
        private readonly List<GradientStop> ledGlowMidStops = new();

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

            CaptureZone[] zones = BuildNominalZones(settings);
            var positions = new (double X, double Y)[zones.Length];

            // Warstwa 1 (spód): miękka poświata Ambilight na "ścianie" za monitorem.
            for (int i = 0; i < zones.Length; i++)
            {
                positions[i] = ComputeSwatchPosition(zones[i], settings.SamplingDepth);

                var innerStop = new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.0 };
                var midStop = new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.45 };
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
                RadiusX = 12,
                RadiusY = 12,
                Fill = new SolidColorBrush(Color.FromArgb(235, 14, 15, 20)),
                Stroke = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)),
                StrokeThickness = 1.5
            };

            Canvas.SetLeft(screenRect, CanvasScreenRectX);
            Canvas.SetTop(screenRect, CanvasScreenRectY);
            PreviewCanvas.Children.Add(screenRect);

            var standNeck = new Rectangle
            {
                Width = 54,
                Height = 14,
                RadiusX = 4,
                RadiusY = 4,
                Fill = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255))
            };
            Canvas.SetLeft(standNeck, CanvasScreenRectX + (CanvasScreenRectWidth - 54) / 2);
            Canvas.SetTop(standNeck, CanvasScreenRectY + CanvasScreenRectHeight + 16);
            PreviewCanvas.Children.Add(standNeck);

            var standBase = new Rectangle
            {
                Width = 148,
                Height = 6,
                RadiusX = 3,
                RadiusY = 3,
                Fill = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255))
            };
            Canvas.SetLeft(standBase, CanvasScreenRectX + (CanvasScreenRectWidth - 148) / 2);
            Canvas.SetTop(standBase, CanvasScreenRectY + CanvasScreenRectHeight + 28);
            PreviewCanvas.Children.Add(standBase);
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
                    byte innerAlpha = (byte)(maxChannel * 215 / 255);
                    byte midAlpha = (byte)(maxChannel * 95 / 255);

                    ledGlowInnerStops[i].Color = Color.FromArgb(innerAlpha, c.R, c.G, c.B);
                    ledGlowMidStops[i].Color = Color.FromArgb(midAlpha, c.R, c.G, c.B);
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
