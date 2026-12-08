using NuGetDependencyReviewer.Models;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Connects GitHub PR dependency extraction to the existing NuGet evidence,
    /// release, compatibility, risk, AI, and upgrade planning pipeline.
    /// </summary>
    public interface IPullRequestReviewPipeline
    {
        Task<PullRequestAnalysisResult> ExecuteAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default);
    }
}
