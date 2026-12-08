using System;

namespace NuGetDependencyReviewer.Services.Configuration
{
    /// <summary>
    /// Configuration options for read-only GitHub Pull Request analysis.
    /// </summary>
    public class GitHubPullRequestOptions
    {
        public string Owner { get; set; } = string.Empty;

        public string Repository { get; set; } = string.Empty;

        public int PullRequestNumber { get; set; }

        public string PersonalAccessToken { get; set; } = string.Empty;

        public string ApiBaseUrl { get; set; } = "https://api.github.com";

        public int MaxRetries { get; set; } = 2;

        public int RetryDelayMilliseconds { get; set; } = 250;

        public int MaxFilePages { get; set; } = 10;

        public void ValidateForAnalysis()
        {
            if (string.IsNullOrWhiteSpace(Owner))
                throw new InvalidOperationException("GitHubPullRequestOptions.Owner is required.");

            if (string.IsNullOrWhiteSpace(Repository))
                throw new InvalidOperationException("GitHubPullRequestOptions.Repository is required.");

            if (PullRequestNumber <= 0)
                throw new InvalidOperationException("GitHubPullRequestOptions.PullRequestNumber must be greater than 0.");

            if (string.IsNullOrWhiteSpace(ApiBaseUrl))
                throw new InvalidOperationException("GitHubPullRequestOptions.ApiBaseUrl is required.");
        }

        public string RedactSecret(string? input)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrWhiteSpace(PersonalAccessToken))
                return input ?? string.Empty;

            return input.Replace(PersonalAccessToken, "[REDACTED]", StringComparison.Ordinal);
        }
    }
}
