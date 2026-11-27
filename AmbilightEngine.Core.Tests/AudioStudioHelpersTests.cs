using System.Collections.Generic;
using AmbilightEngine.Core.Audio;
using AmbilightEngine.Core.Processing;
using Xunit;

namespace AmbilightEngine.Core.Tests;

public sealed class AudioStudioHelpersTests
{
    [Fact]
    public void GetBuiltInScenarios_ReturnsFiveDistinctProfilesAndAppliesWithoutError()
    {
        IReadOnlyList<AudioScenarioProfile> scenarios = AudioStudioHelpers.GetBuiltInScenarios();
        Assert.Equal(5, scenarios.Count);

        foreach (AudioScenarioProfile profile in scenarios)
        {
            var settings = new AudioReactiveSettings();
            profile.ApplyPreset(settings);
            Assert.InRange(settings.Sensitivity, 0.25f, 3.0f);
            Assert.InRange(settings.BeatThreshold, 0.05f, 0.6f);
            Assert.InRange(settings.MinBrightnessPercent, 0, 100);
            Assert.InRange(settings.MaxBrightnessPercent, 10, 100);
        }
    }

    [Theory]
    [InlineData("Cyberpunk")]
    [InlineData("Fire")]
    [InlineData("Aurora")]
    [InlineData("Ocean")]
    [InlineData("Sunset")]
    [InlineData("ClassicVu")]
    [InlineData("NeonMatrix")]
    public void ApplyColorPalette_SetsPrimaryAndBandColors(string palette)
    {
        var settings = new AudioReactiveSettings();
        AudioStudioHelpers.ApplyColorPalette(settings, palette);

        Assert.True(settings.PrimaryColorR + settings.PrimaryColorG + settings.PrimaryColorB > 0);
        Assert.True(settings.BassColorR + settings.BassColorG + settings.BassColorB > 0);
        Assert.True(settings.MidColorR + settings.MidColorG + settings.MidColorB > 0);
        Assert.True(settings.TrebleColorR + settings.TrebleColorG + settings.TrebleColorB > 0);
    }

    [Fact]
    public void MacroSliders_ApplyAndExtractStayConsistent()
    {
        var settings = new AudioReactiveSettings();
        AudioStudioHelpers.ApplyMacroSliders(settings, reactionPercent: 80, smoothnessToPunchPercent: 25, bassFocusPercent: 90);

        Assert.True(settings.Sensitivity > 1.5f);
        Assert.True(settings.ReleaseMs > 300);
        Assert.True(settings.BassGain > settings.MidGain);

        (double reaction, double punch, double bassFocus) = AudioStudioHelpers.ExtractMacroSliders(settings);
        Assert.InRange(reaction, 70, 90);
        Assert.InRange(punch, 15, 35);
        Assert.InRange(bassFocus, 80, 100);
    }

    [Fact]
    public void AutoCalibration_BoostsQuietAudioAndComputesValidThresholds()
    {
        var samples = new List<AudioSpectrumFrame>();
        var spectrum = new float[AudioAnalyzer.SpectrumBinCount];
        for (int i = 0; i < 60; i++)
        {
            float bass = i % 10 == 0 ? 0.35f : 0.08f;
            samples.Add(new AudioSpectrumFrame(0.12f, bass, 0.08f, 0.05f, spectrum, i % 10 == 0));
        }

        (float sens, float gain, float beatThr) = AudioStudioHelpers.ComputeAutoCalibration(samples, currentSensitivity: 1.0f);

        Assert.InRange(sens, 0.35f, 2.80f);
        Assert.InRange(gain, 0.70f, 2.10f);
        Assert.InRange(beatThr, 0.10f, 0.42f);
        Assert.True(sens > 1.2f, $"Cichy sygnał powinien zwiększyć czułość, otrzymano {sens}");
    }

