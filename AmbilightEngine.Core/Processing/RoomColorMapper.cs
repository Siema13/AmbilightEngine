using System;
using System.Collections.Generic;
using AmbilightEngine.Core.Models;

namespace AmbilightEngine.Core.Processing
{
    /// <summary>
    /// Lekka siatka próbek RGB (domyślnie 24x14) wyekstrahowana z klatki jednego monitora.
    /// Umożliwia błyskawiczne mapowanie kolorów na dowolną liczbę diod i kształtów 2D.
    /// </summary>
    public sealed class MonitorFrameGrid
    {
        public int Columns { get; }
        public int Rows { get; }
        public RgbColor[] Cells { get; }

        public MonitorFrameGrid(int columns = 24, int rows = 14)
        {
            Columns = Math.Max(2, columns);
            Rows = Math.Max(2, rows);
            Cells = new RgbColor[Columns * Rows];
        }

        public void ExtractFromBgra32(ReadOnlySpan<byte> rawPixels, int width, int height, int stride)
        {
            if (rawPixels.IsEmpty || width <= 0 || height <= 0 || stride < width * 4)
            {
                return;
            }

            double cellW = (double)width / Columns;
            double cellH = (double)height / Rows;
            int maxLen = rawPixels.Length;

            for (int r = 0; r < Rows; r++)
            {
                int yStart = Math.Clamp((int)(r * cellH), 0, height - 1);
                int yEnd = Math.Clamp((int)((r + 1) * cellH), yStart + 1, height);
                int yStep = Math.Max(1, (yEnd - yStart) / 3);

                for (int c = 0; c < Columns; c++)
                {
                    int xStart = Math.Clamp((int)(c * cellW), 0, width - 1);
                    int xEnd = Math.Clamp((int)((c + 1) * cellW), xStart + 1, width);
                    int xStep = Math.Max(1, (xEnd - xStart) / 3);

                    long sumR = 0, sumG = 0, sumB = 0;
                    int samples = 0;

                    for (int y = yStart; y < yEnd; y += yStep)
                    {
                        int rowOffset = y * stride;
                        for (int x = xStart; x < xEnd; x += xStep)
                        {
                            int idx = rowOffset + x * 4;
                            if (idx + 2 >= maxLen) continue;
                            sumB += rawPixels[idx];
                            sumG += rawPixels[idx + 1];
                            sumR += rawPixels[idx + 2];
                            samples++;
                        }
                    }

                    if (samples > 0)
                    {
                        Cells[r * Columns + c] = new RgbColor(
                            (byte)(sumR / samples),
                            (byte)(sumG / samples),
                            (byte)(sumB / samples));
                    }
                }
            }
        }

        public unsafe void ExtractFromBgra32(byte* data, int width, int height, int stride)
        {
            if (data == null || width <= 0 || height <= 0 || stride < width * 4)
            {
                return;
            }

            double cellW = (double)width / Columns;
            double cellH = (double)height / Rows;

            for (int r = 0; r < Rows; r++)
            {
                int yStart = Math.Clamp((int)(r * cellH), 0, height - 1);
                int yEnd = Math.Clamp((int)((r + 1) * cellH), yStart + 1, height);
                int yStep = Math.Max(1, (yEnd - yStart) / 3);

                for (int c = 0; c < Columns; c++)
                {
                    int xStart = Math.Clamp((int)(c * cellW), 0, width - 1);
                    int xEnd = Math.Clamp((int)((c + 1) * cellW), xStart + 1, width);
                    int xStep = Math.Max(1, (xEnd - xStart) / 3);

                    long sumR = 0, sumG = 0, sumB = 0;
                    int samples = 0;

                    for (int y = yStart; y < yEnd; y += yStep)
                    {
                        byte* rowPtr = data + y * stride;
                        for (int x = xStart; x < xEnd; x += xStep)
                        {
                            int idx = x * 4;
                            sumB += rowPtr[idx];
                            sumG += rowPtr[idx + 1];
                            sumR += rowPtr[idx + 2];
                            samples++;
                        }
                    }

                    if (samples > 0)
                    {
                        Cells[r * Columns + c] = new RgbColor(
                            (byte)(sumR / samples),
                            (byte)(sumG / samples),
                            (byte)(sumB / samples));
                    }
                }
            }
        }

