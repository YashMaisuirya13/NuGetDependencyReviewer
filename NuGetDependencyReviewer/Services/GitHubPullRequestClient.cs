using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Read-only GitHub Pull Request API client using IHttpClientFactory with
    /// differentiated error handling, bounded transient retries, pagination, and token redaction.
    /// </summary>
    public class GitHubPullRequestClient : IGitHubPullRequestClient
    {
        private static readonly Regex NextLinkRegex = new(
            @"<([^>]+)>;\s*rel=""next""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly GitHubPullRequestOptions _options;

        public GitHubPullRequestClient(
            IHttpClientFactory httpClientFactory,
            GitHubPullRequestOptions options)
        {
            _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public async Task<GitHubPullRequest> GetPullRequestAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default)
        {
            ValidateRepoArgs(owner, repository, pullRequestNumber);

            var baseUrl = _options.ApiBaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repository)}/pulls/{pullRequestNumber}";

            var response = await SendWithRetryAsync(url, acceptRaw: false, allowNotFound: false, cancellationToken);
            using var doc = JsonDocument.Parse(response.Body!);
            var root = doc.RootElement;

            return new GitHubPullRequest
            {
                Number = root.TryGetProperty("number", out var numProp) ? numProp.GetInt32() : pullRequestNumber,
                Title = root.TryGetProperty("title", out var titleProp) ? titleProp.GetString() ?? string.Empty : string.Empty,
                HtmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? string.Empty : string.Empty,
                SourceBranch = root.TryGetProperty("head", out var headEl) && headEl.TryGetProperty("ref", out var hRef)
                    ? hRef.GetString() ?? string.Empty
                    : string.Empty,
                HeadCommitSha = root.TryGetProperty("head", out var headEl2) && headEl2.TryGetProperty("sha", out var hSha)
                    ? hSha.GetString() ?? string.Empty
                    : string.Empty,
                TargetBranch = root.TryGetProperty("base", out var baseEl) && baseEl.TryGetProperty("ref", out var bRef)
                    ? bRef.GetString() ?? string.Empty
                    : string.Empty,
                BaseCommitSha = root.TryGetProperty("base", out var baseEl2) && baseEl2.TryGetProperty("sha", out var bSha)
                    ? bSha.GetString() ?? string.Empty
                    : string.Empty
            };
        }

        public async Task<GitHubPullRequestFilesResult> GetPullRequestFilesAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default)
        {
            ValidateRepoArgs(owner, repository, pullRequestNumber);

            var baseUrl = _options.ApiBaseUrl.TrimEnd('/');
            string? nextUrl = $"{baseUrl}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repository)}/pulls/{pullRequestNumber}/files?per_page=100";

            var files = new List<GitHubPullRequestFile>();
            var pageCount = 0;

            while (!string.IsNullOrEmpty(nextUrl) && pageCount < _options.MaxFilePages)
            {
                pageCount++;
                var response = await SendWithRetryAsync(nextUrl, acceptRaw: false, allowNotFound: false, cancellationToken);

                using var doc = JsonDocument.Parse(response.Body!);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    throw new GitHubApiException(
                        "Malformed JSON response from GitHub pull request files API.",
                        HttpStatusCode.BadGateway);
                }

                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var filename = item.TryGetProperty("filename", out var fnProp) ? fnProp.GetString() ?? string.Empty : string.Empty;
                    var previousFilename = item.TryGetProperty("previous_filename", out var prevProp) ? prevProp.GetString() : null;
                    var status = item.TryGetProperty("status", out var statusProp) ? statusProp.GetString() : null;

                    files.Add(new GitHubPullRequestFile
                    {
                        FilePath = filename,
                        PreviousFileName = string.IsNullOrWhiteSpace(previousFilename) ? null : previousFilename,
                        ChangeType = MapChangeType(status)
                    });
                }

                nextUrl = response.NextPageUrl;
            }

            return new GitHubPullRequestFilesResult
            {
                Files = files,
                IsPaginationComplete = string.IsNullOrEmpty(nextUrl)
            };
        }

        public async Task<string?> GetFileContentAsync(
            string owner,
            string repository,
            string filePath,
            string commitSha,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Owner cannot be null or empty.", nameof(owner));
            if (string.IsNullOrWhiteSpace(repository))
                throw new ArgumentException("Repository cannot be null or empty.", nameof(repository));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));
            if (string.IsNullOrWhiteSpace(commitSha))
                throw new ArgumentException("Commit SHA cannot be null or empty.", nameof(commitSha));

            var escapedPath = string.Join("/",
                filePath.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

            var baseUrl = _options.ApiBaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repository)}/contents/{escapedPath}?ref={Uri.EscapeDataString(commitSha)}";

            var response = await SendWithRetryAsync(url, acceptRaw: true, allowNotFound: true, cancellationToken);
            if (response.NotFound)
                return null;

            var body = response.Body ?? string.Empty;

            // If GitHub returned JSON with base64 content instead of raw text, decode it cleanly
            if (body.TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("content", out var contentProp) &&
                        doc.RootElement.TryGetProperty("encoding", out var encodingProp) &&
                        string.Equals(encodingProp.GetString(), "base64", StringComparison.OrdinalIgnoreCase))
                    {
                        var base64 = (contentProp.GetString() ?? string.Empty).Replace("\n", "").Replace("\r", "");
                        var bytes = Convert.FromBase64String(base64);
                        return Encoding.UTF8.GetString(bytes);
                    }
                }
                catch (JsonException)
                {
                    // Fall back to returning body directly
                }
            }

            return body;
        }

        private async Task<(bool NotFound, string? Body, string? NextPageUrl)> SendWithRetryAsync(
            string url,
            bool acceptRaw,
            bool allowNotFound,
            CancellationToken cancellationToken)
        {
            var client = _httpClientFactory.CreateClient(ReleaseHistoryService.GitHubClientName);
            var maxAttempts = Math.Max(1, _options.MaxRetries + 1);

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.UserAgent.ParseAdd("NuGetDependencyReviewer/1.0");
                    request.Headers.Accept.ParseAdd(acceptRaw
                        ? "application/vnd.github.raw+json"
                        : "application/vnd.github+json");

                    if (!string.IsNullOrWhiteSpace(_options.PersonalAccessToken))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.PersonalAccessToken);
                    }

                    using var response = await client.SendAsync(request, cancellationToken);
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);

                    if (response.StatusCode == HttpStatusCode.NotFound && allowNotFound)
                        return (true, null, null);

                    if (response.IsSuccessStatusCode)
                    {
                        string? nextPageUrl = null;
                        if (response.Headers.TryGetValues("Link", out var linkValues))
                        {
                            var linkHeader = string.Join(",", linkValues);
                            var match = NextLinkRegex.Match(linkHeader);
                            if (match.Success)
                                nextPageUrl = match.Groups[1].Value;
                        }

                        return (false, body, nextPageUrl);
                    }

                    if (IsTransientStatus(response.StatusCode) && attempt < maxAttempts)
                    {
                        await DelayForRetryAsync(attempt, cancellationToken);
                        continue;
                    }

                    throw CreateExceptionForStatus(response, body);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (HttpRequestException ex) when (attempt < maxAttempts)
                {
                    await DelayForRetryAsync(attempt, cancellationToken);
                    if (attempt == maxAttempts)
                    {
                        throw new GitHubApiException(
                            _options.RedactSecret($"Failed to call GitHub API: {ex.Message}"),
                            HttpStatusCode.ServiceUnavailable,
                            ex);
                    }
                }
                catch (HttpRequestException ex)
                {
                    throw new GitHubApiException(
                        _options.RedactSecret($"Failed to call GitHub API: {ex.Message}"),
                        HttpStatusCode.ServiceUnavailable,
                        ex);
                }
            }

            throw new GitHubApiException("GitHub API request failed after retries.", HttpStatusCode.ServiceUnavailable);
        }

        private async Task DelayForRetryAsync(int attempt, CancellationToken cancellationToken)
        {
            if (_options.RetryDelayMilliseconds <= 0)
                return;

            var delay = TimeSpan.FromMilliseconds(_options.RetryDelayMilliseconds * attempt);
            await Task.Delay(delay, cancellationToken);
        }

        private GitHubApiException CreateExceptionForStatus(HttpResponseMessage response, string body)
        {
            var statusCode = response.StatusCode;
            var apiMessage = ExtractGitHubMessage(body);
            var detail = string.IsNullOrWhiteSpace(apiMessage) ? statusCode.ToString() : apiMessage;

            if (statusCode == HttpStatusCode.Unauthorized)
            {
                return new GitHubAuthenticationException(
                    _options.RedactSecret($"GitHub authentication failed (HTTP 401): {detail}"));
            }

            if (statusCode == HttpStatusCode.TooManyRequests)
            {
                var resetAt = TryParseRateLimitReset(response);
                return new GitHubRateLimitException(
                    _options.RedactSecret($"GitHub API rate limit / throttling exceeded (HTTP 429): {detail}"),
                    statusCode,
                    resetAt);
            }

            if (statusCode == HttpStatusCode.Forbidden)
            {
                if (IsRateLimitForbidden(response, body))
                {
                    var resetAt = TryParseRateLimitReset(response);
                    return new GitHubRateLimitException(
                        _options.RedactSecret($"GitHub API rate limit exceeded (HTTP 403): {detail}"),
                        statusCode,
                        resetAt);
                }

                return new GitHubPermissionException(
                    _options.RedactSecret($"GitHub permission denied (HTTP 403): {detail}"));
            }

            if (statusCode == HttpStatusCode.NotFound)
            {
                return new GitHubResourceNotFoundException(
                    _options.RedactSecret($"GitHub resource not found (HTTP 404): {detail}"));
            }

            return new GitHubApiException(
                _options.RedactSecret($"GitHub API returned HTTP {(int)statusCode} ({statusCode}): {detail}"),
                statusCode);
        }

        private static bool IsRateLimitForbidden(HttpResponseMessage response, string body)
        {
            if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
                remaining.Any(v => v.Trim() == "0"))
            {
                return true;
            }

            if (response.Headers.Contains("Retry-After"))
                return true;

            return body.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
        }

        private static DateTimeOffset? TryParseRateLimitReset(HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values))
            {
                var raw = values.FirstOrDefault()?.Trim();
                if (long.TryParse(raw, out var unixSeconds))
                    return DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            }

            return null;
        }

        private static string? ExtractGitHubMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("message", out var msgProp))
                    return msgProp.GetString();
            }
            catch (JsonException)
            {
                // Ignore non-JSON error bodies
            }

            return null;
        }

        private static bool IsTransientStatus(HttpStatusCode statusCode)
        {
            return statusCode is HttpStatusCode.RequestTimeout
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;
        }

        private static PullRequestFileChangeType MapChangeType(string? status)
        {
            return status?.Trim().ToLowerInvariant() switch
            {
                "added" => PullRequestFileChangeType.Added,
                "modified" => PullRequestFileChangeType.Modified,
                "removed" or "deleted" => PullRequestFileChangeType.Deleted,
                "renamed" => PullRequestFileChangeType.Renamed,
                _ => PullRequestFileChangeType.Other
            };
        }

        private static void ValidateRepoArgs(string owner, string repository, int pullRequestNumber)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Owner cannot be null or empty.", nameof(owner));
            if (string.IsNullOrWhiteSpace(repository))
                throw new ArgumentException("Repository cannot be null or empty.", nameof(repository));
            if (pullRequestNumber <= 0)
                throw new ArgumentOutOfRangeException(nameof(pullRequestNumber), "Pull request number must be greater than 0.");
        }
    }
}
