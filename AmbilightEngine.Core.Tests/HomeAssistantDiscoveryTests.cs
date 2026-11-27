using System.Text.Json;
using AmbilightEngine.Core.Integrations;
using AmbilightEngine.Core.SystemState;

namespace AmbilightEngine.Core.Tests;

public sealed class HomeAssistantDiscoveryTests
{
    [Theory]
    [InlineData("AmbilightEngine-PC01", "ambilightengine-pc01")]
    [InlineData("  My Desk / LED!  ", "my_desk_led")]
    [InlineData("   ", null)]
    public void SanitizeNodeId_NormalizesSafely(string? input, string? expected)
    {
        string result = HomeAssistantDiscoveryBuilder.SanitizeNodeId(input);
        Assert.False(string.IsNullOrWhiteSpace(result));
        if (expected is not null)
        {
            Assert.Equal(expected, result);
        }

        Assert.All(result, c => Assert.True((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-'));
    }

    [Fact]
    public void BuildLightDiscoveryPayload_ProducesValidHomeAssistantJsonSchema()
    {
        string topic = HomeAssistantDiscoveryBuilder.BuildLightDiscoveryTopic("/homeassistant/", "AmbilightEngine");
        Assert.Equal("homeassistant/light/ambilightengine/config", topic);

        string json = HomeAssistantDiscoveryBuilder.BuildLightDiscoveryPayload("/ambilight/", "AmbilightEngine", "Salon PC");
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        Assert.Equal("ambilightengine_light", root.GetProperty("unique_id").GetString());
        Assert.Equal("json", root.GetProperty("schema").GetString());
        Assert.Equal("ambilight/light/state", root.GetProperty("state_topic").GetString());
        Assert.Equal("ambilight/light/set", root.GetProperty("command_topic").GetString());
        Assert.Equal("ambilight/status/connection", root.GetProperty("availability_topic").GetString());
        Assert.True(root.GetProperty("brightness").GetBoolean());
        Assert.Equal(100, root.GetProperty("brightness_scale").GetInt32());
        Assert.True(root.GetProperty("effect").GetBoolean());

        var effects = root.GetProperty("effect_list").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("Video Sync", effects);
        Assert.Contains("Static Color", effects);
        Assert.Contains("WLED Effects", effects);
        Assert.Contains("Audio Reactive", effects);

        Assert.Equal("Salon PC", root.GetProperty("device").GetProperty("name").GetString());
    }

    [Fact]
    public void BuildProfileSelectDiscoveryPayload_DeduplicatesAndFallsBackWhenEmpty()
    {
        string json = HomeAssistantDiscoveryBuilder.BuildProfileSelectDiscoveryPayload(
            "ambilight",
            "AmbilightEngine",
            new[] { "Domyślny", "Gra", "gra", "  ", "Film" });

        using JsonDocument doc = JsonDocument.Parse(json);
        var options = doc.RootElement.GetProperty("options").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "Domyślny", "Gra", "Film" }, options);

        string emptyJson = HomeAssistantDiscoveryBuilder.BuildProfileSelectDiscoveryPayload(
            "ambilight",
            "AmbilightEngine",
            Array.Empty<string>());

        using JsonDocument emptyDoc = JsonDocument.Parse(emptyJson);
        var fallbackOptions = emptyDoc.RootElement.GetProperty("options").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "Domyślny" }, fallbackOptions);
    }

    [Fact]
    public void BuildLightStatePayload_ClampsBrightnessAndFormatsRgb()
    {
        string json = HomeAssistantDiscoveryBuilder.BuildLightStatePayload(
            isOn: true,
            brightnessPercent: 150,
            colorR: 255,
            colorG: 128,
            colorB: 10,
            displayMode: DisplayMode.AudioReactive);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Assert.Equal("ON", root.GetProperty("state").GetString());
        Assert.Equal(100, root.GetProperty("brightness").GetInt32());
        Assert.Equal("rgb", root.GetProperty("color_mode").GetString());
        Assert.Equal(255, root.GetProperty("color").GetProperty("r").GetInt32());
        Assert.Equal(128, root.GetProperty("color").GetProperty("g").GetInt32());
        Assert.Equal(10, root.GetProperty("color").GetProperty("b").GetInt32());
        Assert.Equal("Audio Reactive", root.GetProperty("effect").GetString());
    }

    [Fact]
    public void ParseLightCommand_HandlesFullPartialPlainAndInvalidPayloads()
    {
        var full = HomeAssistantDiscoveryBuilder.ParseLightCommand(
            """{"state":"ON","brightness":75,"color":{"r":12,"g":34,"b":300},"effect":"Static Color"}""");
        Assert.NotNull(full);
        Assert.True(full!.TurnOn);
        Assert.Equal(75, full.BrightnessPercent);
        Assert.Equal(((byte)12, (byte)34, (byte)255), full.Color);
        Assert.Equal(DisplayMode.StaticColor, full.EffectMode);

        var plainOff = HomeAssistantDiscoveryBuilder.ParseLightCommand("OFF");
        Assert.NotNull(plainOff);
        Assert.False(plainOff!.TurnOn);

        Assert.Null(HomeAssistantDiscoveryBuilder.ParseLightCommand(""));
        Assert.Null(HomeAssistantDiscoveryBuilder.ParseLightCommand("{not valid json"));
        Assert.Null(HomeAssistantDiscoveryBuilder.ParseLightCommand("{}"));
        Assert.Null(HomeAssistantDiscoveryBuilder.ParseLightCommand("[1,2,3]"));
    }

    [Theory]
    [InlineData("Video Sync", DisplayMode.VideoSync)]
    [InlineData("videosync", DisplayMode.VideoSync)]
    [InlineData("Static Color", DisplayMode.StaticColor)]
    [InlineData("WLED Effects", DisplayMode.WledEffects)]
    [InlineData("AudioReactive", DisplayMode.AudioReactive)]
    [InlineData("audio", DisplayMode.AudioReactive)]
    public void TryParseEffectToDisplayMode_ParsesKnownAliases(string input, DisplayMode expected)
    {
        Assert.True(HomeAssistantDiscoveryBuilder.TryParseEffectToDisplayMode(input, out DisplayMode actual));
        Assert.Equal(expected, actual);
    }
}
