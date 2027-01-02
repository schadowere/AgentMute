using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AIOverseer
{
    public class UpdateCheckResult
    {
        public bool UpdateAvailable { get; set; }
        public string CurrentVersion { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseUrl { get; set; }
        public string ReleaseNotes { get; set; }
        public DateTime CheckedAtUtc { get; set; }
    }

    /// <summary>
    /// Update checker supporting official GitHub Releases plus optional static HTTPS `version.json` manifest.
    /// Strict HTTPS + trusted host allowlist + redirects disabled.
    /// </summary>
    public class UpdateService
    {
        public const string CurrentAppVersion = "1.3.0";
        public const string DefaultRepoSlug = "schadowere/AIOverseer";
        /// <summary>Repo name before the rename. Saved configs still contain it, and the update check does not follow redirects.</summary>
        public const string LegacyRepoSlug = "schadowere/AgentMute";
        public const string DefaultManifestUrl = "";
        public const string RepoUrl = "https://github.com/schadowere/AIOverseer";
        public const string SupportUrl = "https://ko-fi.com/schadowere";

        private static readonly string[] AllowedUpdateHosts = new string[]
        {
            "github.com"
        };

        private static readonly HttpClient Http = CreateClient();
        private static readonly Regex RepoSlugRegex = new Regex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
        private UpdateCheckResult _lastResult;

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            var c = new HttpClient(handler);
            c.Timeout = TimeSpan.FromSeconds(8);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("AIOverseer/" + CurrentAppVersion);
            c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return c;
        }

        public static bool IsValidRepoSlug(string repoSlug)
        {
            if (string.IsNullOrWhiteSpace(repoSlug)) return false;
            string s = repoSlug.Trim().Trim('/');
            if (s.Contains("..")) return false;
            return RepoSlugRegex.IsMatch(s);
        }

        public UpdateCheckResult LastResult { get { return _lastResult; } }

        public Task<UpdateCheckResult> CheckForUpdatesAsync(string repoSlug, bool force)
        {
            return CheckForUpdatesAsync(DefaultManifestUrl, repoSlug, force);
        }

        public async Task<UpdateCheckResult> CheckForUpdatesAsync(string manifestUrl, string repoSlug, bool force)
        {
            if (!force && _lastResult != null && (DateTime.UtcNow - _lastResult.CheckedAtUtc).TotalHours < 12)
            {
                return _lastResult;
            }

            // 1. Optional custom GitHub repo override if explicitly configured
            if (!string.IsNullOrWhiteSpace(repoSlug))
            {
                string cleanSlug = repoSlug.Trim().Trim('/');
                if (IsValidRepoSlug(cleanSlug))
                {
                    try
                    {
                        string ghUrl = "https://api.github.com/repos/" + cleanSlug + "/releases/latest";
                        using (var req = new HttpRequestMessage(HttpMethod.Get, ghUrl))
                        {
                            req.Headers.Accept.Clear();
                            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                            using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                            {
                                if (resp.IsSuccessStatusCode)
                                {
                                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                    var parsed = ParseGitHubReleaseJson(body, CurrentAppVersion);
                                    if (parsed != null)
                                    {
                                        _lastResult = parsed;
                                        return parsed;
                                    }
                                }
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }

            // 2. Commercial static HTTPS `version.json` manifest
            if (!string.IsNullOrWhiteSpace(manifestUrl) && IsSafeTrustedHttpsUrl(manifestUrl))
            {
                try
                {
                    using (var resp = await Http.GetAsync(manifestUrl.Trim()).ConfigureAwait(false))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var parsed = ParseManifestJson(body, CurrentAppVersion);
                            if (parsed != null)
                            {
                                _lastResult = parsed;
                                return parsed;
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            return _lastResult;
        }

        public static UpdateCheckResult ParseManifestJson(string json, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
                var dict = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (dict == null) return null;

                object verObj, urlObj, notesObj;
                string ver = dict.TryGetValue("version", out verObj) && verObj != null ? verObj.ToString().Trim() : "";
                string dlUrl = dict.TryGetValue("download_url", out urlObj) && urlObj != null ? urlObj.ToString().Trim() : "";
                string notes = dict.TryGetValue("notes", out notesObj) && notesObj != null ? notesObj.ToString().Trim() : "";

                if (string.IsNullOrEmpty(ver)) return null;
                bool newer = IsNewerVersion(currentVersion, ver);
                return new UpdateCheckResult
                {
                    UpdateAvailable = newer,
                    CurrentVersion = NormalizeVersionTag(currentVersion),
                    LatestVersion = NormalizeVersionTag(ver),
                    ReleaseUrl = IsSafeTrustedHttpsUrl(dlUrl) ? dlUrl : "",
                    ReleaseNotes = TextHelpers.TruncateSafe(notes, 300, "..."),
                    CheckedAtUtc = DateTime.UtcNow
                };
            }
            catch
            {
                return null;
            }
        }

        public static UpdateCheckResult ParseGitHubReleaseJson(string json, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                var dict = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (dict == null) return null;

                object tagObj, htmlObj, bodyObj;
                string tag = dict.TryGetValue("tag_name", out tagObj) && tagObj != null ? tagObj.ToString().Trim() : "";
                string htmlUrl = dict.TryGetValue("html_url", out htmlObj) && htmlObj != null ? htmlObj.ToString().Trim() : "";
                string notes = dict.TryGetValue("body", out bodyObj) && bodyObj != null ? bodyObj.ToString().Trim() : "";

                if (string.IsNullOrEmpty(tag)) return null;

                bool newer = IsNewerVersion(currentVersion, tag);
                return new UpdateCheckResult
                {
                    UpdateAvailable = newer,
                    CurrentVersion = NormalizeVersionTag(currentVersion),
                    LatestVersion = NormalizeVersionTag(tag),
                    ReleaseUrl = IsSafeTrustedHttpsUrl(htmlUrl) ? htmlUrl : "",
                    ReleaseNotes = TextHelpers.TruncateSafe(notes, 300, "..."),
                    CheckedAtUtc = DateTime.UtcNow
                };
            }
            catch
            {
                return null;
            }
        }

        public static bool IsNewerVersion(string currentRaw, string candidateRaw)
        {
            Version cur, cand;
            if (!TryParseSemVer(currentRaw, out cur) || !TryParseSemVer(candidateRaw, out cand))
            {
                return false;
            }
            return cand > cur;
        }

        public static string NormalizeVersionTag(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            return s;
        }

        private static bool TryParseSemVer(string raw, out Version ver)
        {
            ver = null;
            string clean = NormalizeVersionTag(raw);
            return Version.TryParse(clean, out ver);
        }

        public static bool IsSafeTrustedHttpsUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps) return false;
            string host = (uri.Host ?? "").ToLowerInvariant();
            foreach (var allowed in AllowedUpdateHosts)
            {
                if (host == allowed || host.EndsWith("." + allowed)) return true;
            }
            return false;
        }

        public static void OpenReleasePage(UpdateCheckResult result)
        {
            if (result == null || !IsSafeTrustedHttpsUrl(result.ReleaseUrl)) return;
            try
            {
                Process.Start(new ProcessStartInfo(result.ReleaseUrl) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        public static string RunSelfTest()
        {
            string mockManifest = @"{""version"":""1.1.0"",""download_url"":""https://github.com/schadowere/AIOverseer/releases/download/v1.1.0/AIOverseer.exe"",""notes"":""Bugfixes""}";
            var mRes = ParseManifestJson(mockManifest, "1.0.0");
            if (mRes == null || !mRes.UpdateAvailable || mRes.LatestVersion != "1.1.0" || mRes.ReleaseUrl != "https://github.com/schadowere/AIOverseer/releases/download/v1.1.0/AIOverseer.exe")
            {
                return "FAIL: Manifest JSON parsing failed";
            }

            string mockGh = @"{""tag_name"":""v1.2.0"",""html_url"":""https://github.com/example/agentmute/releases/tag/v1.2.0"",""body"":""New features""}";
            var res = ParseGitHubReleaseJson(mockGh, "1.0.0");
            if (res == null || !res.UpdateAvailable || res.LatestVersion != "1.2.0" || string.IsNullOrEmpty(res.ReleaseUrl))
            {
                return "FAIL: GitHub release parsing failed";
            }
            if (IsNewerVersion("1.2.0", "v1.2.0") || IsNewerVersion("1.3.0", "v1.2.9"))
            {
                return "FAIL: False positive version comparison";
            }
            string badUrl = @"{""version"":""2.0.0"",""download_url"":""https://evil.example.com/phish""}";
            var resBad = ParseManifestJson(badUrl, "1.0.0");
            if (resBad == null || !string.IsNullOrEmpty(resBad.ReleaseUrl))
            {
                return "FAIL: Untrusted download_url host not rejected";
            }
            if (IsValidRepoSlug("../evil/repo") || IsValidRepoSlug("a/b/c") || !IsValidRepoSlug("user-1/agentmute-app"))
            {
                return "FAIL: RepoSlug regex validation failed";
            }
            return "PASS: Manifest JSON + GitHub SemVer + Trusted HTTPS host guard OK";
        }
    }
}
