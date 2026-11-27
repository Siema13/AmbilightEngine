using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AmbilightEngine.Core.Cli
{
    /// <summary>
    /// Serwer Named Pipe IPC odbierający komendy CLI od kolejnych instancji procesu
    /// (np. wywołań ze Stream Decka lub skryptów) i przekazujący je do działającej aplikacji.
    /// </summary>
    public sealed class NamedPipeIpcServer : IAsyncDisposable, IDisposable
    {
        public const string DefaultPipeName = "AmbilightEngine.Ipc.8A8D5208-50B5-43C9-87A2-52E61FC7C2B8";

        private const int MaxServerInstances = 4;

        private readonly string pipeName;
        private readonly Func<CliCommand, CancellationToken, Task<IpcCommandResponse>> commandHandler;
        private readonly CancellationTokenSource cts = new();
        private readonly SemaphoreSlim concurrencyGate = new(MaxServerInstances, MaxServerInstances);
        private Task? listenLoopTask;
        private bool disposed;

        public NamedPipeIpcServer(
            Func<CliCommand, CancellationToken, Task<IpcCommandResponse>> commandHandler,
            string? pipeName = null)
        {
            this.commandHandler = commandHandler ?? throw new ArgumentNullException(nameof(commandHandler));
            this.pipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName.Trim();
        }

        public void Start()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (listenLoopTask is not null)
            {
                return;
            }

            listenLoopTask = Task.Run(() => ListenLoopAsync(cts.Token));
        }

        private async Task ListenLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream? serverStream = null;
                bool gateAcquired = false;
                try
                {
                    await concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
                    gateAcquired = true;

                    serverStream = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.InOut,
                        maxNumberOfServerInstances: MaxServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await serverStream.WaitForConnectionAsync(ct).ConfigureAwait(false);

                    // Przekazujemy połączenie do osobnego zadania, aby pętla natychmiast otworzyła
                    // kolejną instancję potoku dla szybkich wieloakcji ze Stream Decka.
                    NamedPipeServerStream connectedStream = serverStream;
                    serverStream = null;
                    gateAcquired = false;

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await HandleConnectionAsync(connectedStream, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[IPC] Błąd obsługi połączenia Named Pipe: {ex.Message}");
                        }
                        finally
                        {
                            try
                            {
                                await connectedStream.DisposeAsync().ConfigureAwait(false);
                            }
                            catch
                            {
                            }

                            try
                            {
                                concurrencyGate.Release();
                            }
                            catch (ObjectDisposedException)
                            {
                            }
                        }
                    }, CancellationToken.None);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[IPC] Błąd pętli serwera Named Pipe: {ex.Message}");
                    try
                    {
                        await Task.Delay(150, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
                finally
                {
                    if (serverStream is not null)
                    {
                        try
                        {
                            await serverStream.DisposeAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }

                    if (gateAcquired)
                    {
                        try
                        {
                            concurrencyGate.Release();
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }
                }
            }
        }

        private async Task HandleConnectionAsync(NamedPipeServerStream stream, CancellationToken ct)
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(TimeSpan.FromSeconds(5));

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true)
            {
                AutoFlush = true
            };

            string? line = await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false);
            IpcCommandResponse response;

            if (string.IsNullOrWhiteSpace(line))
            {
                response = IpcCommandResponse.Fail("Pusty komunikat IPC.");
            }
            else
            {
                try
                {
                    IpcCommandMessage? message = JsonSerializer.Deserialize<IpcCommandMessage>(line);
                    CliCommand command = CliArgumentParser.Parse(message?.Args);

                    if (command.HasErrors && !command.HasExecutableAction)
                    {
                        response = IpcCommandResponse.Fail(string.Join(" ", command.Errors));
                    }
                    else
                    {
                        response = await commandHandler(command, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    response = IpcCommandResponse.Fail($"Błąd przetwarzania komendy IPC: {ex.Message}");
                }
            }

            string responseJson = JsonSerializer.Serialize(response);
            await writer.WriteLineAsync(responseJson.AsMemory(), ct).ConfigureAwait(false);
            await writer.FlushAsync(ct).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            try
            {
                cts.Cancel();
                listenLoopTask?.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
            }
            finally
            {
                cts.Dispose();
                concurrencyGate.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            try
            {
                cts.Cancel();
                if (listenLoopTask is not null)
                {
                    await listenLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
            }
            catch
            {
            }
            finally
            {
                cts.Dispose();
                concurrencyGate.Dispose();
            }
        }
    }

    /// <summary>
    /// Klient Named Pipe IPC wysyłający argumenty CLI do już działającej instancji AmbilightEngine.
    /// </summary>
    public static class NamedPipeIpcClient
    {
        public static async Task<IpcCommandResponse> SendAsync(
            string[] args,
            TimeSpan? timeout = null,
            string? pipeName = null,
            CancellationToken cancellationToken = default)
        {
            string effectivePipe = string.IsNullOrWhiteSpace(pipeName)
                ? NamedPipeIpcServer.DefaultPipeName
                : pipeName.Trim();

            TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(3);
            if (effectiveTimeout < TimeSpan.FromMilliseconds(100))
            {
                effectiveTimeout = TimeSpan.FromMilliseconds(100);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            try
            {
                timeoutCts.CancelAfter(effectiveTimeout);
                await using var client = new NamedPipeClientStream(
                    serverName: ".",
                    pipeName: effectivePipe,
                    direction: PipeDirection.InOut,
                    options: PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await client.ConnectAsync((int)effectiveTimeout.TotalMilliseconds, timeoutCts.Token).ConfigureAwait(false);

                using var writer = new StreamWriter(client, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true)
                {
                    AutoFlush = true
                };
                using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

                var payload = new IpcCommandMessage
                {
                    Args = CliArgumentParser.StripExecutablePath(args)
                };

                string json = JsonSerializer.Serialize(payload);
                await writer.WriteLineAsync(json.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
                await writer.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

                string? responseLine = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(responseLine))
                {
                    return IpcCommandResponse.Fail("Brak odpowiedzi z działającej instancji.");
                }

                return JsonSerializer.Deserialize<IpcCommandResponse>(responseLine)
                    ?? IpcCommandResponse.Fail("Nieprawidłowa odpowiedź IPC.");
            }
            catch (OperationCanceledException)
            {
                return IpcCommandResponse.Fail("Przekroczono limit czasu połączenia IPC.");
            }
            catch (Exception ex)
            {
                return IpcCommandResponse.Fail($"Błąd połączenia IPC: {ex.Message}");
            }
        }
    }
}