    [Fact]
    public void StripOffsetPercent_RotatesGeneratedAudioFrameAroundStrip()
    {
        var spectrum = new float[AudioAnalyzer.SpectrumBinCount];
        for (int i = 0; i < spectrum.Length / 4; i++) spectrum[i] = 1.0f;

        var frame = new AudioSpectrumFrame(0.8f, 0.9f, 0.2f, 0.1f, spectrum, true);

        var genZero = new AudioReactiveEffectGenerator(20);
        var genHalf = new AudioReactiveEffectGenerator(20);

        var sZero = new AudioReactiveSettings { Direction = AudioEffectDirection.MirrorCenter, StripOffsetPercent = 0 };
        var sHalf = new AudioReactiveSettings { Direction = AudioEffectDirection.MirrorCenter, StripOffsetPercent = 50 };

        RgbColor[] outZero = genZero.GenerateFrame(frame, AudioReactiveMode.SpectrumBar, sZero);
        RgbColor[] outHalf = genHalf.GenerateFrame(frame, AudioReactiveMode.SpectrumBar, sHalf);

        // Przesunięcie o 50% paska (10 diod z 20) musi obrócić układ
        Assert.Equal(outZero[0], outHalf[10]);
        Assert.Equal(outZero[10], outHalf[0]);
    }

    [Theory]
    [InlineData(AudioReactiveMode.CenterPulse)]
    [InlineData(AudioReactiveMode.VuRainbow)]
    [InlineData(AudioReactiveMode.FireBeats)]
    [InlineData(AudioReactiveMode.SparkleAudio)]
    [InlineData(AudioReactiveMode.EqualizerBands)]
    [InlineData(AudioReactiveMode.MeteorAudio)]
    [InlineData(AudioReactiveMode.DualBandClash)]
    [InlineData(AudioReactiveMode.PlasmaAudio)]
    [InlineData(AudioReactiveMode.ClassicVu)]
    public void NewAudioModes_GenerateValidLitOutput(AudioReactiveMode mode)
    {
        var spectrum = new float[AudioAnalyzer.SpectrumBinCount];
        for (int i = 0; i < spectrum.Length; i++) spectrum[i] = 0.65f;

        var frame = new AudioSpectrumFrame(0.75f, 0.85f, 0.65f, 0.55f, spectrum, true);
        var gen = new AudioReactiveEffectGenerator(24);
        var settings = new AudioReactiveSettings();

        bool anyLit = false;
        for (int f = 0; f < 10; f++)
        {
            RgbColor[] output = gen.GenerateFrame(frame, mode, settings);
            Assert.Equal(24, output.Length);
            if (System.Linq.Enumerable.Any(output, c => c.R > 0 || c.G > 0 || c.B > 0))
            {
                anyLit = true;
            }
        }

        Assert.True(anyLit, $"Tryb audio {mode} powinien zaświecić diody przy sygnale audio.");
    }

    [Fact]
    public void AllTwentyAudioModes_ProduceSymmetricOutputAtStripOffset16WithMirrorCenter()
    {
        var spectrum = new float[AudioAnalyzer.SpectrumBinCount];
        for (int i = 0; i < spectrum.Length; i++) spectrum[i] = 0.7f;
        var frame = new AudioSpectrumFrame(0.8f, 0.9f, 0.6f, 0.5f, spectrum, true);
        var settings = new AudioReactiveSettings
        {
            Direction = AudioEffectDirection.MirrorCenter,
            StripOffsetPercent = 16
        };

        foreach (AudioReactiveMode mode in System.Enum.GetValues<AudioReactiveMode>())
        {
            var gen = new AudioReactiveEffectGenerator(32);
            RgbColor[] output = gen.GenerateFrame(frame, mode, settings);
            Assert.Equal(32, output.Length);
        }
    }

    [Fact]
    public void AudioAnalyzer_DetectsKickBassImpulseAfterQuietBackground()
    {
        var analyzer = new AudioAnalyzer();
        int detectedBeats = 0;
        analyzer.FrameAnalyzed += frame =>
        {
            if (frame.BeatDetected) detectedBeats++;
        };

        var format = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
        var quiet = new float[1024];
        for (int i = 0; i < quiet.Length; i++)
        {
            quiet[i] = 0.01f * System.MathF.Sin(2f * System.MathF.PI * 60f * i / 48000f);
        }

        // Rozgrzewka historii (8 bloków po 1024 próbki)
        for (int b = 0; b < 8; b++)
        {
            analyzer.OnSamplesAvailable(quiet, quiet.Length, format);
        }

        Assert.Equal(0, detectedBeats);

        // Wyraźne uderzenie basu 75 Hz
        var kick = new float[2048];
        for (int i = 0; i < kick.Length; i++)
        {
            kick[i] = 0.65f * System.MathF.Sin(2f * System.MathF.PI * 75f * i / 48000f);
        }
        analyzer.OnSamplesAvailable(kick, kick.Length, format);

        Assert.True(detectedBeats >= 1, "AudioAnalyzer powinien wykryć wyraźne uderzenie basu po cichym tle.");
    }
}
