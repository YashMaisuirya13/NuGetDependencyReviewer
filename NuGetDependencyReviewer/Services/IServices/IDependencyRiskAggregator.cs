using NuGetDependencyReviewer.Models;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Aggregates findings from all deterministic and AI-assisted analyzers into a consolidated
    /// upgrade risk assessment for each NuGet dependency.
    /// </summary>
    public interface IDependencyRiskAggregator
    {
        List<AggregatedDependencyRisk> Aggregate(
            DependencyReviewResult reviewResult,
            EvidenceAwareReviewResult? aiReviewResult = null);
    }
}
