using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NuGetDependencyReviewer.Services.Configuration
{
    /// <summary>
    /// Deterministic policy governing how individual risk factors map to OverallRisk and UpgradeRecommendation.
    /// </summary>
    public class RiskAggregationPolicy
    {
        public DependencyRisk DocumentedBreakingChangeRisk { get; set; } = DependencyRisk.High;

        public DependencyRisk IncompatibleFrameworkRisk { get; set; } = DependencyRisk.Critical;

        public DependencyRisk MapVulnerabilitySeverity(string? severity)
        {
            return severity?.Trim().ToLowerInvariant() switch
            {
                "critical" => DependencyRisk.Critical,
                "high" => DependencyRisk.High,
                "moderate" or "medium" => DependencyRisk.Medium,
                _ => DependencyRisk.Low
            };
        }

        public DependencyRisk MapUpdateType(UpdateType updateType)
        {
            return updateType switch
            {
                UpdateType.Major => DependencyRisk.Medium,
                UpdateType.Minor => DependencyRisk.Low,
                UpdateType.Patch => DependencyRisk.Low,
                UpdateType.UpToDate => DependencyRisk.Low,
                _ => DependencyRisk.Low
            };
        }

        public DependencyRisk ComputeOverallRisk(
            IEnumerable<RiskFactor> riskFactors,
            DependencyRisk baselineRisk)
        {
            var overall = baselineRisk;

            foreach (var factor in riskFactors.Where(f => f.IsDeterministic))
            {
                if (factor.Severity > overall)
                    overall = factor.Severity;
            }

            return overall;
        }

        public UpgradeRecommendation DetermineRecommendation(
            NugetDependency dependency,
            DependencyRisk overallRisk,
            bool hasIncompatibleFramework,
            bool hasDocumentedBreakingChanges,
            bool isAssessmentComplete)
        {
            // 1. Incompatible target framework -> DeferUpgrade
            if (hasIncompatibleFramework)
                return UpgradeRecommendation.DeferUpgrade;

            // 2. Incomplete required deterministic evidence -> UpgradeAfterInvestigation
            if (!isAssessmentComplete)
                return UpgradeRecommendation.UpgradeAfterInvestigation;

            // 3. Documented breaking changes or major upgrade -> UpgradeWithMigrationPlan
            if (hasDocumentedBreakingChanges || dependency.UpdateType == UpdateType.Major)
                return UpgradeRecommendation.UpgradeWithMigrationPlan;

            // 4. Safe upgrade with complete evidence -> UpgradeImmediately
            if (dependency.IsOutdated)
                return UpgradeRecommendation.UpgradeImmediately;

            // 5. Up-to-date package with no required action -> NoUpgradeRequired
            return UpgradeRecommendation.NoUpgradeRequired;
        }
    }
}
