using AmbilightEngine.Core.Capture;
using AmbilightEngine.Core.Hardware;
using AmbilightEngine.Core.Pipeline;
using AmbilightEngine.Core.Processing;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Tests;

public sealed class PipelineWatchdogTests
{
    private sealed class FakeCaptureSource : ICaptureSource
    {
        public event ICaptureSource.FrameCapturedHandler? OnFrameCaptured;
        public void Start(Windows.Graphics.Capture.GraphicsCaptureItem targetItem) { }
        public void Stop() { }
        public void Dispose() { }

        public void PushFrame(int width = 16, int height = 16, byte r = 200, byte g = 100, byte b = 50)
        {
            int stride = width * 4;
            byte[] buf = new byte[stride * height];
            for (int i = 0; i < buf.Length; i += 4)
            {
                buf[i] = b;
                buf[i + 1] = g;
                buf[i + 2] = r;
                buf[i + 3] = 255;
            }
            OnFrameCaptured?.Invoke(buf, width, height, stride);
        }
    }

    private sealed class RecordingOutputDevice : IOutputDevice
    {
        public bool IsConnected => true;
        public List<RgbColor[]> Frames { get; } = new();
        public void Open() { }
        public void Close() { }
        public void Reconfigure(int ledCount) { }
        public void Dispose() { }
        public void SendFrame(ReadOnlySpan<RgbColor> leds)
        {
            lock (Frames)
            {
                Frames.Add(leds.ToArray());
            }
        }
    }

    [Fact]
    public async Task Watchdog_TriggersAfterGapAndResetsWhenFrameArrives()
    {
        var capture = new FakeCaptureSource();
        var output = new RecordingOutputDevice();
        var settings = new AmbilightSettings
        {
            ActiveDisplayMode = DisplayMode.VideoSync,
            EnableLowFpsWatchdog = true,
            LowFpsWatchdogThresholdMs = 300,
            LowFpsWatchdogAction = LowFpsWatchdogAction.Freeze
        };

        var zones = new[] { new CaptureZone(0, 0, 16, 16) };
        var processor = new ImageProcessor(zones);
        using var pipeline = new PipelineManager(capture, processor, output, settings, ledCount: 1);

        var states = new List<bool>();
        pipeline.WatchdogStateChanged += triggered =>
        {
            lock (states)
            {
                states.Add(triggered);
            }
        };

        pipeline.Start();
        capture.PushFrame();

        // Czekamy dłużej niż próg 300 ms + okres pętli 250 ms
        await Task.Delay(750);
        Assert.True(pipeline.IsWatchdogTriggered);

        // Kolejna klatka powinna wyłączyć watchdog
        capture.PushFrame();
        Assert.False(pipeline.IsWatchdogTriggered);

        pipeline.Stop();

        lock (states)
        {
            Assert.Contains(true, states);
            Assert.Contains(false, states);
        }
    }

    [Fact]
    public async Task Watchdog_FadeOutActionSendsBlackFrame()
    {
        var capture = new FakeCaptureSource();
        var output = new RecordingOutputDevice();
        var settings = new AmbilightSettings
        {
            ActiveDisplayMode = DisplayMode.VideoSync,
            EnableLowFpsWatchdog = true,
            LowFpsWatchdogThresholdMs = 300,
            LowFpsWatchdogAction = LowFpsWatchdogAction.FadeOut
        };

        var zones = new[] { new CaptureZone(0, 0, 16, 16) };
        var processor = new ImageProcessor(zones);
        using var pipeline = new PipelineManager(capture, processor, output, settings, ledCount: 1);

        pipeline.Start();
        capture.PushFrame(r: 255, g: 255, b: 255);

        await Task.Delay(950);
        Assert.True(pipeline.IsWatchdogTriggered);

        pipeline.Stop();

        lock (output.Frames)
        {
            Assert.NotEmpty(output.Frames);
            RgbColor last = output.Frames[^1][0];
            Assert.Equal(0, last.R);
            Assert.Equal(0, last.G);
            Assert.Equal(0, last.B);
        }
    }

    [Fact]
    public async Task Watchdog_DoesNotTriggerWhenDisabled()
    {
        var capture = new FakeCaptureSource();
        var output = new RecordingOutputDevice();
        var settings = new AmbilightSettings
        {
            ActiveDisplayMode = DisplayMode.VideoSync,
            EnableLowFpsWatchdog = false,
            LowFpsWatchdogThresholdMs = 300
        };

        var zones = new[] { new CaptureZone(0, 0, 16, 16) };
        var processor = new ImageProcessor(zones);
        using var pipeline = new PipelineManager(capture, processor, output, settings, ledCount: 1);

        pipeline.Start();
        capture.PushFrame();
        await Task.Delay(650);

        Assert.False(pipeline.IsWatchdogTriggered);
        pipeline.Stop();
    }
}
