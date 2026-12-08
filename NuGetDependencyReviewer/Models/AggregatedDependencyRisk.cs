using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Consolidated upgrade risk assessment for a single NuGet dependency.
    /// </summary>
    public class AggregatedDependencyRisk
    {
        public string PackageId { get; set; } = string.Empty;

        public string InstalledVersion { get; set; } = string.Empty;

        public string TargetVersion { get; set; } = string.Empty;

        public DependencyRisk OverallRisk { get; set; } = DependencyRisk.Low;

        public UpgradeRecommendation Recommendation { get; set; } = UpgradeRecommendation.UpgradeAfterInvestigation;

        public List<RiskFactor> RiskFactors { get; set; } = new List<RiskFactor>();

        public bool IsAssessmentComplete { get; set; }

        public bool IsAIReviewAvailable { get; set; }

        public List<string> MissingAnalysisAreas { get; set; } = new List<string>();

        public string Summary { get; set; } = string.Empty;
    }
}
