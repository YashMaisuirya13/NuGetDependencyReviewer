using NuGetDependencyReviewer.Models;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Read-only GitHub Pull Request API client.
    /// </summary>
    public interface IGitHubPullRequestClient
    {
        Task<GitHubPullRequest> GetPullRequestAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default);

        Task<GitHubPullRequestFilesResult> GetPullRequestFilesAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default);

        Task<string?> GetFileContentAsync(
            string owner,
            string repository,
            string filePath,
            string commitSha,
            CancellationToken cancellationToken = default);
    }
}