        public RgbColor SampleWithBlur(double u, double v, double blurRadius)
        {
            u = Math.Clamp(u, 0.0, 1.0);
            v = Math.Clamp(v, 0.0, 1.0);
            double rad = Math.Clamp(blurRadius, 0.03, 0.65);

            double centerC = u * (Columns - 1);
            double centerR = v * (Rows - 1);
            double radC = Math.Max(0.75, rad * Columns);
            double radR = Math.Max(0.75, rad * Rows);

            int minC = Math.Max(0, (int)Math.Floor(centerC - radC));
            int maxC = Math.Min(Columns - 1, (int)Math.Ceiling(centerC + radC));
            int minR = Math.Max(0, (int)Math.Floor(centerR - radR));
            int maxR = Math.Min(Rows - 1, (int)Math.Ceiling(centerR + radR));

            double sumR = 0, sumG = 0, sumB = 0, sumW = 0;
            for (int r = minR; r <= maxR; r++)
            {
                double dr = (r - centerR) / radR;
                for (int c = minC; c <= maxC; c++)
                {
                    double dc = (c - centerC) / radC;
                    double d2 = dr * dr + dc * dc;
                    if (d2 > 1.25) continue;

                    double w = Math.Max(0.05, 1.0 - d2 * 0.75);
                    RgbColor cell = Cells[r * Columns + c];
                    sumR += cell.R * w;
                    sumG += cell.G * w;
                    sumB += cell.B * w;
                    sumW += w;
                }
            }

            if (sumW <= 1e-6)
            {
                int ci = Math.Clamp((int)Math.Round(centerC), 0, Columns - 1);
                int ri = Math.Clamp((int)Math.Round(centerR), 0, Rows - 1);
                return Cells[ri * Columns + ci];
            }

            return new RgbColor(
                (byte)Math.Clamp((int)Math.Round(sumR / sumW), 0, 255),
                (byte)Math.Clamp((int)Math.Round(sumG / sumW), 0, 255),
                (byte)Math.Clamp((int)Math.Round(sumB / sumW), 0, 255));
        }
    }

    /// <summary>
    /// Mapuje kolory z wielu monitorów (Video Sync) oraz z efektów 1D (Audio / C# DIY) na wszystkie
    /// diody i kontrolery WLED rozmieszczone na Mapie Pokoju 2D.
    /// </summary>
    public static class RoomColorMapper
    {
        public static Dictionary<string, RgbColor[]> MapVideoSyncFrames(
            RoomCanvasConfig config,
            IReadOnlyList<ResolvedLedPoint> points,
            IReadOnlyDictionary<string, MonitorFrameGrid> monitorGrids,
            double saturationBoost = 1.0,
            int masterBrightnessPercent = 100)
        {
            var buffers = AllocateControllerBuffers(config);
            if (points.Count == 0 || monitorGrids.Count == 0)
            {
                return buffers;
            }

            var activeMonitors = new List<(RoomMonitorItem Monitor, MonitorFrameGrid Grid)>();
            var monitorsById = new Dictionary<string, (RoomMonitorItem Monitor, MonitorFrameGrid Grid)>(StringComparer.Ordinal);

            foreach (RoomMonitorItem mon in config.Monitors)
            {
                if (!mon.IsEnabled) continue;
                if (monitorGrids.TryGetValue(mon.Id, out MonitorFrameGrid? grid) ||
                    (!string.IsNullOrEmpty(mon.DeviceName) && monitorGrids.TryGetValue(mon.DeviceName, out grid)))
                {
                    var entry = (mon, grid);
                    activeMonitors.Add(entry);
                    monitorsById[mon.Id] = entry;
                }
            }

            if (activeMonitors.Count == 0)
            {
                return buffers;
            }

            double brightnessScale = Math.Clamp(masterBrightnessPercent, 0, 100) / 100.0;

            foreach (ResolvedLedPoint pt in points)
            {
                if (!buffers.TryGetValue(pt.ControllerId, out RgbColor[]? target) ||
                    pt.LedIndex < 0 || pt.LedIndex >= target.Length)
                {
                    continue;
                }

                (RoomMonitorItem Monitor, MonitorFrameGrid Grid) chosen;
                double dist;

                if (!string.IsNullOrEmpty(pt.PinnedMonitorId) &&
                    monitorsById.TryGetValue(pt.PinnedMonitorId, out var pinned))
                {
                    chosen = pinned;
                    dist = DistanceToMonitor(pt.X, pt.Y, pinned.Monitor);
                }
                else
                {
                    chosen = activeMonitors[0];
                    dist = DistanceToMonitor(pt.X, pt.Y, chosen.Monitor);
                    for (int i = 1; i < activeMonitors.Count; i++)
                    {
                        double d = DistanceToMonitor(pt.X, pt.Y, activeMonitors[i].Monitor);
                        if (d < dist)
                        {
                            dist = d;
                            chosen = activeMonitors[i];
                        }
                    }
                }

                RoomMonitorItem m = chosen.Monitor;
                double u = m.Width > 1e-5 ? Math.Clamp((pt.X - m.X) / m.Width, 0.0, 1.0) : 0.5;
                double v = m.Height > 1e-5 ? Math.Clamp((pt.Y - m.Y) / m.Height, 0.0, 1.0) : 0.5;

                double blurRadius = Math.Clamp(0.05 + pt.DepthBlur * 0.42 + dist * 0.50, 0.04, 0.60);
                RgbColor sampled = chosen.Grid.SampleWithBlur(u, v, blurRadius);
                target[pt.LedIndex] = ApplyColorAdjustments(sampled, saturationBoost, brightnessScale);
            }

            return buffers;
        }

