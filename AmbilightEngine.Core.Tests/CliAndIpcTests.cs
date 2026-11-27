using AmbilightEngine.Core.Cli;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Tests;

public sealed class CliAndIpcTests
{
    [Fact]
    public void Parse_CombinedFlagsWithExecutablePath_ParsesAllFields()
    {
        string[] args =
        {
            @"H:\AmbilightEngine\AmbilightEngine.exe",
            "--profile", "Gra",
            "--mode", "AudioReactive",
            "--brightness", "75",
            "--color", "#FF8000"
        };

        CliCommand cmd = CliArgumentParser.Parse(args);
        Assert.False(cmd.HasErrors);
        Assert.True(cmd.HasExecutableAction);
        Assert.Equal("Gra", cmd.ProfileName);
        Assert.Equal(DisplayMode.AudioReactive, cmd.Mode);
        Assert.Equal(75, cmd.BrightnessPercent);
        Assert.Equal(((byte)255, (byte)128, (byte)0), cmd.StaticColor);
    }

    [Fact]
    public void Parse_InlineEqualsAndRelativeBrightnessAndRgbTriplet()
    {
        string[] args = { "--profile=Kino", "--brightness=-15", "--color=10,20,30", "--blackout" };

        CliCommand cmd = CliArgumentParser.Parse(args);
        Assert.False(cmd.HasErrors);
        Assert.Equal("Kino", cmd.ProfileName);
        Assert.Null(cmd.BrightnessPercent);
        Assert.Equal(-15, cmd.BrightnessDelta);
        Assert.Equal(((byte)10, (byte)20, (byte)30), cmd.StaticColor);
        Assert.True(cmd.Blackout);
    }

    [Fact]
    public void Parse_MissingValueDoesNotSwallowNextFlagAndRecordsError()
    {
        string[] args = { "--profile", "--toggle" };

        CliCommand cmd = CliArgumentParser.Parse(args);
        Assert.True(cmd.HasErrors);
        Assert.Null(cmd.ProfileName);
        Assert.Equal(CliPowerAction.Toggle, cmd.PowerAction);
    }

    [Fact]
    public async Task NamedPipeIpc_RoundtripExecutesCommandsAndReturnsResponse()
    {
        string pipeName = $"AmbilightEngine.Test.{Guid.NewGuid():N}";
        CliCommand? lastReceived = null;

        await using var server = new NamedPipeIpcServer((cmd, _) =>
        {
            lastReceived = cmd;
            return Task.FromResult(IpcCommandResponse.Ok($"profile={cmd.ProfileName};brightness={cmd.BrightnessPercent}"));
        }, pipeName);

        server.Start();

        IpcCommandResponse res1 = await NamedPipeIpcClient.SendAsync(
            new[] { "--profile", "Gra", "--brightness", "80" },
            TimeSpan.FromSeconds(3),
            pipeName);

        Assert.True(res1.Success);
        Assert.Equal("profile=Gra;brightness=80", res1.Message);
        Assert.NotNull(lastReceived);
        Assert.Equal("Gra", lastReceived!.ProfileName);
        Assert.Equal(80, lastReceived.BrightnessPercent);

        // Drugie sekwencyjne wywołanie na tym samym serwerze
        IpcCommandResponse res2 = await NamedPipeIpcClient.SendAsync(
            new[] { "--mode", "VideoSync", "--toggle" },
            TimeSpan.FromSeconds(3),
            pipeName);

        Assert.True(res2.Success);
        Assert.Equal(DisplayMode.VideoSync, lastReceived.Mode);
        Assert.Equal(CliPowerAction.Toggle, lastReceived.PowerAction);
    }

