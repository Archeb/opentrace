using System;
using System.Globalization;
using System.Threading.Tasks;
using Newtonsoft.Json;
using OpenTrace.Infrastructure;

namespace OpenTrace.Services
{
    /// <summary>
    /// 应用程序更新检查服务
    /// </summary>
    public class UpdateService
    {
        private const string GitHubApiUrl = "https://api.github.com/repos/Archeb/opentrace/releases/latest";

        /// <summary>
        /// 检查是否有新版本可用
        /// </summary>
        /// <param name="currentVersion">当前版本号（不含 v 前缀）</param>
        /// <returns>如果有更新返回新版本号，否则返回 null</returns>
        public async Task<string> CheckForUpdateAsync(string currentVersion)
        {
            if (!UserSettings.checkUpdateOnStartup) return null;

            try
            {
                using (var httpClient = new System.Net.Http.HttpClient
                {
                    BaseAddress = new Uri(GitHubApiUrl)
                })
                {
                    httpClient.DefaultRequestHeaders.Add("User-Agent", "OpenTrace");

                    using (var response = await httpClient.GetAsync(""))
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            var result = await response.Content.ReadAsStringAsync();
                            var definition = new { tag_name = "" };
                            var json = JsonConvert.DeserializeAnonymousType(result, definition);
                            string latestVersion = json?.tag_name;

                            Version latestParsed;
                            string latestPrerelease;
                            Version currentParsed;
                            string currentPrerelease;
                            if (TryParseVersion(latestVersion, out latestParsed, out latestPrerelease) &&
                                TryParseVersion(currentVersion, out currentParsed, out currentPrerelease) &&
                                IsNewerVersion(latestParsed, latestPrerelease, currentParsed, currentPrerelease))
                            {
                                return latestVersion;
                            }
                        }
                    }
                }
            }
            catch
            {
                // 静默处理更新检查错误
            }

            return null;
        }

        private static bool TryParseVersion(string versionText, out Version version, out string prerelease)
        {
            version = null;
            prerelease = "";
            if (string.IsNullOrWhiteSpace(versionText))
            {
                return false;
            }

            string normalized = versionText.Trim();
            if (normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized.Substring(1);
            }

            // Strip build metadata (+build) before pre-release (-prerelease) per SemVer 2.0.
            int buildIndex = normalized.IndexOf('+');
            if (buildIndex >= 0)
            {
                normalized = normalized.Substring(0, buildIndex);
            }

            int prereleaseIndex = normalized.IndexOf('-');
            if (prereleaseIndex >= 0)
            {
                prerelease = normalized.Substring(prereleaseIndex + 1).Trim();
                normalized = normalized.Substring(0, prereleaseIndex);
            }

            Version parsed;
            if (!Version.TryParse(normalized, out parsed))
            {
                prerelease = "";
                return false;
            }

            version = new Version(
                parsed.Major,
                parsed.Minor,
                parsed.Build < 0 ? 0 : parsed.Build,
                parsed.Revision < 0 ? 0 : parsed.Revision);
            return true;
        }

        private static bool IsNewerVersion(
            Version latestVersion,
            string latestPrerelease,
            Version currentVersion,
            string currentPrerelease)
        {
            int baseComparison = latestVersion.CompareTo(currentVersion);
            if (baseComparison != 0)
            {
                return baseComparison > 0;
            }

            bool latestIsPrerelease = !string.IsNullOrEmpty(latestPrerelease);
            bool currentIsPrerelease = !string.IsNullOrEmpty(currentPrerelease);

            if (!latestIsPrerelease && !currentIsPrerelease)
            {
                return false;
            }

            if (!latestIsPrerelease)
            {
                return true;
            }

            if (!currentIsPrerelease)
            {
                return false;
            }

            return ComparePrerelease(latestPrerelease, currentPrerelease) > 0;
        }

        private static int ComparePrerelease(string left, string right)
        {
            string[] leftParts = left.Split('.');
            string[] rightParts = right.Split('.');
            int count = Math.Min(leftParts.Length, rightParts.Length);

            for (int i = 0; i < count; i++)
            {
                string leftPart = leftParts[i];
                string rightPart = rightParts[i];
                if (string.Equals(leftPart, rightPart, StringComparison.Ordinal))
                {
                    continue;
                }

                ulong leftNumber;
                ulong rightNumber;
                bool leftIsNumeric = ulong.TryParse(leftPart, NumberStyles.None, CultureInfo.InvariantCulture, out leftNumber);
                bool rightIsNumeric = ulong.TryParse(rightPart, NumberStyles.None, CultureInfo.InvariantCulture, out rightNumber);

                if (leftIsNumeric && rightIsNumeric)
                {
                    return leftNumber.CompareTo(rightNumber);
                }

                if (leftIsNumeric != rightIsNumeric)
                {
                    return leftIsNumeric ? -1 : 1;
                }

                return string.CompareOrdinal(leftPart, rightPart);
            }

            return leftParts.Length.CompareTo(rightParts.Length);
        }
    }
}
