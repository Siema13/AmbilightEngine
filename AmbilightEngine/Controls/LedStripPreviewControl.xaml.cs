using System;
using System.Numerics;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AmbilightEngine.Controls
{
    // Wizualizuje aktualny stan diod LED jako miękką, ciągłą poświatę Ambilight za monitorem
    // (prawdziwy GaussianBlurEffect na GPU przez Win2D), aktualizowaną w czasie rzeczywistym
    // ze strumienia WledLivePreviewHub.
    public sealed partial class LedStripPreviewControl : UserControl
    {
        private const int NominalScreenWidth = 1920;
        private const int NominalScreenHeight = 1080;
        private const float MonitorWidth = 304f;
        private const float MonitorHeight = 172f;
        private const float GlowBlurAmount = 26f;
        private const float GlowSpotRadiusX = 24f;
        private const float GlowSpotRadiusY = 20f;

        private readonly DispatcherQueue dispatcherQueue;

        private IDisposable? hubSubscription;
        private string? lastConfiguredIp;
        private Vector2[] normalizedZonePositions = Array.Empty<Vector2>();
        private RgbColor[] liveColors = Array.Empty<RgbColor>();
        private bool hasReceivedLiveColors;
        private bool hasLoggedCountMismatch;
        private Color fallbackPrimaryGlow = Color.FromArgb(145, 56, 189, 248);
        private Color fallbackSecondaryGlow = Color.FromArgb(145, 168, 85, 247);

        public LedStripPreviewControl()
        {
            InitializeComponent();
            dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            Loaded += (_, _) => EnsureSubscribed();
            Unloaded += (_, _) => ReleaseSubscription();
        }

        // Przebudowuje geometrię stref poświaty i łączy podgląd na żywo z aktualnym IP WLED.
        public void Configure(AmbilightSettings settings)
        {
            CaptureZone[] zones = BuildNominalZones(settings);
            normalizedZonePositions = new Vector2[zones.Length];

            for (int i = 0; i < zones.Length; i++)
            {
                normalizedZonePositions[i] = ComputeNormalizedEdgePosition(zones[i]);
            }

            if (liveColors.Length != zones.Length)
            {
                liveColors = new RgbColor[zones.Length];
            }

            if (!string.Equals(lastConfiguredIp, settings.EspIpAddress, StringComparison.OrdinalIgnoreCase))
            {
                ReleaseSubscription();
                lastConfiguredIp = settings.EspIpAddress;
                hasReceivedLiveColors = false;
            }

            EnsureSubscribed();
            GlowCanvas.Invalidate();
        }

        public void SetOverlayInfo(string modeText, string statsText)
        {
            ScreenModeText.Text = modeText;
            ScreenStatsText.Text = statsText;
        }

        public void SetFallbackGlowColors(Color primary, Color secondary)
        {
            fallbackPrimaryGlow = Color.FromArgb(145, primary.R, primary.G, primary.B);
            fallbackSecondaryGlow = Color.FromArgb(145, secondary.R, secondary.G, secondary.B);
            GlowCanvas.Invalidate();
        }

        private void EnsureSubscribed()
        {
            if (hubSubscription is not null || string.IsNullOrWhiteSpace(lastConfiguredIp))
            {
                return;
            }

            hubSubscription = WledLivePreviewHub.Instance.Subscribe(
                lastConfiguredIp, OnLiveColorsReceived, OnConnectionStateChanged);
        }

        private void ReleaseSubscription()
        {
            if (hubSubscription is null)
            {
                return;
            }

            hubSubscription.Dispose();
            hubSubscription = null;
        }

        private void GlowCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
        {
            float width = (float)sender.ActualWidth;
            float height = (float)sender.ActualHeight;

            if (width <= 1f || height <= 1f || normalizedZonePositions.Length == 0)
            {
                return;
            }

            float monitorLeft = (width - MonitorWidth) / 2f;
            float monitorTop = (height - MonitorHeight) / 2f;

            using var commandList = new CanvasCommandList(sender);
            using (CanvasDrawingSession clSession = commandList.CreateDrawingSession())
            {
                int count = Math.Min(normalizedZonePositions.Length, liveColors.Length);
                bool anyLiveLit = false;

                if (hasReceivedLiveColors)
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (Math.Max(liveColors[i].R, Math.Max(liveColors[i].G, liveColors[i].B)) > 3)
                        {
                            anyLiveLit = true;
                            break;
                        }
                    }
                }

                for (int i = 0; i < count; i++)
                {
                    RgbColor raw = liveColors[i];
                    Color glowColor;
                    if (hasReceivedLiveColors && anyLiveLit)
                    {
                        glowColor = BoostColorForGlow(raw);
                    }
                    else
                    {
                        float t = count > 1 ? i / (float)(count - 1) : 0f;
                        glowColor = Color.FromArgb(
                            145,
                            (byte)(fallbackPrimaryGlow.R + (fallbackSecondaryGlow.R - fallbackPrimaryGlow.R) * t),
                            (byte)(fallbackPrimaryGlow.G + (fallbackSecondaryGlow.G - fallbackPrimaryGlow.G) * t),
                            (byte)(fallbackPrimaryGlow.B + (fallbackSecondaryGlow.B - fallbackPrimaryGlow.B) * t));
                    }

                    if (glowColor.A == 0)
                    {
                        continue;
                    }

                    Vector2 norm = normalizedZonePositions[i];
                    float x = monitorLeft + norm.X * MonitorWidth;
                    float y = monitorTop + norm.Y * MonitorHeight;

                    clSession.FillEllipse(x, y, GlowSpotRadiusX, GlowSpotRadiusY, glowColor);
                }
            }

            using var blurEffect = new GaussianBlurEffect
            {
                Source = commandList,
                BlurAmount = GlowBlurAmount,
                BorderMode = EffectBorderMode.Soft,
                Optimization = EffectOptimization.Speed
            };

            args.DrawingSession.DrawImage(blurEffect);
        }

        // Podbija percepcyjnie ciemniejsze kolory z WLED (gamma ~0.6), żeby miękka poświata
        // po rozmyciu Gaussa była wyraźna także przy spokojnych scenach filmowych, a przy czerni gasła.
        private static Color BoostColorForGlow(RgbColor c)
        {
            byte max = Math.Max(c.R, Math.Max(c.G, c.B));
            if (max <= 3)
            {
                return Color.FromArgb(0, 0, 0, 0);
            }

            double maxNorm = max / 255.0;
            double boosted = Math.Pow(maxNorm, 0.58);
            double scale = boosted / maxNorm;

            byte r = (byte)Math.Clamp(c.R * scale, 0, 255);
            byte g = (byte)Math.Clamp(c.G * scale, 0, 255);
            byte b = (byte)Math.Clamp(c.B * scale, 0, 255);
            byte alpha = (byte)Math.Clamp(boosted * 235.0, 0, 235);

            return Color.FromArgb(alpha, r, g, b);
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

        // Zwraca znormalizowaną pozycję (0..1) lekko wysuniętą poza krawędź monitora,
        // aby źródła poświaty tworzyły równą aureolę dookoła całej ramki.
        private static Vector2 ComputeNormalizedEdgePosition(CaptureZone zone)
        {
            const double edgeTolerance = 1.0;

            bool touchesTop = zone.Y <= edgeTolerance;
            bool touchesBottom = zone.Y + zone.Height >= NominalScreenHeight - edgeTolerance;
            bool touchesLeft = zone.X <= edgeTolerance;
            bool touchesRight = zone.X + zone.Width >= NominalScreenWidth - edgeTolerance;

            float nx = (float)Math.Clamp((zone.X + zone.Width / 2.0) / NominalScreenWidth, 0.0, 1.0);
            float ny = (float)Math.Clamp((zone.Y + zone.Height / 2.0) / NominalScreenHeight, 0.0, 1.0);

            if (touchesLeft && !touchesTop && !touchesBottom)
            {
                nx = -0.02f;
            }
            else if (touchesRight && !touchesTop && !touchesBottom)
            {
                nx = 1.02f;
            }
            else if (touchesTop)
            {
                ny = -0.03f;
            }
            else if (touchesBottom)
            {
                ny = 1.03f;
            }

            return new Vector2(nx, ny);
        }

        private void OnLiveColorsReceived(RgbColor[] colors)
        {
            dispatcherQueue.TryEnqueue(() =>
            {
                if (!hasLoggedCountMismatch && colors.Length != liveColors.Length)
                {
                    hasLoggedCountMismatch = true;
                    System.Diagnostics.Debug.WriteLine(
                        $"[DIAG] LedStripPreview: WLED zwraca {colors.Length} diod, geometria ma {liveColors.Length} stref.");
                }

                int count = Math.Min(colors.Length, liveColors.Length);
                Array.Copy(colors, liveColors, count);
                hasReceivedLiveColors = count > 0;

                if (count >= 5)
                {
                    StripStop0.Color = ToOpaqueColor(colors[0]);
                    StripStop1.Color = ToOpaqueColor(colors[count / 4]);
                    StripStop2.Color = ToOpaqueColor(colors[count / 2]);
                    StripStop3.Color = ToOpaqueColor(colors[(count * 3) / 4]);
                    StripStop4.Color = ToOpaqueColor(colors[count - 1]);
                }

                GlowCanvas.Invalidate();
            });
        }

        private static Color ToOpaqueColor(RgbColor c) => Color.FromArgb(255, c.R, c.G, c.B);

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
