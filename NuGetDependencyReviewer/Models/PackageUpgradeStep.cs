using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents an ordered upgrade step for a single NuGet package.
    /// </summary>
    public class PackageUpgradeStep
    {
        public int StepNumber { get; set; }

        public string PackageId { get; set; } = string.Empty;

        public string InstalledVersion { get; set; } = string.Empty;

        public string TargetVersion { get; set; } = string.Empty;

        public UpgradePriority Priority { get; set; } = UpgradePriority.Normal;

        public UpgradeRecommendation Recommendation { get; set; } = UpgradeRecommendation.UpgradeAfterInvestigation;

        public DependencyRisk OverallRisk { get; set; } = DependencyRisk.Low;

        public string PositionReason { get; set; } = string.Empty;

        public string? GroupKey { get; set; }

        public List<UpgradeDependency> Dependencies { get; set; } = new List<UpgradeDependency>();

        public List<MigrationAction> MigrationActions { get; set; } = new List<MigrationAction>();

        public List<UpgradeTestRecommendation> TestingRecommendations { get; set; } = new List<UpgradeTestRecommendation>();

        public List<string> Prerequisites { get; set; } = new List<string>();

        public bool IsBlocked { get; set; }

        public string? BlockReason { get; set; }
    }
}
