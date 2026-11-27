using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AmbilightEngine.Core.Hardware
{
    /// <summary>
    /// Wykrywa urządzenia WLED w sieci lokalnej przez mDNS / Zeroconf (_wled._tcp.local.)
    /// oraz opcjonalnie uzupełnia dane o urządzeniu przez HTTP /json/info.
    /// </summary>
    public sealed class WledMdnsDiscoveryService : IDisposable
    {
        private static readonly IPAddress MdnsMulticastAddress = IPAddress.Parse("224.0.0.251");
        private const int MdnsPort = 5353;

        private readonly HttpClient httpClient;
        private readonly bool ownsHttpClient;
        private bool disposed;

        public WledMdnsDiscoveryService(HttpClient? httpClient = null)
        {
            if (httpClient is not null)
            {
                this.httpClient = httpClient;
                ownsHttpClient = false;
            }
            else
            {
                this.httpClient = new HttpClient
                {
                    Timeout = TimeSpan.FromMilliseconds(1500)
                };
                ownsHttpClient = true;
            }
        }

        /// <summary>
        /// Skanuje sieć lokalną w poszukiwaniu urządzeń WLED rozgłaszających usługę _wled._tcp.local.
        /// </summary>
        public async Task<IReadOnlyList<WledDiscoveredDevice>> DiscoverAsync(
            TimeSpan? timeout = null,
            bool enrichViaHttpInfo = true,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(2800);
            if (effectiveTimeout < TimeSpan.FromMilliseconds(300))
            {
                effectiveTimeout = TimeSpan.FromMilliseconds(300);
            }

            var discoveredInstances = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var srvByInstance = new ConcurrentDictionary<string, (string Target, int Port)>(StringComparer.OrdinalIgnoreCase);
            var ipByHost = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var txtByInstance = new ConcurrentDictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var senderIpHints = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            List<IPAddress> localInterfaces = GetActiveIPv4Interfaces();
            if (localInterfaces.Count == 0)
            {
                localInterfaces.Add(IPAddress.Any);
            }

            byte[] ptrQueryUnicast = MdnsPacketCodec.BuildQuery(MdnsPacketCodec.WledServiceName, MdnsRecordType.PTR, requestUnicastResponse: true);
            byte[] ptrQueryMulticast = MdnsPacketCodec.BuildQuery(MdnsPacketCodec.WledServiceName, MdnsRecordType.PTR, requestUnicastResponse: false);
            var multicastEndpoint = new IPEndPoint(MdnsMulticastAddress, MdnsPort);

            using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            scanCts.CancelAfter(effectiveTimeout);

            var tasks = new List<Task>();

            // Nasłuch na gnieździe multicast 5353 (ReuseAddress), aby wyłapać urządzenia
            // odpowiadające wyłącznie na adres multicast 224.0.0.251:5353.
            tasks.Add(ListenMulticastAsync(localInterfaces, scanCts.Token, (packet, remoteIp) =>
                CollectRecords(packet, remoteIp, discoveredInstances, srvByInstance, ipByHost, txtByInstance, senderIpHints)));

            // Wysyłka zapytań i nasłuch unicast na każdym aktywnym interfejsie IPv4.
            foreach (IPAddress localIp in localInterfaces)
            {
                tasks.Add(QueryInterfaceAsync(
                    localIp,
                    multicastEndpoint,
                    ptrQueryUnicast,
                    ptrQueryMulticast,
                    scanCts.Token,
                    (packet, remoteIp) =>
                        CollectRecords(packet, remoteIp, discoveredInstances, srvByInstance, ipByHost, txtByInstance, senderIpHints)));
            }

            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Normalne zakończenie okna czasowego skanowania.
            }

            cancellationToken.ThrowIfCancellationRequested();

            List<WledDiscoveredDevice> devices = await CorrelateDevicesAsync(
                discoveredInstances,
                srvByInstance,
                ipByHost,
                txtByInstance,
                senderIpHints,
                cancellationToken);

            if (enrichViaHttpInfo && devices.Count > 0)
            {
                await Task.WhenAll(devices.Select(d => EnrichDeviceInfoAsync(d, cancellationToken)));
            }

            return devices
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.IpAddress, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static async Task ListenMulticastAsync(
            List<IPAddress> localInterfaces,
            CancellationToken ct,
            Action<byte[], IPAddress> onPacket)
        {
            UdpClient? listener = null;
            try
            {
                listener = new UdpClient();
                listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.ExclusiveAddressUse = false;
                listener.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));

                foreach (IPAddress localIp in localInterfaces)
                {
                    try
                    {
                        listener.JoinMulticastGroup(MdnsMulticastAddress, localIp);
                    }
                    catch
                    {
                        // Niektóre interfejsy wirtualne nie obsługują multicast — ignorujemy pojedynczy błąd.
                    }
                }

                while (!ct.IsCancellationRequested)
                {
                    UdpReceiveResult result = await listener.ReceiveAsync(ct);
                    onPacket(result.Buffer, result.RemoteEndPoint.Address);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[mDNS] Nasłuch multicast zakończony: {ex.Message}");
            }
            finally
            {
                listener?.Dispose();
            }
        }

        private static async Task QueryInterfaceAsync(
            IPAddress localIp,
            IPEndPoint multicastEndpoint,
            byte[] ptrQueryUnicast,
            byte[] ptrQueryMulticast,
            CancellationToken ct,
            Action<byte[], IPAddress> onPacket)
        {
            UdpClient? client = null;
            Task? resendTask = null;
            using var resendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                client = new UdpClient(new IPEndPoint(localIp, 0));
                client.MulticastLoopback = true;

                // Pierwsza seria zapytań (unicast + multicast)
                await client.SendAsync(ptrQueryUnicast, ptrQueryUnicast.Length, multicastEndpoint).ConfigureAwait(false);
                await client.SendAsync(ptrQueryMulticast, ptrQueryMulticast.Length, multicastEndpoint).ConfigureAwait(false);

                // Powtórzenie obu zapytań po 750 ms na wypadek utraty pakietu UDP
                UdpClient capturedClient = client;
                CancellationToken resendToken = resendCts.Token;
                resendTask = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(750, resendToken).ConfigureAwait(false);
                        await capturedClient.SendAsync(ptrQueryUnicast, ptrQueryUnicast.Length, multicastEndpoint).ConfigureAwait(false);
                        await capturedClient.SendAsync(ptrQueryMulticast, ptrQueryMulticast.Length, multicastEndpoint).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }, CancellationToken.None);

                while (!ct.IsCancellationRequested)
                {
                    UdpReceiveResult result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                    onPacket(result.Buffer, result.RemoteEndPoint.Address);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[mDNS] Zapytanie na interfejsie {localIp}: {ex.Message}");
            }
            finally
            {
                resendCts.Cancel();
                if (resendTask is not null)
                {
                    try
                    {
                        await resendTask.ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                client?.Dispose();
            }
        }

        internal static void CollectRecords(
            ReadOnlySpan<byte> packet,
            IPAddress remoteIp,
            ConcurrentDictionary<string, string> discoveredInstances,
            ConcurrentDictionary<string, (string Target, int Port)> srvByInstance,
            ConcurrentDictionary<string, string> ipByHost,
            ConcurrentDictionary<string, Dictionary<string, string>> txtByInstance,
            ConcurrentDictionary<string, string> senderIpHints)
        {
            List<MdnsResourceRecord> records = MdnsPacketCodec.ParseResponse(packet);
            if (records.Count == 0)
            {
                return;
            }

            string remoteIpStr = remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4().ToString() : remoteIp.ToString();

            foreach (MdnsResourceRecord rec in records)
            {
                switch ((MdnsRecordType)rec.Type)
                {
                    case MdnsRecordType.PTR:
                        if (rec.Name.Equals(MdnsPacketCodec.WledServiceName, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(rec.TargetName))
                        {
                            discoveredInstances[rec.TargetName] = MdnsPacketCodec.ExtractInstanceName(rec.TargetName);
                            senderIpHints.TryAdd(rec.TargetName, remoteIpStr);
                        }
                        break;

                    case MdnsRecordType.SRV:
                        if (!string.IsNullOrWhiteSpace(rec.TargetName) &&
                            rec.Name.Contains("_wled._tcp", StringComparison.OrdinalIgnoreCase))
                        {
                            srvByInstance[rec.Name] = (rec.TargetName, rec.Port > 0 ? rec.Port : 80);
                            discoveredInstances.TryAdd(rec.Name, MdnsPacketCodec.ExtractInstanceName(rec.Name));
                            senderIpHints.TryAdd(rec.Name, remoteIpStr);
                        }
                        break;

                    case MdnsRecordType.A:
                        if (rec.IPv4Address is not null && !string.IsNullOrWhiteSpace(rec.Name))
                        {
                            ipByHost[rec.Name] = rec.IPv4Address.ToString();
                        }
                        break;

                    case MdnsRecordType.TXT:
                        if (rec.TxtEntries is not null &&
                            rec.Name.Contains("_wled._tcp", StringComparison.OrdinalIgnoreCase))
                        {
                            txtByInstance[rec.Name] = rec.TxtEntries;
                        }
                        break;
                }
            }
        }

        private static async Task<List<WledDiscoveredDevice>> CorrelateDevicesAsync(
            ConcurrentDictionary<string, string> discoveredInstances,
            ConcurrentDictionary<string, (string Target, int Port)> srvByInstance,
            ConcurrentDictionary<string, string> ipByHost,
            ConcurrentDictionary<string, Dictionary<string, string>> txtByInstance,
            ConcurrentDictionary<string, string> senderIpHints,
            CancellationToken ct)
        {
            var byIp = new Dictionary<string, WledDiscoveredDevice>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, string> kvp in discoveredInstances)
            {
                string fullInstance = kvp.Key;
                string instanceName = kvp.Value;

                string hostName = string.Empty;
                int port = 80;
                if (srvByInstance.TryGetValue(fullInstance, out var srv))
                {
                    hostName = srv.Target;
                    port = srv.Port;
                }

                string? ip = null;
                if (!string.IsNullOrWhiteSpace(hostName) && ipByHost.TryGetValue(hostName, out string? mappedIp))
                {
                    ip = mappedIp;
                }

                // Fallback: systemowe rozwiązywanie nazwy .local (Windows obsługuje mDNS w Dns.GetHostAddressesAsync)
                if (string.IsNullOrWhiteSpace(ip) && !string.IsNullOrWhiteSpace(hostName))
                {
                    ip = await TryResolveHostIPv4Async(hostName, ct);
                }

                // Ostateczny fallback: adres źródłowy pakietu UDP z urządzeniem
                if (string.IsNullOrWhiteSpace(ip) && senderIpHints.TryGetValue(fullInstance, out string? hintIp))
                {
                    ip = hintIp;
                }

                if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip, out IPAddress? parsedIp) ||
                    parsedIp.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                string mac = string.Empty;
                if (txtByInstance.TryGetValue(fullInstance, out var txt) &&
                    txt.TryGetValue("mac", out string? macVal))
                {
                    mac = macVal;
                }

                if (!byIp.ContainsKey(ip))
                {
                    byIp[ip] = new WledDiscoveredDevice
                    {
                        Name = string.IsNullOrWhiteSpace(instanceName) ? ip : instanceName,
                        IpAddress = ip,
                        HostName = hostName,
                        Port = port,
                        MacAddress = mac
                    };
                }
            }

            return byIp.Values.ToList();
        }

        private static async Task<string?> TryResolveHostIPv4Async(string hostName, CancellationToken ct)
        {
            try
            {
                using var resolveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                resolveCts.CancelAfter(600);
                IPAddress[] addresses = await Dns.GetHostAddressesAsync(hostName, resolveCts.Token);
                IPAddress? v4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                return v4?.ToString();
            }
            catch
            {
                return null;
            }
        }

        private async Task EnrichDeviceInfoAsync(WledDiscoveredDevice device, CancellationToken ct)
        {
            try
            {
                string url = device.Port == 80
                    ? $"http://{device.IpAddress}/json/info"
                    : $"http://{device.IpAddress}:{device.Port}/json/info";

                using HttpResponseMessage response = await httpClient.GetAsync(url, ct);
                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                string json = await response.Content.ReadAsStringAsync(ct);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
                {
                    string? name = nameEl.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        device.Name = name;
                    }
                }

                if (root.TryGetProperty("ver", out JsonElement verEl) && verEl.ValueKind == JsonValueKind.String)
                {
                    device.Version = verEl.GetString()?.Trim() ?? string.Empty;
                }

                if (root.TryGetProperty("mac", out JsonElement macEl) && macEl.ValueKind == JsonValueKind.String)
                {
                    device.MacAddress = macEl.GetString()?.Trim() ?? device.MacAddress;
                }

                if (root.TryGetProperty("leds", out JsonElement ledsEl) &&
                    ledsEl.ValueKind == JsonValueKind.Object &&
                    ledsEl.TryGetProperty("count", out JsonElement countEl) &&
                    countEl.TryGetInt32(out int count))
                {
                    device.LedCount = count;
                }
            }
            catch
            {
                // Wzbogacenie przez HTTP /json/info jest opcjonalne — pozostawiamy dane z mDNS.
            }
        }

        private static List<IPAddress> GetActiveIPv4Interfaces()
        {
            var result = new List<IPAddress>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    {
                        continue;
                    }

                    foreach (UnicastIPAddressInformation addr in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(addr.Address))
                        {
                            result.Add(addr.Address);
                        }
                    }
                }
            }
            catch
            {
            }

            return result;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (ownsHttpClient)
            {
                httpClient.Dispose();
            }
        }
    }
}
