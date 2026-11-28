using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AmbilightEngine.Core.Web
{
    /// <summary>
    /// Lekki, bezuprawnieniowy serwer HTTP/1.1 oparty na TcpListener dla panelu Web/PWA
    /// (obsługa z telefonu i przeglądarki w sieci lokalnej Wi-Fi oraz na localhost).
    /// </summary>
    public sealed class WebControlServer : IAsyncDisposable, IDisposable
    {
        private const int MaxRequestBytes = 256 * 1024;

        private readonly int port;
        private readonly bool allowLan;
        private readonly Func<CancellationToken, Task<string>> getStateJsonAsync;
        private readonly Func<CancellationToken, Task<string>> getLiveJsonAsync;
        private readonly Func<string, CancellationToken, Task<string>> handleActionAsync;

        private TcpListener? listener;
        private CancellationTokenSource? cts;
        private Task? acceptLoopTask;
        private bool disposed;

        public bool IsRunning { get; private set; }
        public int Port => port;
        public bool AllowLan => allowLan;

        public WebControlServer(
            int port,
            bool allowLan,
            Func<CancellationToken, Task<string>> getStateJsonAsync,
            Func<CancellationToken, Task<string>> getLiveJsonAsync,
            Func<string, CancellationToken, Task<string>> handleActionAsync)
        {
            this.port = Math.Clamp(port, 1024, 65535);
            this.allowLan = allowLan;
            this.getStateJsonAsync = getStateJsonAsync ?? throw new ArgumentNullException(nameof(getStateJsonAsync));
            this.getLiveJsonAsync = getLiveJsonAsync ?? throw new ArgumentNullException(nameof(getLiveJsonAsync));
            this.handleActionAsync = handleActionAsync ?? throw new ArgumentNullException(nameof(handleActionAsync));
        }

        public void Start()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (IsRunning) return;

            IPAddress bindAddress = allowLan ? IPAddress.Any : IPAddress.Loopback;
            listener = new TcpListener(bindAddress, port);
            listener.Start();

            cts = new CancellationTokenSource();
            IsRunning = true;
            acceptLoopTask = Task.Run(() => AcceptLoopAsync(cts.Token));
        }

        public async Task StopAsync()
        {
            if (!IsRunning) return;
            IsRunning = false;

            try { cts?.Cancel(); } catch { }
            try { listener?.Stop(); } catch { }

            if (acceptLoopTask is not null)
            {
                try { await acceptLoopTask.ConfigureAwait(false); } catch { }
            }

            cts?.Dispose();
            cts = null;
            listener = null;
            acceptLoopTask = null;
        }

        public static IReadOnlyList<string> GetAccessibleUrls(int port, bool allowLan)
        {
            var urls = new List<string> { $"http://localhost:{port}" };
            if (!allowLan) return urls;

            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                    foreach (UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                        {
                            string url = $"http://{addr.Address}:{port}";
                            if (!urls.Contains(url)) urls.Add(url);
                        }
                    }
                }
            }
            catch
            {
            }

            return urls;
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && listener is not null)
            {
                try
                {
                    TcpClient client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(client, ct), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;

                using NetworkStream stream = client.GetStream();
                (string method, string path, string body)? req = await ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
                if (req is null) return;

                (string method, string path, string body) = req.Value;
                string cleanPath = path.Split('?')[0];

                try
                {
                    if (method == "OPTIONS")
                    {
                        await WriteResponseAsync(stream, 204, "text/plain", Array.Empty<byte>(), ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && (cleanPath == "/" || cleanPath == "/index.html"))
                    {
                        await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(WebUiAssets.IndexHtml), ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && cleanPath == "/manifest.webmanifest")
                    {
                        await WriteResponseAsync(stream, 200, "application/manifest+json; charset=utf-8", Encoding.UTF8.GetBytes(WebUiAssets.ManifestJson), ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && cleanPath == "/sw.js")
                    {
                        await WriteResponseAsync(stream, 200, "application/javascript; charset=utf-8", Encoding.UTF8.GetBytes(WebUiAssets.ServiceWorkerJs), ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && cleanPath == "/icon-192.png")
                    {
                        await WriteResponseAsync(stream, 200, "image/png", WebUiAssets.Icon192Png, ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && cleanPath == "/icon-512.png")
                    {
                        await WriteResponseAsync(stream, 200, "image/png", WebUiAssets.Icon512Png, ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && cleanPath == "/icon.svg")
                    {
                        await WriteResponseAsync(stream, 200, "image/svg+xml; charset=utf-8", Encoding.UTF8.GetBytes(WebUiAssets.IconSvg), ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && cleanPath == "/app.apk")
                    {
                        string? apkPath = TryResolveApkPath();
                        if (apkPath is not null)
                        {
                            byte[] apkBytes = await File.ReadAllBytesAsync(apkPath, ct).ConfigureAwait(false);
                            await WriteResponseAsync(
                                stream,
                                200,
                                "application/vnd.android.package-archive",
                                apkBytes,
                                ct,
                                "Content-Disposition: attachment; filename=\"AmbilightEngine.apk\"\r\n").ConfigureAwait(false);
                            return;
                        }
                    }

                    if (method == "GET" && cleanPath == "/api/live")
                    {
                        string json = await getLiveJsonAsync(ct).ConfigureAwait(false);
                        await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "GET" && cleanPath == "/api/state")
                    {
                        string json = await getStateJsonAsync(ct).ConfigureAwait(false);
                        await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                        return;
                    }

                    if (method == "POST" && cleanPath == "/api/action")
                    {
                        string json = await handleActionAsync(body, ct).ConfigureAwait(false);
                        await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                        return;
                    }

                    await WriteResponseAsync(stream, 404, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Not found\"}"), ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    string err = $"{{\"error\":{System.Text.Json.JsonSerializer.Serialize(ex.Message)}}}";
                    await WriteResponseAsync(stream, 500, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(err), ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task<(string Method, string Path, string Body)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
        {
            var headerBytes = new MemoryStream();
            var buf = new byte[1024];
            int headerEnd = -1;

            while (headerBytes.Length < 16384)
            {
                int read = await stream.ReadAsync(buf.AsMemory(0, buf.Length), ct).ConfigureAwait(false);
                if (read <= 0) break;
                headerBytes.Write(buf, 0, read);

                byte[] arr = headerBytes.ToArray();
                headerEnd = FindHeaderEnd(arr);
                if (headerEnd >= 0)
                {
                    string headerText = Encoding.ASCII.GetString(arr, 0, headerEnd);
                    string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return null;

                    string[] reqLine = lines[0].Split(' ');
                    if (reqLine.Length < 2) return null;

                    string method = reqLine[0].Trim().ToUpperInvariant();
                    string path = reqLine[1].Trim();

                    int contentLength = 0;
                    foreach (string line in lines)
                    {
                        int colon = line.IndexOf(':');
                        if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(line[(colon + 1)..].Trim(), out contentLength);
                        }
                    }

                    contentLength = Math.Clamp(contentLength, 0, MaxRequestBytes);
                    int bodyStart = headerEnd + 4;
                    int alreadyHave = Math.Max(0, arr.Length - bodyStart);
                    var bodyBuf = new byte[contentLength];
                    int copied = Math.Min(alreadyHave, contentLength);
                    if (copied > 0)
                    {
                        Buffer.BlockCopy(arr, bodyStart, bodyBuf, 0, copied);
                    }

                    int offset = copied;
                    while (offset < contentLength)
                    {
                        int r = await stream.ReadAsync(bodyBuf.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
                        if (r <= 0) break;
                        offset += r;
                    }

                    string body = offset > 0 ? Encoding.UTF8.GetString(bodyBuf, 0, offset) : string.Empty;
                    return (method, path, body);
                }
            }

            return null;
        }

        private static int FindHeaderEnd(byte[] bytes)
        {
            for (int i = 0; i <= bytes.Length - 4; i++)
            {
                if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
                {
                    return i;
                }
            }
            return -1;
        }

        private static string? TryResolveApkPath()
        {
            string localCopy = Path.Combine(AppContext.BaseDirectory, "AmbilightEngine.apk");
            if (File.Exists(localCopy)) return localCopy;

            string[] relativeCandidates =
            [
                Path.Combine("AmbilightEngine.Android", "bin", "Release", "net10.0-android", "publish", "com.siema13.ambilightengine-Signed.apk"),
                Path.Combine("AmbilightEngine.Android", "bin", "Release", "net10.0-android", "com.siema13.ambilightengine-Signed.apk")
            ];

            foreach (string startDir in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var dir = new DirectoryInfo(startDir);
                for (int i = 0; i < 8 && dir is not null; i++)
                {
                    foreach (string rel in relativeCandidates)
                    {
                        string candidate = Path.Combine(dir.FullName, rel);
                        if (File.Exists(candidate)) return candidate;
                    }
                    dir = dir.Parent;
                }
            }

            return null;
        }

        private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, string contentType, byte[] body, CancellationToken ct, string? extraHeaders = null)
        {
            string statusText = statusCode switch
            {
                200 => "OK",
                204 => "No Content",
                404 => "Not Found",
                _ => "Internal Server Error"
            };

            string headers =
                $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                (extraHeaders ?? string.Empty) +
                "Cache-Control: no-store\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                "Access-Control-Allow-Headers: Content-Type\r\n" +
                "Connection: close\r\n\r\n";

            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
            if (body.Length > 0)
            {
                await stream.WriteAsync(body, ct).ConfigureAwait(false);
            }
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            _ = StopAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed) return;
            disposed = true;
            await StopAsync().ConfigureAwait(false);
        }
    }
}
