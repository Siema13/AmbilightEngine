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
}
