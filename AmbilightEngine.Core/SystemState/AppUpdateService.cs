using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AmbilightEngine.Core.SystemState
{
    public sealed class AppUpdateCheckResult
    {
        public bool IsSuccess { get; init; }
        public bool IsUpdateAvailable { get; init; }
        public string CurrentVersion { get; init; } = AppVersion.Current;
        public string LatestVersion { get; init; } = string.Empty;
        public string ReleaseUrl { get; init; } = string.Empty;
        public string DownloadUrl { get; init; } = string.Empty;
        public string ReleaseNotes { get; init; } = string.Empty;
        public string ErrorMessage { get; init; } = string.Empty;
    }

    /// <summary>
    /// Lekki sprawdzacz aktualizacji odpytujący GitHub Releases API (bez dodatkowych zależności).
    /// </summary>
    public sealed class AppUpdateService
    {
        private static readonly HttpClient SharedClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(8)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"AmbilightEngine/{AppVersion.Current}");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        public static string LatestReleaseApiUrl =>
            $"https://api.github.com/repos/{AppVersion.GitHubOwner}/{AppVersion.GitHubRepo}/releases/latest";

        public static string ReleasesPageUrl =>
            $"https://github.com/{AppVersion.GitHubOwner}/{AppVersion.GitHubRepo}/releases";

        public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
            string? currentVersion = null,
            CancellationToken cancellationToken = default)
        {
            string current = string.IsNullOrWhiteSpace(currentVersion) ? AppVersion.Current : currentVersion.Trim();

            try
            {
                using HttpResponseMessage response = await SharedClient
                    .GetAsync(LatestReleaseApiUrl, cancellationToken)
                    .ConfigureAwait(false);

                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    return new AppUpdateCheckResult
                    {
                        IsSuccess = true,
                        IsUpdateAvailable = false,
                        CurrentVersion = current,
                        LatestVersion = current,
                        ReleaseUrl = ReleasesPageUrl,
                        DownloadUrl = ReleasesPageUrl
                    };
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new AppUpdateCheckResult
                    {
                        IsSuccess = false,
                        CurrentVersion = current,
                        ErrorMessage = $"GitHub API zwróciło kod {(int)response.StatusCode}."
                    };
                }

                string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return ParseReleaseJson(json, current);
            }
            catch (TaskCanceledException)
            {
                return new AppUpdateCheckResult
                {
                    IsSuccess = false,
                    CurrentVersion = current,
                    ErrorMessage = "Przekroczono limit czasu połączenia z GitHub."
                };
            }
            catch (Exception ex)
            {
                return new AppUpdateCheckResult
                {
                    IsSuccess = false,
                    CurrentVersion = current,
                    ErrorMessage = ex.Message
                };
            }
        }

        internal static AppUpdateCheckResult ParseReleaseJson(string json, string currentVersion)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out JsonElement tagEl) && tagEl.ValueKind == JsonValueKind.String
                ? tagEl.GetString() ?? string.Empty
                : string.Empty;

            string releaseUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) && htmlEl.ValueKind == JsonValueKind.String
                ? htmlEl.GetString() ?? ReleasesPageUrl
                : ReleasesPageUrl;

            string body = root.TryGetProperty("body", out JsonElement bodyEl) && bodyEl.ValueKind == JsonValueKind.String
                ? bodyEl.GetString() ?? string.Empty
                : string.Empty;

            string downloadUrl = SelectBestInstallerAsset(root) ?? releaseUrl;
            bool isNewer = IsNewerVersion(currentVersion, tag);

            return new AppUpdateCheckResult
            {
                IsSuccess = true,
                IsUpdateAvailable = isNewer,
                CurrentVersion = currentVersion,
                LatestVersion = NormalizeVersionLabel(tag),
                ReleaseUrl = releaseUrl,
                DownloadUrl = downloadUrl,
                ReleaseNotes = body.Trim()
            };
        }

        internal static string? SelectBestInstallerAsset(JsonElement releaseRoot)
        {
            if (!releaseRoot.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? fallbackExe = null;

            foreach (JsonElement asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? nameEl.GetString() ?? string.Empty
                    : string.Empty;

                string url = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String
                    ? urlEl.GetString() ?? string.Empty
                    : string.Empty;

                if (string.IsNullOrWhiteSpace(url)) continue;

                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        return url;
                    }

                    fallbackExe ??= url;
                }
            }

            return fallbackExe;
        }

        internal static string NormalizeVersionLabel(string? rawTag)
        {
            if (string.IsNullOrWhiteSpace(rawTag)) return string.Empty;
            string s = rawTag.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1);
            }
            return s.Trim();
        }

        internal static bool TryParseVersion(string? rawTag, out Version? version)
        {
            version = null;
            string normalized = NormalizeVersionLabel(rawTag);
            if (string.IsNullOrEmpty(normalized)) return false;

            // Odetnij sufiks pre-release typu "-beta.1" lub "+meta"
            int suffixIdx = normalized.IndexOfAny(new[] { '-', '+' });
            if (suffixIdx > 0)
            {
                normalized = normalized.Substring(0, suffixIdx);
            }

            if (Version.TryParse(normalized, out Version? parsed))
            {
                version = parsed;
                return true;
            }

            if (int.TryParse(normalized, out int major))
            {
                version = new Version(major, 0);
                return true;
            }

            return false;
        }

        internal static bool IsNewerVersion(string currentTag, string latestTag)
        {
            if (!TryParseVersion(currentTag, out Version? current) || current is null) return false;
            if (!TryParseVersion(latestTag, out Version? latest) || latest is null) return false;

            // Normalizuj brakujące komponenty (np. 2.22 vs 2.22.0) do 4-składnikowej wersji.
            var normCurrent = new Version(
                Math.Max(0, current.Major),
                Math.Max(0, current.Minor),
                Math.Max(0, current.Build),
                Math.Max(0, current.Revision));
            var normLatest = new Version(
                Math.Max(0, latest.Major),
                Math.Max(0, latest.Minor),
                Math.Max(0, latest.Build),
                Math.Max(0, latest.Revision));

            return normLatest > normCurrent;
        }
    }
}
