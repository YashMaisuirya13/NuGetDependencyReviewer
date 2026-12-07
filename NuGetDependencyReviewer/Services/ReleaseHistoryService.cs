using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Retrieves official release and tag history from GitHub repositories for outdated NuGet packages.
    /// </summary>
    public class ReleaseHistoryService : IReleaseHistoryService
    {
        public const string GitHubClientName = "GitHub";
        private const int MaxReleaseEntries = 50;
        private const int MaxPages = 10;
        private const int MaxDescriptionLength = 1500;

        private static readonly Regex NextLinkRegex = new(
            @"<([^>]+)>;\s*rel=""next""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ReleaseHistoryOptions _options;

        public ReleaseHistoryService(
            IHttpClientFactory httpClientFactory,
            ReleaseHistoryOptions? options = null)
        {
            _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
            _options = options ?? new ReleaseHistoryOptions();
        }

        public async Task<PackageReleaseHistory> GetReleaseHistoryAsync(
            string packageId,
            string? repositoryUrl,
            string installedVersion,
            string latestVersion,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(packageId))
                throw new ArgumentException("Package ID cannot be null or empty.", nameof(packageId));

            if (string.IsNullOrWhiteSpace(repositoryUrl))
            {
                return Unavailable(packageId, repositoryUrl, "Repository URL is missing.");
            }

            if (!TryParseGitHubRepository(repositoryUrl, out var owner, out var repo))
            {
                return Unavailable(
                    packageId,
                    repositoryUrl,
                    $"Unsupported or invalid repository URL '{repositoryUrl}'. Only GitHub repositories are currently supported.");
            }

            var client = _httpClientFactory.CreateClient(GitHubClientName);

            // 1. Try GitHub Releases API with exhaustive pagination
            var releasesUrl = $"https://api.github.com/repos/{owner}/{repo}/releases?per_page=100";
            var releasesResult = await FetchAllReleasesAsync(client, owner, repo, releasesUrl, cancellationToken);

            if (!releasesResult.Success)
            {
                return Unavailable(packageId, repositoryUrl, releasesResult.ErrorReason!);
            }

            if (releasesResult.Entries.Count > 0)
            {
                var (relevant, isFilteringUncertain) = FilterRelevantEntries(
                    releasesResult.Entries, packageId, installedVersion, latestVersion);

                if (relevant.Count == 0)
                {
                    return Unavailable(
                        packageId,
                        repositoryUrl,
                        $"No matching GitHub releases found for package '{packageId}' between {installedVersion} and {latestVersion}.");
                }

                return new PackageReleaseHistory
                {
                    PackageId = packageId,
                    RepositoryUrl = repositoryUrl,
                    IsAvailable = true,
                    SourceType = "GitHubRelease",
                    IsPaginationExhausted = releasesResult.IsPaginationExhausted,
                    IsFilteringUncertain = isFilteringUncertain,
                    Releases = relevant
                };
            }

            // 2. Fallback to GitHub Tags API with exhaustive pagination when no releases exist
            var tagsUrl = $"https://api.github.com/repos/{owner}/{repo}/tags?per_page=100";
            var tagsResult = await FetchAllTagsAsync(client, owner, repo, tagsUrl, cancellationToken);

            if (!tagsResult.Success)
            {
                return Unavailable(packageId, repositoryUrl, tagsResult.ErrorReason!);
            }

            if (tagsResult.Entries.Count == 0)
            {
                return Unavailable(packageId, repositoryUrl, "No GitHub releases or tags found for this repository.");
            }

            var (relevantTags, isTagFilteringUncertain) = FilterRelevantEntries(
                tagsResult.Entries, packageId, installedVersion, latestVersion);

            if (relevantTags.Count == 0)
            {
                return Unavailable(
                    packageId,
                    repositoryUrl,
                    $"No matching GitHub tags found for package '{packageId}' between {installedVersion} and {latestVersion}.");
            }

            return new PackageReleaseHistory
            {
                PackageId = packageId,
                RepositoryUrl = repositoryUrl,
                IsAvailable = true,
                SourceType = "GitHubTag",
                IsPaginationExhausted = tagsResult.IsPaginationExhausted,
                IsFilteringUncertain = isTagFilteringUncertain,
                Releases = relevantTags
            };
        }

        private static async Task<(bool Success, List<ReleaseEntry> Entries, bool IsPaginationExhausted, string? ErrorReason)>
            FetchAllReleasesAsync(
                HttpClient client,
                string owner,
                string repo,
                string initialUrl,
                CancellationToken cancellationToken)
        {
            var allReleases = new List<ReleaseEntry>();
            string? nextUrl = initialUrl;
            var pageCount = 0;

            while (!string.IsNullOrEmpty(nextUrl) && pageCount < MaxPages)
            {
                pageCount++;
                var fetch = await FetchGitHubJsonAsync(client, nextUrl, cancellationToken);
                if (!fetch.Success)
                {
                    if (allReleases.Count == 0)
                        return (false, allReleases, false, fetch.ErrorReason);

                    // Partial pagination: return what we collected, but mark pagination NOT exhausted.
                    return (true, allReleases, false, null);
                }

                try
                {
                    using var doc = JsonDocument.Parse(fetch.Json!);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        if (allReleases.Count == 0)
                            return (false, allReleases, false, "Malformed JSON response from GitHub releases API.");

                        return (true, allReleases, false, null);
                    }

                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                            continue;

                        var tag = item.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
                        var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                        var body = item.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;
                        var htmlUrl = item.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;

                        DateTimeOffset? publishedAt = null;
                        if (item.TryGetProperty("published_at", out var pubProp) &&
                            pubProp.ValueKind == JsonValueKind.String &&
                            DateTimeOffset.TryParse(pubProp.GetString(), out var parsedDate))
                        {
                            publishedAt = parsedDate;
                        }

                        var title = !string.IsNullOrWhiteSpace(name) ? name.Trim() : tag;
                        var description = string.IsNullOrWhiteSpace(body) ? null : body.Trim();
                        if (description != null && description.Length > MaxDescriptionLength)
                            description = description[..MaxDescriptionLength] + "...";

                        var sourceUrl = !string.IsNullOrWhiteSpace(htmlUrl)
                            ? htmlUrl!
                            : $"https://github.com/{owner}/{repo}/releases/tag/{Uri.EscapeDataString(tag)}";

                        allReleases.Add(new ReleaseEntry
                        {
                            Title = title,
                            Tag = tag,
                            Description = description,
                            PublishedAt = publishedAt,
                            SourceUrl = sourceUrl,
                            IsPrerelease = item.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True,
                            IsTagOnly = false
                        });
                    }
                }
                catch (JsonException)
                {
                    if (allReleases.Count == 0)
                        return (false, allReleases, false, "Malformed JSON response from GitHub releases API.");

                    return (true, allReleases, false, null);
                }

                nextUrl = fetch.NextPageUrl;
            }

            var isExhausted = string.IsNullOrEmpty(nextUrl);
            return (true, allReleases, isExhausted, null);
        }

        private static async Task<(bool Success, List<ReleaseEntry> Entries, bool IsPaginationExhausted, string? ErrorReason)>
            FetchAllTagsAsync(
                HttpClient client,
                string owner,
                string repo,
                string initialUrl,
                CancellationToken cancellationToken)
        {
            var allTags = new List<ReleaseEntry>();
            string? nextUrl = initialUrl;
            var pageCount = 0;

            while (!string.IsNullOrEmpty(nextUrl) && pageCount < MaxPages)
            {
                pageCount++;
                var fetch = await FetchGitHubJsonAsync(client, nextUrl, cancellationToken);
                if (!fetch.Success)
                {
                    if (allTags.Count == 0)
                        return (false, allTags, false, fetch.ErrorReason);

                    return (true, allTags, false, null);
                }

                try
                {
                    using var tagsDoc = JsonDocument.Parse(fetch.Json!);
                    if (tagsDoc.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        if (allTags.Count == 0)
                            return (false, allTags, false, "Malformed JSON response from GitHub tags API.");

                        return (true, allTags, false, null);
                    }

                    foreach (var item in tagsDoc.RootElement.EnumerateArray())
                    {
                        var tagName = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                        if (string.IsNullOrWhiteSpace(tagName))
                            continue;

                        allTags.Add(new ReleaseEntry
                        {
                            Title = tagName,
                            Tag = tagName,
                            Description = null,
                            PublishedAt = null,
                            SourceUrl = $"https://github.com/{owner}/{repo}/releases/tag/{Uri.EscapeDataString(tagName)}",
                            IsPrerelease = tagName.Contains('-'),
                            IsTagOnly = true
                        });
                    }
                }
                catch (JsonException)
                {
                    if (allTags.Count == 0)
                        return (false, allTags, false, "Malformed JSON response from GitHub tags API.");

                    return (true, allTags, false, null);
                }

                nextUrl = fetch.NextPageUrl;
            }

            var isExhausted = string.IsNullOrEmpty(nextUrl);
            return (true, allTags, isExhausted, null);
        }

        private static async Task<(bool Success, string? Json, string? NextPageUrl, string? ErrorReason)> FetchGitHubJsonAsync(
            HttpClient client,
            string url,
            CancellationToken cancellationToken)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!request.Headers.UserAgent.Any())
                    request.Headers.UserAgent.ParseAdd("NuGetDependencyReviewer/1.0");
                if (!request.Headers.Accept.Any())
                    request.Headers.Accept.ParseAdd("application/vnd.github+json");

                var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
                if (!string.IsNullOrWhiteSpace(token))
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

                using var response = await client.SendAsync(request, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return (false, null, null, "GitHub repository not found (HTTP 404).");
                }

                if (IsRateLimited(response, body))
                {
                    return (false, null, null, "GitHub API rate limit exceeded.");
                }

                if (!response.IsSuccessStatusCode)
                {
                    return (false, null, null, $"GitHub API returned HTTP {(int)response.StatusCode} ({response.StatusCode}).");
                }

                if (string.IsNullOrWhiteSpace(body))
                {
                    return (false, null, null, "GitHub API returned an empty response.");
                }

                string? nextPageUrl = null;
                if (response.Headers.TryGetValues("Link", out var linkValues))
                {
                    var linkHeader = string.Join(",", linkValues);
                    var match = NextLinkRegex.Match(linkHeader);
                    if (match.Success)
                        nextPageUrl = match.Groups[1].Value;
                }

                return (true, body, nextPageUrl, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpRequestException ex)
            {
                return (false, null, null, $"Failed to reach GitHub API: {ex.Message}");
            }
            catch (TaskCanceledException)
            {
                return (false, null, null, "GitHub API request timed out.");
            }
        }

        private static bool IsRateLimited(HttpResponseMessage response, string body)
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return true;

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) &&
                    values.Any(v => v.Trim() == "0"))
                {
                    return true;
                }

                if (body.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        internal static bool TryParseGitHubRepository(string repositoryUrl, out string owner, out string repo)
        {
            owner = string.Empty;
            repo = string.Empty;

            var trimmed = repositoryUrl.Trim();
            if (trimmed.StartsWith("git+", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[4..];

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
                return false;

            if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2)
                return false;

            owner = segments[0];
            repo = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)
                ? segments[1][..^4]
                : segments[1];

            return !string.IsNullOrWhiteSpace(owner) && !string.IsNullOrWhiteSpace(repo);
        }

        private (List<ReleaseEntry> Entries, bool IsFilteringUncertain) FilterRelevantEntries(
            List<ReleaseEntry> entries,
            string packageId,
            string installedVersion,
            string latestVersion)
        {
            var packageEntries = entries
                .Where(e => IsEntryForPackage(e, packageId))
                .ToList();

            if (packageEntries.Count == 0)
                return (new List<ReleaseEntry>(), false);

            var hasOtherPackagePrefixes = entries.Count > packageEntries.Count;
            var hasGenericTags = packageEntries.Any(e => IsGenericVersionTag(e.Tag?.Trim() ?? string.Empty));
            var isUncertain = hasOtherPackagePrefixes && hasGenericTags;

            var hasInstalled = TryExtractVersion(installedVersion, out var installed);
            var hasLatest = TryExtractVersion(latestVersion, out var latest);

            if (hasInstalled && hasLatest)
            {
                var matched = packageEntries
                    .Where(e => TryExtractVersion(e.Tag, out var tagVer) &&
                                tagVer >= installed &&
                                tagVer <= latest)
                    .Take(MaxReleaseEntries)
                    .ToList();
                return (matched, isUncertain);
            }

            if (hasLatest)
            {
                var matched = packageEntries
                    .Where(e => TryExtractVersion(e.Tag, out var tagVer) && tagVer == latest)
                    .Take(MaxReleaseEntries)
                    .ToList();
                return (matched, isUncertain);
            }

            return (new List<ReleaseEntry>(), true);
        }

        private bool IsEntryForPackage(ReleaseEntry entry, string packageId)
        {
            var tag = entry.Tag?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(tag))
                return false;

            // Exclude if title explicitly names a sub-package (e.g. "Serilog.Sinks.Debug 2.0.0" when packageId is "Serilog")
            if (!string.IsNullOrWhiteSpace(entry.Title) &&
                entry.Title.Trim().StartsWith(packageId + ".", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // 1. Check configurable per-package tag prefixes (e.g., "serilog-", "serilog/")
            if (_options.PackageTagPrefixes.TryGetValue(packageId, out var customPrefixes))
            {
                foreach (var prefix in customPrefixes)
                {
                    if (!string.IsNullOrEmpty(prefix) &&
                        tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var remainder = tag[prefix.Length..];
                        if (StartsWithVersion(remainder))
                            return true;
                    }
                }
            }

            // 2. Check standard package-prefixed tags: "{packageId}<sep><version>"
            // Note: '.' is intentionally excluded from separators so "Serilog.Sinks.Debug-2.0.0" does not match "Serilog".
            if (tag.StartsWith(packageId, StringComparison.OrdinalIgnoreCase) && tag.Length > packageId.Length)
            {
                var sep = tag[packageId.Length];
                if (sep is '-' or '/' or '@' or '_' or ' ')
                {
                    var remainder = tag[(packageId.Length + 1)..];
                    if (StartsWithVersion(remainder))
                        return true;
                }
            }

            // 3. Check unprefixed generic version tags (e.g. "v4.4.2", "4.4.2", "release-4.4.2")
            return IsGenericVersionTag(tag);
        }

        private bool IsGenericVersionTag(string tag)
        {
            if (char.IsDigit(tag[0]))
                return true;

            foreach (var prefix in _options.GenericVersionPrefixes)
            {
                if (!string.IsNullOrEmpty(prefix) &&
                    tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var remainder = tag[prefix.Length..];
                    if (remainder.Length > 0 && char.IsDigit(remainder[0]))
                        return true;
                }
            }

            return false;
        }

        private bool StartsWithVersion(string remainder)
        {
            if (string.IsNullOrWhiteSpace(remainder))
                return false;

            if (char.IsDigit(remainder[0]))
                return true;

            if ((remainder[0] is 'v' or 'V') && remainder.Length > 1 && char.IsDigit(remainder[1]))
                return true;

            return false;
        }

        private static bool TryExtractVersion(string input, out Version version)
        {
            version = new Version(0, 0, 0);
            if (string.IsNullOrWhiteSpace(input))
                return false;

            var match = Regex.Match(input, @"(\d+\.\d+(?:\.\d+)?(?:\.\d+)?)");
            if (!match.Success)
                return false;

            if (!Version.TryParse(match.Groups[1].Value, out var parsed))
                return false;

            version = new Version(
                parsed.Major,
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build),
                Math.Max(0, parsed.Revision));
            return true;
        }

        private static PackageReleaseHistory Unavailable(string packageId, string? repositoryUrl, string reason)
        {
            return new PackageReleaseHistory
            {
                PackageId = packageId,
                RepositoryUrl = repositoryUrl,
                IsAvailable = false,
                SourceType = "Unavailable",
                UnavailableReason = reason
            };
        }
    }
}