        /// <summary>
        /// Mapuje jednowymiarowy pasek efektu (Audio Reactive / Custom C# Effects) na wspólną przestrzeń 2D pokoju.
        /// Dzięki temu fale, zorza i widmo płyną przez cały pokój zgodnie z pozycją X każdej diody na płótnie.
        /// </summary>
        public static Dictionary<string, RgbColor[]> MapSpatial2DEffectColors(
            RoomCanvasConfig config,
            IReadOnlyList<ResolvedLedPoint> points,
            ReadOnlySpan<RgbColor> sourceStrip)
        {
            var buffers = AllocateControllerBuffers(config);
            if (points.Count == 0 || sourceStrip.Length == 0)
            {
                return buffers;
            }

            int srcLen = sourceStrip.Length;
            foreach (ResolvedLedPoint pt in points)
            {
                if (!buffers.TryGetValue(pt.ControllerId, out RgbColor[]? target) ||
                    pt.LedIndex < 0 || pt.LedIndex >= target.Length)
                {
                    continue;
                }

                double pos = Math.Clamp(pt.X, 0.0, 1.0) * (srcLen - 1);
                int idx0 = (int)Math.Floor(pos);
                int idx1 = Math.Min(srcLen - 1, idx0 + 1);
                double frac = pos - idx0;

                RgbColor c0 = sourceStrip[idx0];
                RgbColor c1 = sourceStrip[idx1];
                target[pt.LedIndex] = new RgbColor(
                    (byte)Math.Round(c0.R + (c1.R - c0.R) * frac),
                    (byte)Math.Round(c0.G + (c1.G - c0.G) * frac),
                    (byte)Math.Round(c0.B + (c1.B - c0.B) * frac));
            }

            return buffers;
        }

        public static Dictionary<string, RgbColor[]> MapStaticColor(
            RoomCanvasConfig config,
            RgbColor color)
        {
            var buffers = AllocateControllerBuffers(config);
            foreach (var kv in buffers)
            {
                Array.Fill(kv.Value, color);
            }
            return buffers;
        }

        public static Dictionary<string, RgbColor[]> AllocateControllerBuffers(RoomCanvasConfig config)
        {
            var buffers = new Dictionary<string, RgbColor[]>(StringComparer.Ordinal);
            foreach (WledControllerItem ctrl in config.Controllers)
            {
                if (!ctrl.IsEnabled || ctrl.LedCount <= 0) continue;
                buffers[ctrl.Id] = new RgbColor[ctrl.LedCount];
            }
            return buffers;
        }

        private static double DistanceToMonitor(double px, double py, RoomMonitorItem m)
        {
            double dx = 0.0;
            if (px < m.X) dx = m.X - px;
            else if (px > m.X + m.Width) dx = px - (m.X + m.Width);

            double dy = 0.0;
            if (py < m.Y) dy = m.Y - py;
            else if (py > m.Y + m.Height) dy = py - (m.Y + m.Height);

            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static RgbColor ApplyColorAdjustments(RgbColor c, double saturationBoost, double brightnessScale)
        {
            double r = c.R;
            double g = c.G;
            double b = c.B;

            if (Math.Abs(saturationBoost - 1.0) > 0.01)
            {
                double luma = 0.299 * r + 0.587 * g + 0.114 * b;
                r = luma + (r - luma) * saturationBoost;
                g = luma + (g - luma) * saturationBoost;
                b = luma + (b - luma) * saturationBoost;
            }

            r *= brightnessScale;
            g *= brightnessScale;
            b *= brightnessScale;

            return new RgbColor(
                (byte)Math.Clamp((int)Math.Round(r), 0, 255),
                (byte)Math.Clamp((int)Math.Round(g), 0, 255),
                (byte)Math.Clamp((int)Math.Round(b), 0, 255));
        }
    }
}
