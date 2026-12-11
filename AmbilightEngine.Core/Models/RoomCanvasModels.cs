using System;
using System.Collections.Generic;

namespace AmbilightEngine.Core.Models
{
    public enum LedShapeType
    {
        Rectangle = 0,
        Line = 1,
        Polyline = 2,
        Circle = 3,
        Point = 4
    }

    public sealed class CanvasPoint2D
    {
        public double X { get; set; }
        public double Y { get; set; }

        public CanvasPoint2D() { }

        public CanvasPoint2D(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    /// <summary>
    /// Monitor umieszczony na płótnie 2D (widok od frontu — ściana za biurkiem).
    /// Współrzędne X, Y, Width, Height są znormalizowane w zakresie 0..1 płótna.
    /// </summary>
    public sealed class RoomMonitorItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string DeviceName { get; set; } = string.Empty;
        public string Label { get; set; } = "Monitor 1";
        public double X { get; set; } = 0.25;
        public double Y { get; set; } = 0.22;
        public double Width { get; set; } = 0.50;
        public double Height { get; set; } = 0.45;
        public string AspectRatioPreset { get; set; } = "16:9";
        public bool IsEnabled { get; set; } = true;
    }

    public enum LedChipType
    {
        Ws2812bRgb = 0,
        Ws2815Rgb = 1,
        Ws2811Rgb = 2,
        Ws2814RgbwWarm = 3,
        Ws2814RgbwNeutral = 4,
        Ws2814RgbwCool = 5,
        Sk6812RgbwWarm = 6,
        Sk6812RgbwNeutral = 7,
        Sk6812RgbwCool = 8,
        Apa102Rgb = 9
    }

    public enum RgbwProtocolMode
    {
        AutoFromChip = 0,
        DdpRgbLetWledCalcWhite = 1,
        DdpRgbwNative = 2
    }

    public enum LedColorOrderOverride
    {
        WledDefault = 0,
        Rgb = 1,
        Grb = 2,
        Brg = 3,
        Rbg = 4,
        Bgr = 5
    }

    /// <summary>
    /// Pojedynczy kontroler WLED / ESP na mapie pokoju.
    /// </summary>
    public sealed class WledControllerItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Główny WLED";
        public string IpAddress { get; set; } = "192.168.1.38";
        public int LedCount { get; set; } = 98;
        public bool IsEnabled { get; set; } = true;
        public int BrightnessPercent { get; set; } = 100;
        public bool IsPrimary { get; set; }

        // Rodzaj taśmy adresowalnej (WS2812B, WS2814 RGBW 24V, SK6812 RGBW, WS2811, WS2815, APA102)
        public LedChipType ChipType { get; set; } = LedChipType.Ws2812bRgb;
        public RgbwProtocolMode ProtocolMode { get; set; } = RgbwProtocolMode.AutoFromChip;
        public LedColorOrderOverride ColorOrder { get; set; } = LedColorOrderOverride.WledDefault;
        public int WhiteChannelStrengthPercent { get; set; } = 85;
        public double GammaCorrection { get; set; } = 1.0;
    }

    /// <summary>
    /// Kształt taśmy lub lampy LED narysowany na płótnie 2D i przypisany do kontrolera WLED.
    /// </summary>
    public sealed class LedShapeItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Taśma LED";
        public string ControllerId { get; set; } = string.Empty;
        public LedShapeType ShapeType { get; set; } = LedShapeType.Rectangle;

        public int LedCount { get; set; } = 30;
        public int StartLedIndex { get; set; } = 0;
        public bool ReverseDirection { get; set; } = false;

        // Parametry dla Rectangle, Circle i Point (współrzędne znormalizowane 0..1)
        public double X { get; set; } = 0.24;
        public double Y { get; set; } = 0.20;
        public double Width { get; set; } = 0.52;
        public double Height { get; set; } = 0.49;
        public double RotationDegrees { get; set; } = 0.0;

        // Dla Rectangle: 0=TopLeft, 1=TopRight, 2=BottomRight, 3=BottomLeft
        public int StartCorner { get; set; } = 3;
        public bool Clockwise { get; set; } = true;

        // Opcjonalny ręczny podział diod na boki prostokąta (gdy suma > 0, nadpisuje auto-podział)
        public int TopLeds { get; set; } = 0;
        public int RightLeds { get; set; } = 0;
        public int BottomLeds { get; set; } = 0;
        public int LeftLeds { get; set; } = 0;

        // Wierzchołki dla Line (2 punkty) oraz Polyline (2+ punktów)
        public List<CanvasPoint2D> Points { get; set; } = new();

        // Puste = Auto (najbliższy monitor na płótnie), inaczej Id konkretnego RoomMonitorItem
        public string PinnedMonitorId { get; set; } = string.Empty;

        // Jeśli ustawione, ten kształt jest ramką LED fizycznie zamontowaną na tym monitorze
        // (przesuwa się i skaluje automatycznie razem z monitorem).
        public string AttachedMonitorId { get; set; } = string.Empty;

        // 0.0 = blisko ekranu (ostre próbkowanie krawędzi), 1.0 = daleko w pokoju (szeroka miękka poświata)
        public double DepthBlur { get; set; } = 0.15;

        public bool IsEnabled { get; set; } = true;
    }

    /// <summary>
    /// Pełna konfiguracja Mapy Pokoju 2D (Multi-Monitor + Multi-WLED).
    /// </summary>
    public sealed class RoomCanvasConfig
    {
        public bool Enabled { get; set; } = false;
        public List<RoomMonitorItem> Monitors { get; set; } = new();
        public List<WledControllerItem> Controllers { get; set; } = new();
        public List<LedShapeItem> Shapes { get; set; } = new();
    }
}
