using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Assessment A: Evaluates the actual PR change (BaseVersion -> PRVersion).
    /// </summary>
    public class PullRequestChangeAssessment
    {
        public string PackageId { get; set; } = string.Empty;

        public DependencyChangeType ChangeType { get; set; }

        public string? BaseVersion { get; set; }

        public string? PrVersion { get; set; }

        public DependencyRisk DeterministicRisk { get; set; } = DependencyRisk.Low;

        public PackageEvidence? Evidence { get; set; }

        public List<VulnerabilityFinding> Vulnerabilities { get; set; } = new List<VulnerabilityFinding>();

        public PackageReleaseHistory? ReleaseHistory { get; set; }

        public PackageChangeAnalysis? ReleaseChangeAnalysis { get; set; }

        public List<CompatibilityFinding> CompatibilityFindings { get; set; } = new List<CompatibilityFinding>();

        public List<ClassifiedClaim> AiClaims { get; set; } = new List<ClassifiedClaim>();

        public AggregatedDependencyRisk? AggregatedRisk { get; set; }

        public bool IsEvidenceComplete { get; set; }

        public List<string> Limitations { get; set; } = new List<string>();
    }

    /// <summary>
    /// Assessment B: Evaluates the additional upgrade opportunity (PRVersion -> LatestAvailableVersion).
    /// Completely independent from Assessment A.
    /// </summary>
    public class UpgradeOpportunityAssessment
    {
        public string PackageId { get; set; } = string.Empty;

        public string? PrVersion { get; set; }

        public string? LatestAvailableVersion { get; set; }

        public bool IsOutdatedFromLatest { get; set; }

        public UpdateType OpportunityUpdateType { get; set; } = UpdateType.UpToDate;

        public AggregatedDependencyRisk? AggregatedRisk { get; set; }

        public PackageUpgradeStep? RecommendedUpgradeStep { get; set; }

        public bool IsAvailable { get; set; }

        public string? UnavailableReason { get; set; }
    }

    /// <summary>
    /// Consolidated PR review for a single changed dependency, keeping PR Change Assessment
    /// and Upgrade Opportunity Assessment strictly separate.
    /// </summary>
    public class PullRequestDependencyReview
    {
        public PullRequestDependencyChange DependencyChange { get; set; } = new PullRequestDependencyChange();

        public PullRequestChangeAssessment PrChangeAssessment { get; set; } = new PullRequestChangeAssessment();

        public UpgradeOpportunityAssessment? UpgradeOpportunity { get; set; }
    }
}
