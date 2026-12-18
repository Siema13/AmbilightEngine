using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Hardware
{
    /// <summary>
    /// Zarządza pulą nadajników DDP dla wielu kontrolerów WLED / ESP w pokoju.
    /// Obsługuje różne rodzaje taśm (WS2812B, WS2814 RGBW 24V, SK6812 RGBW, WS2811, WS2815, APA102),
    /// natywne DDP RGBW, kolejność kanałów, korektę gammy oraz niezależną jasność per kontroler.
    /// </summary>
    public sealed class MultiWledDdpManager : IDisposable
    {
        private sealed class ControllerEntry
        {
            public string IpAddress { get; set; } = string.Empty;
            public int LedCount { get; set; }
            public int BrightnessPercent { get; set; } = 100;
            public bool IsEnabled { get; set; } = true;
            public LedChipType ChipType { get; set; } = LedChipType.Ws2812bRgb;
            public RgbwProtocolMode ProtocolMode { get; set; } = RgbwProtocolMode.AutoFromChip;
            public LedColorOrderOverride ColorOrder { get; set; } = LedColorOrderOverride.WledDefault;
            public int WhiteChannelStrengthPercent { get; set; } = 85;
            public double GammaCorrection { get; set; } = 1.0;

            public WledDdpNetworkSender? Sender { get; set; }
            public RgbColor[] RgbBuffer { get; set; } = Array.Empty<RgbColor>();
            public RgbwColor[] RgbwBuffer { get; set; } = Array.Empty<RgbwColor>();
        }

        private readonly object syncLock = new();
        private readonly Dictionary<string, ControllerEntry> entries = new(StringComparer.Ordinal);
        private bool disposed;

        public void SyncControllers(IReadOnlyList<WledControllerItem> controllers)
        {
            lock (syncLock)
            {
                if (disposed) return;

                var activeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (WledControllerItem ctrl in controllers)
                {
                    if (string.IsNullOrWhiteSpace(ctrl.Id)) continue;
                    activeIds.Add(ctrl.Id);

                    int ledCount = Math.Max(1, ctrl.LedCount);
                    string ip = (ctrl.IpAddress ?? string.Empty).Trim();
                    bool validIp = IPAddress.TryParse(ip, out _);

                    if (!entries.TryGetValue(ctrl.Id, out ControllerEntry? entry))
                    {
                        entry = new ControllerEntry();
                        entries[ctrl.Id] = entry;
                    }

                    bool needsReconnect = !string.Equals(entry.IpAddress, ip, StringComparison.OrdinalIgnoreCase);
                    entry.IpAddress = ip;
                    entry.LedCount = ledCount;
                    entry.BrightnessPercent = Math.Clamp(ctrl.BrightnessPercent, 0, 100);
                    entry.IsEnabled = ctrl.IsEnabled;
                    entry.ChipType = ctrl.ChipType;
                    entry.ProtocolMode = ctrl.ProtocolMode;
                    entry.ColorOrder = ctrl.ColorOrder;
                    entry.WhiteChannelStrengthPercent = Math.Clamp(ctrl.WhiteChannelStrengthPercent, 0, 100);
                    entry.GammaCorrection = Math.Clamp(ctrl.GammaCorrection, 0.4, 3.0);

                    if (entry.RgbBuffer.Length != ledCount)
                    {
                        entry.RgbBuffer = new RgbColor[ledCount];
                        entry.RgbwBuffer = new RgbwColor[ledCount];
                    }

                    if (!ctrl.IsEnabled || !validIp)
                    {
                        entry.Sender?.Dispose();
                        entry.Sender = null;
                        continue;
                    }

                    if (needsReconnect || entry.Sender is null)
                    {
                        entry.Sender?.Dispose();
                        try
                        {
                            var sender = new WledDdpNetworkSender(ip, ledCount);
                            sender.Open();
                            entry.Sender = sender;
                        }
                        catch
                        {
                            entry.Sender = null;
                        }
                    }
                    else if (entry.Sender.LedCount != ledCount)
                    {
                        entry.Sender.Reconfigure(ledCount);
                    }
                }

                var toRemove = new List<string>();
                foreach (string existingId in entries.Keys)
                {
                    if (!activeIds.Contains(existingId))
                    {
                        toRemove.Add(existingId);
                    }
                }

                foreach (string id in toRemove)
                {
                    entries[id].Sender?.Dispose();
                    entries.Remove(id);
                }
            }
        }

        public void SendAllFrames(IReadOnlyDictionary<string, RgbColor[]> controllerFrames)
        {
            lock (syncLock)
            {
                if (disposed) return;

                foreach (var kv in entries)
                {
                    ControllerEntry entry = kv.Value;
                    if (!entry.IsEnabled || entry.Sender is null) continue;
                    if (!controllerFrames.TryGetValue(kv.Key, out RgbColor[]? raw) || raw.Length == 0) continue;

                    int len = Math.Min(raw.Length, entry.RgbBuffer.Length);
                    double bScale = entry.BrightnessPercent / 100.0;

                    if (LedStripColorConverter.ShouldSendNativeRgbw(entry.ChipType, entry.ProtocolMode))
                    {
                        for (int i = 0; i < len; i++)
                        {
                            entry.RgbwBuffer[i] = LedStripColorConverter.ConvertToRgbw(
                                raw[i],
                                entry.ChipType,
                                bScale,
                                entry.GammaCorrection,
                                entry.WhiteChannelStrengthPercent,
                                entry.ColorOrder);
                        }
                        entry.Sender.SendFrameRgbw(entry.RgbwBuffer.AsSpan(0, len));
                    }
                    else
                    {
                        for (int i = 0; i < len; i++)
                        {
                            entry.RgbBuffer[i] = LedStripColorConverter.ConvertToRgb(
                                raw[i],
                                bScale,
                                entry.GammaCorrection,
                                entry.ColorOrder);
                        }
                        entry.Sender.SendFrame(entry.RgbBuffer.AsSpan(0, len));
                    }
                }
            }
        }

        public void SendBlackoutAll()
        {
            lock (syncLock)
            {
                if (disposed) return;

                foreach (ControllerEntry entry in entries.Values)
                {
                    if (!entry.IsEnabled || entry.Sender is null) continue;
                    if (LedStripColorConverter.ShouldSendNativeRgbw(entry.ChipType, entry.ProtocolMode))
                    {
                        Array.Clear(entry.RgbwBuffer);
                        entry.Sender.SendFrameRgbw(entry.RgbwBuffer);
                    }
                    else
                    {
                        Array.Clear(entry.RgbBuffer);
                        entry.Sender.SendFrame(entry.RgbBuffer);
                    }
                }
            }
        }

        /// <summary>
        /// Zwalnia tryb realtime ({"live":false}) na wszystkich aktywnych dodatkowych sterownikach WLED,
        /// aby mogły natychmiast przejść na własny preset/efekt WLED (np. przy uśpieniu lub blokadzie ekranu).
        /// </summary>
        public async Task ReleaseRealtimeAllAsync(CancellationToken cancellationToken = default)
        {
            List<WledDdpNetworkSender> senders = new();
            lock (syncLock)
            {
                if (disposed) return;
                foreach (ControllerEntry entry in entries.Values)
                {
                    if (entry.IsEnabled && entry.Sender is not null)
                    {
                        senders.Add(entry.Sender);
                    }
                }
            }

            if (senders.Count == 0) return;

            var tasks = new List<Task>(senders.Count);
            foreach (WledDdpNetworkSender sender in senders)
            {
                tasks.Add(ReleaseSingleSafeAsync(sender, cancellationToken));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort.
            }
        }

        private static async Task ReleaseSingleSafeAsync(WledDdpNetworkSender sender, CancellationToken ct)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
                await sender.SetLiveOverrideAsync(false, timeoutCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort: niedostępny kontroler nie może blokować pozostałych.
            }
        }

        public void Dispose()
        {
            lock (syncLock)
            {
                if (disposed) return;
                disposed = true;
                foreach (ControllerEntry entry in entries.Values)
                {
                    entry.Sender?.Dispose();
                }
                entries.Clear();
            }
        }
    }
}