    [Fact]
    public async Task NamedPipeIpc_ReturnsFailureWhenNoServerListening()
    {
        string pipeName = $"AmbilightEngine.NoServer.{Guid.NewGuid():N}";
        IpcCommandResponse res = await NamedPipeIpcClient.SendAsync(
            new[] { "--toggle" },
            TimeSpan.FromMilliseconds(350),
            pipeName);

        Assert.False(res.Success);
        Assert.False(string.IsNullOrWhiteSpace(res.Message));
    }

    [Fact]
    public void Parse_ShortFlagMissingValueDoesNotSwallowNextShortFlag()
    {
        CliCommand cmd = CliArgumentParser.Parse(new[] { "-p", "-b", "50" });

        Assert.True(cmd.HasErrors);
        Assert.Null(cmd.ProfileName);
        Assert.Equal(50, cmd.BrightnessPercent);
    }

    [Fact]
    public void Parse_UnknownPositionalArgWithSlashReportsError()
    {
        CliCommand cmd = CliArgumentParser.Parse(new[] { "foo/bar" });

        Assert.True(cmd.HasErrors);
        Assert.False(cmd.HasExecutableAction);
    }

    [Fact]
    public void Parse_NegativeRelativeBrightnessWithSpaceWorks()
    {
        CliCommand cmd = CliArgumentParser.Parse(new[] { "--brightness", "-15" });

        Assert.False(cmd.HasErrors);
        Assert.Equal(-15, cmd.BrightnessDelta);
        Assert.Null(cmd.BrightnessPercent);
    }

    [Fact]
    public async Task NamedPipeIpc_ZeroOrNegativeTimeoutDoesNotThrow()
    {
        string pipeName = $"AmbilightEngine.ZeroTimeout.{Guid.NewGuid():N}";
        IpcCommandResponse resZero = await NamedPipeIpcClient.SendAsync(new[] { "--toggle" }, TimeSpan.Zero, pipeName);
        IpcCommandResponse resNeg = await NamedPipeIpcClient.SendAsync(new[] { "--toggle" }, TimeSpan.FromMilliseconds(-50), pipeName);

        Assert.False(resZero.Success);
        Assert.False(resNeg.Success);
    }

    [Fact]
    public async Task NamedPipeIpc_HandlesConcurrentMultiActionClients()
    {
        string pipeName = $"AmbilightEngine.Concurrent.{Guid.NewGuid():N}";
        int concurrentActive = 0;
        int maxConcurrent = 0;

        await using var server = new NamedPipeIpcServer(async (cmd, ct) =>
        {
            int active = Interlocked.Increment(ref concurrentActive);
            int snapshot;
            do
            {
                snapshot = Volatile.Read(ref maxConcurrent);
            } while (active > snapshot && Interlocked.CompareExchange(ref maxConcurrent, active, snapshot) != snapshot);

            await Task.Delay(120, ct);
            Interlocked.Decrement(ref concurrentActive);
            return IpcCommandResponse.Ok($"b={cmd.BrightnessPercent}");
        }, pipeName);

        server.Start();

        Task<IpcCommandResponse> t1 = NamedPipeIpcClient.SendAsync(new[] { "--brightness", "20" }, TimeSpan.FromSeconds(3), pipeName);
        Task<IpcCommandResponse> t2 = NamedPipeIpcClient.SendAsync(new[] { "--brightness", "50" }, TimeSpan.FromSeconds(3), pipeName);
        Task<IpcCommandResponse> t3 = NamedPipeIpcClient.SendAsync(new[] { "--brightness", "80" }, TimeSpan.FromSeconds(3), pipeName);

        IpcCommandResponse[] results = await Task.WhenAll(t1, t2, t3);
        Assert.All(results, r => Assert.True(r.Success));
        Assert.Equal("b=20", results[0].Message);
        Assert.Equal("b=50", results[1].Message);
        Assert.Equal("b=80", results[2].Message);
        Assert.True(maxConcurrent >= 2, $"Oczekiwano współbieżnej obsługi wielu klientów IPC, uzyskano maxConcurrent={maxConcurrent}.");
    }
}
