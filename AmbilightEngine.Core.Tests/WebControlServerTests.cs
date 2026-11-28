using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using AmbilightEngine.Core.Web;
using Xunit;

namespace AmbilightEngine.Core.Tests;

public sealed class WebControlServerTests
{
    [Fact]
    public async Task WebControlServer_ServesSpaManifestAndApiEndpoints()
    {
        int port = 18765;
        string lastAction = string.Empty;

        await using var server = new WebControlServer(
            port,
            allowLan: false,
            _ => Task.FromResult("{\"isRunning\":true,\"fps\":60}"),
            _ => Task.FromResult("{\"fps\":60,\"leds\":[\"#FF0000\"]}"),
            (body, _) =>
            {
                lastAction = body;
                return Task.FromResult("{\"ok\":true}");
            });

        server.Start();
        Assert.True(server.IsRunning);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        HttpResponseMessage htmlResp = await http.GetAsync("/");
        htmlResp.EnsureSuccessStatusCode();
        string html = await htmlResp.Content.ReadAsStringAsync();
        Assert.Contains("Ambilight Engine", html);
        Assert.Contains("manifest.webmanifest", html);

        HttpResponseMessage manResp = await http.GetAsync("/manifest.webmanifest");
        manResp.EnsureSuccessStatusCode();
        string man = await manResp.Content.ReadAsStringAsync();
        Assert.Contains("standalone", man);
        Assert.Contains("/icon-192.png", man);

        HttpResponseMessage swResp = await http.GetAsync("/sw.js");
        swResp.EnsureSuccessStatusCode();
        Assert.Contains("fetch", await swResp.Content.ReadAsStringAsync());

        byte[] iconBytes = await http.GetByteArrayAsync("/icon-192.png");
        Assert.True(iconBytes.Length > 500 && iconBytes[0] == 137 && iconBytes[1] == 80 && iconBytes[2] == 78 && iconBytes[3] == 71);
        Assert.Contains("IEND", System.Text.Encoding.ASCII.GetString(iconBytes[^12..]));

        string state = await http.GetStringAsync("/api/state");
        Assert.Contains("\"fps\":60", state);

        string live = await http.GetStringAsync("/api/live");
        Assert.Contains("#FF0000", live);

        using var content = new StringContent("{\"type\":\"toggleBlackout\"}", Encoding.UTF8, "application/json");
        HttpResponseMessage actResp = await http.PostAsync("/api/action", content);
        actResp.EnsureSuccessStatusCode();
        Assert.Contains("toggleBlackout", lastAction);

        await server.StopAsync();
        Assert.False(server.IsRunning);
    }

    [Fact]
    public void GetAccessibleUrls_AlwaysIncludesLocalhost()
    {
        var urls = WebControlServer.GetAccessibleUrls(8765, allowLan: false);
        Assert.Single(urls);
        Assert.Equal("http://localhost:8765", urls[0]);
    }
}
