using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Tests;

public sealed class NightScheduleTests
{
    [Theory]
    [InlineData(22, 0, true)]
    [InlineData(23, 30, true)]
    [InlineData(2, 15, true)]
    [InlineData(6, 59, true)]
    [InlineData(7, 0, false)]
    [InlineData(14, 0, false)]
    [InlineData(21, 59, false)]
    public void IsNightTime_OvernightWindow_EvaluatesCorrectly(int hour, int minute, bool expected)
    {
        bool actual = NightScheduleEvaluator.IsNightTime(new TimeOnly(hour, minute), 22, 0, 7, 0);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(18, 0, true)]
    [InlineData(20, 30, true)]
    [InlineData(23, 0, false)]
    [InlineData(12, 0, false)]
    public void IsNightTime_SameDayWindow_EvaluatesCorrectly(int hour, int minute, bool expected)
    {
        bool actual = NightScheduleEvaluator.IsNightTime(new TimeOnly(hour, minute), 18, 0, 23, 0);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Evaluate_DisabledReturnsIdentity()
    {
        var settings = new AmbilightSettings
        {
            EnableNightSchedule = false,
            NightScheduleStartHour = 22,
            NightScheduleEndHour = 7,
            NightModeBrightnessPercent = 40,
            NightModeWarmthKelvin = 3000
        };

        NightScheduleFactors factors = NightScheduleEvaluator.Evaluate(settings, new TimeOnly(23, 0));
        Assert.False(factors.IsActive);
        Assert.Equal(1f, factors.BrightnessScale);
        Assert.Equal(1f, factors.RedScale);
        Assert.Equal(1f, factors.GreenScale);
        Assert.Equal(1f, factors.BlueScale);
    }

    [Fact]
    public void Evaluate_ActiveAppliesBrightnessAndWarmWhitepoint()
    {
        var settings = new AmbilightSettings
        {
            EnableNightSchedule = true,
            NightScheduleStartHour = 22,
            NightScheduleEndHour = 7,
            NightModeBrightnessPercent = 50,
            NightModeWarmthKelvin = 3200
        };

        NightScheduleFactors factors = NightScheduleEvaluator.Evaluate(settings, new TimeOnly(23, 15));
        Assert.True(factors.IsActive);
        Assert.Equal(0.5f, factors.BrightnessScale, 3);
        Assert.Equal(1f, factors.RedScale, 3);
        Assert.True(factors.GreenScale < 1f && factors.GreenScale > 0.5f);
        Assert.True(factors.BlueScale < factors.GreenScale);
    }
}
