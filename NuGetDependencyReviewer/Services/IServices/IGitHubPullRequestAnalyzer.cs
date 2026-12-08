using NuGetDependencyReviewer.Models;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Orchestrates read-only GitHub Pull Request dependency analysis.
    /// </summary>
    public interface IGitHubPullRequestAnalyzer
    {
        Task<PullRequestAnalysisResult> AnalyzeAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default);
    }
}
