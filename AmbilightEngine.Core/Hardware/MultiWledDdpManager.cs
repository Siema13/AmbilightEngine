using System;
using System.Collections.Generic;
using System.Net;
using AmbilightEngine.Core.Models;
using AmbilightEngine.Core.Processing;

namespace AmbilightEngine.Core.Hardware
{
    /// <summary>
    /// Zarządza pulą nadajników DDP dla wielu kontrolerów WLED / ESP w pokoju.
    /// Skaluje jasność niezależnie per kontroler i obsługuje wyciszenie (IsEnabled = false).
    /// </summary>
    public sealed class MultiWledDdpManager : IDisposable
    {
        private sealed class ControllerEntry
        {
            public string IpAddress { get; set; } = string.Empty;
            public int LedCount { get; set; }
            public int BrightnessPercent { get; set; } = 100;
            public bool IsEnabled { get; set; } = true;
            public WledDdpNetworkSender? Sender { get; set; }
            public RgbColor[] ScaledBuffer { get; set; } = Array.Empty<RgbColor>();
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

                    if (entry.ScaledBuffer.Length != ledCount)
                    {
                        entry.ScaledBuffer = new RgbColor[ledCount];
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

                // Usuń kontrolery, których już nie ma na liście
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

                    int len = Math.Min(raw.Length, entry.ScaledBuffer.Length);
                    if (entry.BrightnessPercent >= 100)
                    {
                        entry.Sender.SendFrame(raw.AsSpan(0, len));
                    }
                    else
                    {
                        double scale = entry.BrightnessPercent / 100.0;
                        for (int i = 0; i < len; i++)
                        {
                            entry.ScaledBuffer[i] = new RgbColor(
                                (byte)Math.Round(raw[i].R * scale),
                                (byte)Math.Round(raw[i].G * scale),
                                (byte)Math.Round(raw[i].B * scale));
                        }
                        entry.Sender.SendFrame(entry.ScaledBuffer.AsSpan(0, len));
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
                    Array.Clear(entry.ScaledBuffer);
                    entry.Sender.SendFrame(entry.ScaledBuffer);
                }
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
