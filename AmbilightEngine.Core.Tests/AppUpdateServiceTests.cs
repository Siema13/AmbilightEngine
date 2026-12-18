using AmbilightEngine.Core.SystemState;
using Xunit;

namespace AmbilightEngine.Core.Tests
{
    public sealed class AppUpdateServiceTests
    {
        [Theory]
        [InlineData("2.22.0", "v2.23.0", true)]
        [InlineData("2.22.0", "2.22.1", true)]
        [InlineData("2.22.0", "v2.22.0", false)]
        [InlineData("2.22.0", "2.21.9", false)]
        [InlineData("2.22.0", "v2.23.0-beta.1", true)]
        [InlineData("2.22.0", "invalid-tag", false)]
        [InlineData("2.22.0", "", false)]
        public void IsNewerVersion_ComparesTagsCorrectly(string current, string latest, bool expected)
        {
            Assert.Equal(expected, AppUpdateService.IsNewerVersion(current, latest));
        }

        [Fact]
        public void ParseReleaseJson_PicksSetupExeAssetAndMarksUpdateAvailable()
        {
            const string json = """
                {
                  "tag_name": "v2.23.0",
                  "html_url": "https://github.com/Siema13/AmbilightEngine/releases/tag/v2.23.0",
                  "body": "Nowe poprawki i funkcje",
                  "assets": [
                    {
                      "name": "AmbilightEngine.apk",
                      "browser_download_url": "https://example.com/AmbilightEngine.apk"
                    },
                    {
                      "name": "AmbilightEngine-Setup-2.23.0.exe",
                      "browser_download_url": "https://example.com/AmbilightEngine-Setup-2.23.0.exe"
                    }
                  ]
                }
                """;

            AppUpdateCheckResult result = AppUpdateService.ParseReleaseJson(json, "2.22.0");

            Assert.True(result.IsSuccess);
            Assert.True(result.IsUpdateAvailable);
            Assert.Equal("2.23.0", result.LatestVersion);
            Assert.Equal("https://example.com/AmbilightEngine-Setup-2.23.0.exe", result.DownloadUrl);
            Assert.Equal("Nowe poprawki i funkcje", result.ReleaseNotes);
        }

        [Fact]
        public void ParseReleaseJson_FallsBackToHtmlUrlWhenNoExeAsset()
        {
            const string json = """
                {
                  "tag_name": "v2.22.0",
                  "html_url": "https://github.com/Siema13/AmbilightEngine/releases/tag/v2.22.0",
                  "assets": []
                }
                """;

            AppUpdateCheckResult result = AppUpdateService.ParseReleaseJson(json, "2.22.0");

            Assert.True(result.IsSuccess);
            Assert.False(result.IsUpdateAvailable);
            Assert.Equal(result.ReleaseUrl, result.DownloadUrl);
        }
    }
}
