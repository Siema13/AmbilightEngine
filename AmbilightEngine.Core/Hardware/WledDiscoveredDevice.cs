using System;

namespace AmbilightEngine.Core.Hardware
{
    /// <summary>
    /// Urządzenie WLED wykryte w sieci lokalnej przez mDNS (_wled._tcp.local.).
    /// </summary>
    public sealed class WledDiscoveredDevice
    {
        public string Name { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public string HostName { get; set; } = string.Empty;
        public int Port { get; set; } = 80;
        public string Version { get; set; } = string.Empty;
        public int? LedCount { get; set; }
        public string MacAddress { get; set; } = string.Empty;

        public string DisplayTitle =>
            string.IsNullOrWhiteSpace(Name) ? IpAddress : $"{Name} ({IpAddress})";

        public string DisplayDetails
        {
            get
            {
                string ver = string.IsNullOrWhiteSpace(Version) ? string.Empty : $"WLED {Version}";
                string leds = LedCount.HasValue && LedCount.Value > 0 ? $"{LedCount.Value} LED" : string.Empty;
                string host = string.IsNullOrWhiteSpace(HostName) ? string.Empty : HostName;

                if (!string.IsNullOrEmpty(ver) && !string.IsNullOrEmpty(leds))
                {
                    return $"{ver} • {leds}";
                }

                if (!string.IsNullOrEmpty(ver))
                {
                    return ver;
                }

                if (!string.IsNullOrEmpty(leds))
                {
                    return leds;
                }

                return string.IsNullOrEmpty(host) ? $"Port {Port}" : host;
            }
        }

        public override string ToString() => DisplayTitle;
    }
}
