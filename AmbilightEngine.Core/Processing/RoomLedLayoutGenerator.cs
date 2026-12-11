using System;
using System.Collections.Generic;
using System.Linq;
using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Processing
{
    public readonly struct ResolvedLedPoint
    {
        public string ControllerId { get; }
        public string ShapeId { get; }
        public int LedIndex { get; }
        public double X { get; }
        public double Y { get; }
        public string PinnedMonitorId { get; }
        public double DepthBlur { get; }

        public ResolvedLedPoint(
            string controllerId,
            string shapeId,
            int ledIndex,
            double x,
            double y,
            string pinnedMonitorId,
            double depthBlur)
        {
            ControllerId = controllerId;
            ShapeId = shapeId;
            LedIndex = ledIndex;
            X = x;
            Y = y;
            PinnedMonitorId = pinnedMonitorId;
            DepthBlur = depthBlur;
        }
    }

    /// <summary>
    /// Rozkłada znormalizowane pozycje 2D (0..1) poszczególnych diod LED dla kształtów na Mapie Pokoju.
    /// </summary>
    public static class RoomLedLayoutGenerator
    {
        public static List<ResolvedLedPoint> GeneratePoints(RoomCanvasConfig config)
        {
            var result = new List<ResolvedLedPoint>();
            if (config is null || config.Shapes.Count == 0)
            {
                return result;
            }

            var enabledControllers = new HashSet<string>(
                config.Controllers.Where(c => c.IsEnabled).Select(c => c.Id),
                StringComparer.Ordinal);

            foreach (LedShapeItem shape in config.Shapes)
            {
                if (!shape.IsEnabled || shape.LedCount <= 0)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(shape.ControllerId) &&
                    config.Controllers.Count > 0 &&
                    !enabledControllers.Contains(shape.ControllerId))
                {
                    continue;
                }

                result.AddRange(GeneratePointsForShape(shape));
            }

            return result;
        }

        public static List<ResolvedLedPoint> GeneratePointsForShape(LedShapeItem shape)
        {
            var rawPoints = new List<(double X, double Y)>();
            int count = Math.Max(0, shape.LedCount);
            if (count == 0)
            {
                return new List<ResolvedLedPoint>();
            }

            switch (shape.ShapeType)
            {
                case LedShapeType.Rectangle:
                    GenerateRectangle(shape, count, rawPoints);
                    break;
                case LedShapeType.Line:
                    GeneratePolyline(
                        shape.Points.Count >= 2
                            ? shape.Points.Take(2).ToList()
                            : new List<CanvasPoint2D> { new(shape.X, shape.Y), new(shape.X + shape.Width, shape.Y + shape.Height) },
                        count,
                        rawPoints);
                    break;
                case LedShapeType.Polyline:
                    GeneratePolyline(shape.Points, count, rawPoints);
                    break;
                case LedShapeType.Circle:
                    GenerateCircle(shape, count, rawPoints);
                    break;
                case LedShapeType.Point:
                    double px = shape.X + shape.Width * 0.5;
                    double py = shape.Y + shape.Height * 0.5;
                    for (int i = 0; i < count; i++)
                    {
                        rawPoints.Add((px, py));
                    }
                    break;
            }

            if (Math.Abs(shape.RotationDegrees) > 0.01 && rawPoints.Count > 0)
            {
                RotatePoints(rawPoints, shape.RotationDegrees);
            }

            if (shape.ReverseDirection)
            {
                rawPoints.Reverse();
            }

            double depth = Math.Clamp(shape.DepthBlur, 0.0, 1.0);
            string pinned = shape.PinnedMonitorId ?? string.Empty;
            int startIdx = Math.Max(0, shape.StartLedIndex);

            var resolved = new List<ResolvedLedPoint>(rawPoints.Count);
            for (int i = 0; i < rawPoints.Count; i++)
            {
                double cx = Math.Clamp(rawPoints[i].X, 0.0, 1.0);
                double cy = Math.Clamp(rawPoints[i].Y, 0.0, 1.0);
                resolved.Add(new ResolvedLedPoint(
                    shape.ControllerId ?? string.Empty,
                    shape.Id,
                    startIdx + i,
                    cx,
                    cy,
                    pinned,
                    depth));
            }

            return resolved;
        }

        private static void GenerateRectangle(LedShapeItem shape, int totalCount, List<(double X, double Y)> output)
        {
            double left = shape.X;
            double top = shape.Y;
            double right = shape.X + Math.Max(0.01, shape.Width);
            double bottom = shape.Y + Math.Max(0.01, shape.Height);

            int topC = Math.Max(0, shape.TopLeds);
            int rightC = Math.Max(0, shape.RightLeds);
            int bottomC = Math.Max(0, shape.BottomLeds);
            int leftC = Math.Max(0, shape.LeftLeds);

            if (topC + rightC + bottomC + leftC <= 0)
            {
                // Automatyczny podział proporcjonalny do boków
                double w = Math.Max(0.01, shape.Width);
                double h = Math.Max(0.01, shape.Height);
                double perimeter = 2.0 * (w + h);
                topC = Math.Max(1, (int)Math.Round(totalCount * (w / perimeter)));
                bottomC = topC;
                int rem = Math.Max(0, totalCount - topC - bottomC);
                leftC = rem / 2;
                rightC = rem - leftC;
                if (topC + rightC + bottomC + leftC > totalCount)
                {
                    topC = Math.Max(0, topC - (topC + rightC + bottomC + leftC - totalCount));
                }
            }

            // 4 krawędzie zgodnie z ruchem wskazówek zegara:
            // 0: Top (L -> R), 1: Right (T -> B), 2: Bottom (R -> L), 3: Left (B -> T)
            var edgesCw = new (int Count, double X0, double Y0, double X1, double Y1)[]
            {
                (topC, left, top, right, top),
                (rightC, right, top, right, bottom),
                (bottomC, right, bottom, left, bottom),
                (leftC, left, bottom, left, top)
            };

            // StartCorner: 0=TopLeft, 1=TopRight, 2=BottomRight, 3=BottomLeft
            int startEdge = Math.Clamp(shape.StartCorner, 0, 3);

            if (shape.Clockwise)
            {
                for (int step = 0; step < 4; step++)
                {
                    var e = edgesCw[(startEdge + step) % 4];
                    SampleSegment(e.X0, e.Y0, e.X1, e.Y1, e.Count, output);
                }
            }
            else
            {
                // Przeciwnie do wskazówek zegara: cofamy się po krawędziach i odwracamy kierunek każdej z nich
                for (int step = 0; step < 4; step++)
                {
                    int idx = (startEdge - 1 - step + 8) % 4;
                    var e = edgesCw[idx];
                    SampleSegment(e.X1, e.Y1, e.X0, e.Y0, e.Count, output);
                }
            }

            // Dopasuj dokładnie do totalCount (jeśli ręczne boki różnią się lekko od LedCount)
            while (output.Count > totalCount)
            {
                output.RemoveAt(output.Count - 1);
            }
        }

        private static void GeneratePolyline(IReadOnlyList<CanvasPoint2D> pts, int count, List<(double X, double Y)> output)
        {
            if (pts is null || pts.Count == 0)
            {
                return;
            }

            if (pts.Count == 1 || count == 1)
            {
                for (int i = 0; i < count; i++)
                {
                    output.Add((pts[0].X, pts[0].Y));
                }
                return;
            }

            double[] cumLen = new double[pts.Count];
            double totalLen = 0.0;
            for (int i = 1; i < pts.Count; i++)
            {
                double dx = pts[i].X - pts[i - 1].X;
                double dy = pts[i].Y - pts[i - 1].Y;
                totalLen += Math.Sqrt(dx * dx + dy * dy);
                cumLen[i] = totalLen;
            }

            if (totalLen <= 1e-6)
            {
                for (int i = 0; i < count; i++)
                {
                    output.Add((pts[0].X, pts[0].Y));
                }
                return;
            }

            for (int i = 0; i < count; i++)
            {
                double dist = count == 1 ? 0.0 : (i / (double)(count - 1)) * totalLen;
                int seg = 1;
                while (seg < pts.Count - 1 && cumLen[seg] < dist)
                {
                    seg++;
                }

                double segStart = cumLen[seg - 1];
                double segLen = Math.Max(1e-6, cumLen[seg] - segStart);
                double t = Math.Clamp((dist - segStart) / segLen, 0.0, 1.0);

                double x = pts[seg - 1].X + (pts[seg].X - pts[seg - 1].X) * t;
                double y = pts[seg - 1].Y + (pts[seg].Y - pts[seg - 1].Y) * t;
                output.Add((x, y));
            }
        }

        private static void GenerateCircle(LedShapeItem shape, int count, List<(double X, double Y)> output)
        {
            double cx = shape.X + shape.Width * 0.5;
            double cy = shape.Y + shape.Height * 0.5;
            double rx = Math.Max(0.01, shape.Width * 0.5);
            double ry = Math.Max(0.01, shape.Height * 0.5);
            double dir = shape.Clockwise ? 1.0 : -1.0;

            for (int i = 0; i < count; i++)
            {
                double angle = -Math.PI * 0.5 + dir * (2.0 * Math.PI * i / count);
                double x = cx + Math.Cos(angle) * rx;
                double y = cy + Math.Sin(angle) * ry;
                output.Add((x, y));
            }
        }

        private static void SampleSegment(double x0, double y0, double x1, double y1, int count, List<(double X, double Y)> output)
        {
            if (count <= 0)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                double t = (i + 0.5) / count;
                output.Add((x0 + (x1 - x0) * t, y0 + (y1 - y0) * t));
            }
        }

        private static void RotatePoints(List<(double X, double Y)> points, double degrees)
        {
            double cx = 0, cy = 0;
            foreach (var p in points)
            {
                cx += p.X;
                cy += p.Y;
            }
            cx /= points.Count;
            cy /= points.Count;

            double rad = degrees * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);

            for (int i = 0; i < points.Count; i++)
            {
                double dx = points[i].X - cx;
                double dy = points[i].Y - cy;
                points[i] = (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
            }
        }

        /// <summary>
        /// Tworzy początkową konfigurację Mapy Pokoju 2D na podstawie dotychczasowych ustawień 1 monitora i 1 ESP.
        /// </summary>
        public static RoomCanvasConfig CreateDefaultFromLegacySettings(
            AmbilightSettings settings,
            IReadOnlyList<MonitorDescriptor> availableMonitors)
        {
            var config = new RoomCanvasConfig { Enabled = settings.RoomCanvas?.Enabled ?? false };

            // 1. Dodaj główny kontroler WLED
            var primaryCtrl = new WledControllerItem
            {
                Name = "Główny WLED",
                IpAddress = string.IsNullOrWhiteSpace(settings.EspIpAddress) ? "192.168.1.38" : settings.EspIpAddress,
                LedCount = Math.Max(1, settings.LedCount),
                IsEnabled = true,
                BrightnessPercent = 100,
                IsPrimary = true
            };
            config.Controllers.Add(primaryCtrl);

            // 2. Dodaj wykryte monitory w realnych proporcjach (lub domyślny 16:9)
            if (availableMonitors.Count > 0)
            {
                double monW = availableMonitors.Count == 1 ? 0.48 : Math.Min(0.38, 0.80 / availableMonitors.Count);
                double totalW = availableMonitors.Count * monW + (availableMonitors.Count - 1) * 0.03;
                double startX = Math.Max(0.05, (1.0 - totalW) * 0.5);

                for (int i = 0; i < availableMonitors.Count; i++)
                {
                    MonitorDescriptor m = availableMonitors[i];
                    double aspect = (m.Width > 0 && m.Height > 0) ? (double)m.Width / m.Height : (16.0 / 9.0);
                    // Płótno ma proporcję ~16:9 (1.777), więc dla monitora 16:9 wysokość w znormalizowanych jednostkach = szerokość
                    double monH = Math.Clamp(monW * (16.0 / 9.0) / aspect, 0.18, 0.65);

                    config.Monitors.Add(new RoomMonitorItem
                    {
                        DeviceName = m.DeviceName,
                        Label = m.DisplayLabel,
                        X = startX + i * (monW + 0.03),
                        Y = (1.0 - monH) * 0.5,
                        Width = monW,
                        Height = monH,
                        AspectRatioPreset = GuessAspectPreset(aspect),
                        IsEnabled = true
                    });
                }
            }
            else
            {
                config.Monitors.Add(new RoomMonitorItem
                {
                    DeviceName = settings.SelectedMonitorDeviceId ?? string.Empty,
                    Label = "Monitor główny",
                    X = 0.26,
                    Y = 0.26,
                    Width = 0.48,
                    Height = 0.48,
                    AspectRatioPreset = "16:9",
                    IsEnabled = true
                });
            }

            // 3. Dodaj główną ramkę LED wokół wybranego monitora
            RoomMonitorItem targetMon = config.Monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, settings.SelectedMonitorDeviceId, StringComparison.OrdinalIgnoreCase))
                ?? config.Monitors[0];

            var mainShape = new LedShapeItem
            {
                Name = "Ramka głównego monitora",
                ControllerId = primaryCtrl.Id,
                ShapeType = LedShapeType.Rectangle,
                LedCount = Math.Max(1, settings.LedCount),
                StartLedIndex = 0,
                X = Math.Max(0.01, targetMon.X - 0.015),
                Y = Math.Max(0.01, targetMon.Y - 0.015),
                Width = Math.Min(0.98, targetMon.Width + 0.03),
                Height = Math.Min(0.98, targetMon.Height + 0.03),
                StartCorner = 3,
                Clockwise = true,
                PinnedMonitorId = targetMon.Id,
                DepthBlur = 0.08,
                IsEnabled = true
            };

            if (settings.UseCustomZoneLayout &&
                settings.TopLedCount + settings.BottomLedCount + settings.LeftLedCount + settings.RightLedCount > 0)
            {
                mainShape.TopLeds = settings.TopLedCount;
                mainShape.BottomLeds = settings.BottomLedCount;
                mainShape.LeftLeds = settings.LeftLedCount;
                mainShape.RightLeds = settings.RightLedCount;
                mainShape.LedCount = mainShape.TopLeds + mainShape.BottomLeds + mainShape.LeftLeds + mainShape.RightLeds;
            }

            config.Shapes.Add(mainShape);
            return config;
        }

        private static string GuessAspectPreset(double aspect)
        {
            if (aspect < 0.75) return "9:16";
            if (aspect < 1.45) return "4:3";
            if (aspect < 1.68) return "16:10";
            if (aspect < 2.05) return "16:9";
            if (aspect < 2.8) return "21:9";
            return "32:9";
        }
    }
}
