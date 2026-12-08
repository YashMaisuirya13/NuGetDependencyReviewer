using NuGetDependencyReviewer.Models;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Generates a deterministic, validated, ordered NuGet package upgrade plan
    /// from aggregated risk and compatibility analysis results.
    /// </summary>
    public interface IUpgradePlanningEngine
    {
        UpgradePlan CreatePlan(
            string projectPath,
            DependencyReviewResult reviewResult,
            EvidenceAwareReviewResult? aiReviewResult = null);
    }
}
