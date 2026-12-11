using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AmbilightEngine.Core.Processing;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace AmbilightEngine.Core.Hardware
{
    public sealed class WledDdpNetworkSender : IOutputDevice
    {
        private const int MaxLedsPerPacket = 480;

        private readonly IPEndPoint endPoint;
        private readonly string httpBaseUrl;
        private readonly string effectsListUrl;
        private readonly string palettesListUrl;
        private readonly string fxDataUrl;
        private readonly HttpClient httpClient;

        private readonly SemaphoreSlim effectRequestGate = new(1, 1);
        private readonly object sendLock = new();
        private CancellationTokenSource? latestEffectCts;

        private UdpClient? udpClient;
        private byte[] packetBuffer = Array.Empty<byte>();
        private int currentLedCount;
        private bool isDisposed;

        public bool IsConnected => udpClient != null;

        public int LedCount => currentLedCount;

        public WledDdpNetworkSender(string ipAddress, int initialLedCount)
        {
            if (string.IsNullOrWhiteSpace(ipAddress) || !IPAddress.TryParse(ipAddress, out IPAddress? ip))
                throw new ArgumentException("Nieprawidłowy adres IP ESP32/WLED.");

            endPoint = new IPEndPoint(ip, 4048);
            httpBaseUrl = $"http://{ipAddress}/json/state";
            effectsListUrl = $"http://{ipAddress}/json/eff";
            palettesListUrl = $"http://{ipAddress}/json/pal";
            fxDataUrl = $"http://{ipAddress}/json/fxdata";

            var handler = new HttpClientHandler
            {
                MaxConnectionsPerServer = 4
            };

            httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(800)
            };
            httpClient.DefaultRequestHeaders.ConnectionClose = true;

            Reconfigure(initialLedCount);
        }

        public void Reconfigure(int newLedCount)
        {
            if (newLedCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(newLedCount));

            lock (sendLock)
            {
                currentLedCount = newLedCount;

                int maxBufferSize = 10 + (MaxLedsPerPacket * 3);
                packetBuffer = new byte[maxBufferSize];

                packetBuffer[0] = 0x41;
                packetBuffer[1] = 0x00;
                packetBuffer[2] = 0x01;
                packetBuffer[3] = 0x01;
            }
        }

        public void Open()
        {
            if (IsConnected) return;

            try
            {
                udpClient = new UdpClient();
                udpClient.DontFragment = true;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Nie udało się otworzyć gniazda UDP.", ex);
            }

            bool success = TrySetWledPowerState(true);
            if (!success)
            {
                Thread.Sleep(300);
                TrySetWledPowerState(true);
            }
        }

        public void Close()
        {
            if (!IsConnected) return;

            try
            {
                ClearLeds();
                Thread.Sleep(30);
                ClearLeds();

                TrySetWledPowerState(false);
            }
            finally
            {
                lock (sendLock)
                {
                    udpClient?.Close();
                    udpClient?.Dispose();
                    udpClient = null;
                }
            }
        }

        public void SendFrame(ReadOnlySpan<RgbColor> colors)
        {
            lock (sendLock)
            {
                if (udpClient is null) return;

                int totalLedsToSend = Math.Min(colors.Length, currentLedCount);
                int ledsProcessed = 0;

                while (ledsProcessed < totalLedsToSend)
                {
                    int ledsInThisChunk = Math.Min(MaxLedsPerPacket, totalLedsToSend - ledsProcessed);
                    bool isLastChunk = ledsProcessed + ledsInThisChunk >= totalLedsToSend;
                    int dataLengthInBytes = ledsInThisChunk * 3;
                    int byteOffset = ledsProcessed * 3;

                    // Flaga PUSH (0x01) tylko w ostatnim pakiecie klatki -> atomowe odświeżenie >480 LED bez tearingu.
                    packetBuffer[0] = isLastChunk ? (byte)0x41 : (byte)0x40;
                    packetBuffer[2] = 0x01; // DDP RGB 8-bit
                    packetBuffer[4] = (byte)((byteOffset >> 24) & 0xFF);
                    packetBuffer[5] = (byte)((byteOffset >> 16) & 0xFF);
                    packetBuffer[6] = (byte)((byteOffset >> 8) & 0xFF);
                    packetBuffer[7] = (byte)(byteOffset & 0xFF);

                    packetBuffer[8] = (byte)((dataLengthInBytes >> 8) & 0xFF);
                    packetBuffer[9] = (byte)(dataLengthInBytes & 0xFF);

                    int bufferIndex = 10;
                    for (int i = 0; i < ledsInThisChunk; i++)
                    {
                        RgbColor c = colors[ledsProcessed + i];
                        packetBuffer[bufferIndex++] = c.R;
                        packetBuffer[bufferIndex++] = c.G;
                        packetBuffer[bufferIndex++] = c.B;
                    }

                    try
                    {
                        udpClient.Send(packetBuffer, 10 + dataLengthInBytes, endPoint);
                    }
                    catch (SocketException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    ledsProcessed += ledsInThisChunk;
                }
            }
        }

        /// <summary>
        /// Wysyła klatkę w natywnym formacie DDP RGBW (4 bajty/piksel, dataType 0x1B) dla taśm
        /// adresowalnych 4-kanałowych takich jak WS2814 24V RGBW czy SK6812 RGBW.
        /// </summary>
        public void SendFrameRgbw(ReadOnlySpan<RgbwColor> colors)
        {
            const int MaxRgbwLedsPerPacket = 360; // 360 * 4 = 1440 B (mieści się w 1450 B buforze MTU)
            lock (sendLock)
            {
                if (udpClient is null) return;

                int totalLedsToSend = Math.Min(colors.Length, currentLedCount);
                int ledsProcessed = 0;

                while (ledsProcessed < totalLedsToSend)
                {
                    int ledsInThisChunk = Math.Min(MaxRgbwLedsPerPacket, totalLedsToSend - ledsProcessed);
                    bool isLastChunk = ledsProcessed + ledsInThisChunk >= totalLedsToSend;
                    int dataLengthInBytes = ledsInThisChunk * 4;
                    int byteOffset = ledsProcessed * 4;

                    packetBuffer[0] = isLastChunk ? (byte)0x41 : (byte)0x40;
                    packetBuffer[2] = 0x1B; // DDP RGBW (4 kanały x 8-bit)
                    packetBuffer[4] = (byte)((byteOffset >> 24) & 0xFF);
                    packetBuffer[5] = (byte)((byteOffset >> 16) & 0xFF);
                    packetBuffer[6] = (byte)((byteOffset >> 8) & 0xFF);
                    packetBuffer[7] = (byte)(byteOffset & 0xFF);

                    packetBuffer[8] = (byte)((dataLengthInBytes >> 8) & 0xFF);
                    packetBuffer[9] = (byte)(dataLengthInBytes & 0xFF);

                    int bufferIndex = 10;
                    for (int i = 0; i < ledsInThisChunk; i++)
                    {
                        RgbwColor c = colors[ledsProcessed + i];
                        packetBuffer[bufferIndex++] = c.R;
                        packetBuffer[bufferIndex++] = c.G;
                        packetBuffer[bufferIndex++] = c.B;
                        packetBuffer[bufferIndex++] = c.W;
                    }

                    try
                    {
                        udpClient.Send(packetBuffer, 10 + dataLengthInBytes, endPoint);
                    }
                    catch (SocketException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    ledsProcessed += ledsInThisChunk;
                }
            }
        }

        private void ClearLeds()
        {
            var blackFrame = new RgbColor[currentLedCount];
            SendFrame(blackFrame);
        }

        private bool TrySetWledPowerState(bool turnOn)
        {
            try
            {
                string json = turnOn
                    ? "{\"on\":true,\"transition\":1}"
                    : "{\"on\":false,\"transition\":1}";

                using var requestMessage = new HttpRequestMessage(HttpMethod.Post, httpBaseUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                requestMessage.Headers.ConnectionClose = true;

                using var response = httpClient.SendAsync(requestMessage).GetAwaiter().GetResult();

                bool isSuccess = response.IsSuccessStatusCode;

                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: ustawiono zasilanie na {turnOn}, status HTTP: {(int)response.StatusCode}, sukces: {isSuccess}");

                return isSuccess;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: nie udało się ustawić zasilania na {turnOn} - {ex.Message}");
                return false;
            }
        }

        public async Task<List<string>> GetAvailableEffectsAsync()
        {
            var effects = new List<string>();

            try
            {
                using var requestMessage = new HttpRequestMessage(HttpMethod.Get, effectsListUrl);
                requestMessage.Headers.ConnectionClose = true;

                using var response = await httpClient.SendAsync(requestMessage);

                if (!response.IsSuccessStatusCode)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DIAG] WLED JSON API: nie udało się pobrać listy efektów, status HTTP: {(int)response.StatusCode}");
                    return effects;
                }

                string json = await response.Content.ReadAsStringAsync();
                using JsonDocument doc = JsonDocument.Parse(json);

                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    effects.Add(item.GetString() ?? string.Empty);
                }

                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: pobrano {effects.Count} efektów z urządzenia.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: błąd podczas pobierania listy efektów - {ex.Message}");
            }

            return effects;
        }

        public async Task<List<string>> GetAvailablePalettesAsync()
        {
            var palettes = new List<string>();

            try
            {
                using var requestMessage = new HttpRequestMessage(HttpMethod.Get, palettesListUrl);
                requestMessage.Headers.ConnectionClose = true;

                using var response = await httpClient.SendAsync(requestMessage);

                if (!response.IsSuccessStatusCode)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DIAG] WLED JSON API: nie udało się pobrać listy palet, status HTTP: {(int)response.StatusCode}");
                    return palettes;
                }

                string json = await response.Content.ReadAsStringAsync();
                using JsonDocument doc = JsonDocument.Parse(json);

                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    palettes.Add(item.GetString() ?? string.Empty);
                }

                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: pobrano {palettes.Count} palet z urządzenia.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: błąd podczas pobierania listy palet - {ex.Message}");
            }

            return palettes;
        }

        public async Task<List<WledEffectMetadata>> GetEffectMetadataAsync()
        {
            var metadata = new List<WledEffectMetadata>();

            try
            {
                using var requestMessage = new HttpRequestMessage(HttpMethod.Get, fxDataUrl);
                requestMessage.Headers.ConnectionClose = true;

                using var response = await httpClient.SendAsync(requestMessage);

                if (!response.IsSuccessStatusCode)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DIAG] WLED JSON API: nie udało się pobrać metadanych efektów, status HTTP: {(int)response.StatusCode}");
                    return metadata;
                }

                string json = await response.Content.ReadAsStringAsync();
                using JsonDocument doc = JsonDocument.Parse(json);

                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    string raw = item.GetString() ?? string.Empty;
                    metadata.Add(WledEffectMetadataParser.Parse(raw));
                }

                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: pobrano metadane dla {metadata.Count} efektów.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: błąd podczas pobierania metadanych efektów - {ex.Message}");
            }

            return metadata;
        }

        public async Task<bool> SetEffectAsync(
            int fxId,
            int speed = 128,
            int intensity = 128,
            int paletteId = 0,
            (byte R, byte G, byte B)? primaryColor = null,
            (byte R, byte G, byte B)? secondaryColor = null,
            int? brightness = null,
            int? custom1 = null,
            int? custom2 = null,
            int? custom3 = null,
            bool? check1 = null,
            bool? check2 = null,
            bool? check3 = null,
            CancellationToken cancellationToken = default)
        {
            var previousCts = latestEffectCts;
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            latestEffectCts = linkedCts;

            try { previousCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { previousCts?.Dispose(); } catch (ObjectDisposedException) { }

            try
            {
                await effectRequestGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine("[DIAG] WLED JSON API: żądanie efektu anulowane (nowsze żądanie w drodze).");
                return false;
            }

            try
            {
                if (linkedCts.IsCancellationRequested)
                {
                    System.Diagnostics.Debug.WriteLine("[DIAG] WLED JSON API: żądanie efektu anulowane (nowsze żądanie w drodze).");
                    return false;
                }

                var color1 = primaryColor ?? (255, 255, 255);
                var color2 = secondaryColor ?? (0, 0, 0);

                var segPayload = new Dictionary<string, object>
                {
                    ["id"] = 0,
                    ["fx"] = fxId,
                    ["sx"] = speed,
                    ["ix"] = intensity,
                    ["pal"] = paletteId,
                    ["col"] = new[]
                    {
                        new[] { (int)color1.R, (int)color1.G, (int)color1.B },
                        new[] { (int)color2.R, (int)color2.G, (int)color2.B },
                        new[] { 0, 0, 0 }
                    }
                };

                if (custom1.HasValue) segPayload["c1"] = custom1.Value;
                if (custom2.HasValue) segPayload["c2"] = custom2.Value;
                if (custom3.HasValue) segPayload["c3"] = custom3.Value;
                if (check1.HasValue) segPayload["o1"] = check1.Value;
                if (check2.HasValue) segPayload["o2"] = check2.Value;
                if (check3.HasValue) segPayload["o3"] = check3.Value;

                var rootPayload = new Dictionary<string, object>
                {
                    ["on"] = true,
                    ["lor"] = 1, // Wymusza natychmiastowe przejęcie kontroli z powrotem od sesji
                                 // DDP/realtime, niezależnie od ustawionego w WLED Sync/Realtime timeout.
                    ["transition"] = 0,
                    ["seg"] = new[] { segPayload }
                };

                if (brightness.HasValue)
                {
                    rootPayload["bri"] = brightness.Value;
                }

                string json = JsonSerializer.Serialize(rootPayload);

                using var requestMessage = new HttpRequestMessage(HttpMethod.Post, httpBaseUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                requestMessage.Headers.ConnectionClose = true;

                using var response = await httpClient.SendAsync(requestMessage, linkedCts.Token);

                bool isSuccess = response.IsSuccessStatusCode;

                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: ustawiono efekt fx={fxId} pal={paletteId} bri={brightness}, payload={json}, status HTTP: {(int)response.StatusCode}, sukces: {isSuccess}");

                return isSuccess;
            }
            catch (OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine("[DIAG] WLED JSON API: żądanie efektu anulowane (nowsze żądanie w drodze).");
                return false;
            }
            catch (ObjectDisposedException)
            {
                System.Diagnostics.Debug.WriteLine("[DIAG] WLED JSON API: żądanie efektu anulowane (token zdysponowany przez nowsze żądanie).");
                return false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: nie udało się ustawić efektu fx={fxId} - {ex.Message}");
                return false;
            }
            finally
            {
                effectRequestGate.Release();
            }
        }

        public async Task<bool> DisableRealtimeOverrideAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                const string json = "{\"lor\":0}";

                using var requestMessage = new HttpRequestMessage(HttpMethod.Post, httpBaseUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                requestMessage.Headers.ConnectionClose = true;

                using var response = await httpClient.SendAsync(requestMessage, cancellationToken);

                bool isSuccess = response.IsSuccessStatusCode;
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: wyłączono realtime override, status HTTP: {(int)response.StatusCode}, sukces: {isSuccess}");

                return isSuccess;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: nie udało się wyłączyć realtime override - {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SetPowerAsync(bool on, CancellationToken cancellationToken = default)
        {
            try
            {
                string json = on ? "{\"on\":true}" : "{\"on\":false}";
                using var requestMessage = new HttpRequestMessage(HttpMethod.Post, httpBaseUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                requestMessage.Headers.ConnectionClose = true;

                using var response = await httpClient.SendAsync(requestMessage, cancellationToken);
                return response.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        // NOWOŚĆ: ustawia trwałą sesję "live" WLED przez JSON API (pole "live" w /json/state).
        // W przeciwieństwie do samego strumienia DDP, ten stan NIE zależy od skonfigurowanego
        // w WLED "Realtime timeout" - urządzenie zostaje w trybie realtime bezwarunkowo, dopóki
        // nie otrzyma {"live":false}. Rozwiązuje to problem powrotu do natywnego efektu WLED
        // przy dłuższych przerwach w dostarczaniu klatek z Windows Graphics Capture (np. gdy
        // obraz na ekranie jest całkowicie statyczny i WGC nie generuje nowych ramek) -
        // niezależnie od tego, jak wysoki jest ustawiony w WLED Realtime timeout.
        public async Task<bool> SetLiveOverrideAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            try
            {
                string json = enabled ? "{\"live\":true}" : "{\"live\":false}";

                using var requestMessage = new HttpRequestMessage(HttpMethod.Post, httpBaseUrl)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                requestMessage.Headers.ConnectionClose = true;

                using var response = await httpClient.SendAsync(requestMessage, cancellationToken);

                bool isSuccess = response.IsSuccessStatusCode;
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: sesja live={enabled}, status HTTP: {(int)response.StatusCode}, sukces: {isSuccess}");

                return isSuccess;
            }
            catch (OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine("[DIAG] WLED JSON API: żądanie zmiany sesji live anulowane.");
                return false;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DIAG] WLED JSON API: nie udało się ustawić sesji live={enabled} - {ex.Message}");
                return false;
            }
        }

        public void Dispose()
        {
            if (isDisposed) return;
            Close();
            httpClient.Dispose();
            effectRequestGate.Dispose();
            latestEffectCts?.Dispose();
            isDisposed = true;
        }
    }
}