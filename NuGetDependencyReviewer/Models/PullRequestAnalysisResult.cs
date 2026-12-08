using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a changed .csproj file in a Pull Request along with its retrieved base/head XML content.
    /// </summary>
    public class PullRequestProjectFileChange
    {
        public string FilePath { get; set; } = string.Empty;

        public string? PreviousFileName { get; set; }

        public PullRequestFileChangeType ChangeType { get; set; }

        public string? BaseContent { get; set; }

        public string? HeadContent { get; set; }

        public bool IsContentRetrieved { get; set; }

        public string? RetrievalError { get; set; }
    }

    /// <summary>
    /// Represents the read-only analysis result for a GitHub Pull Request.
    /// </summary>
    public class PullRequestAnalysisResult
    {
        public GitHubPullRequest PullRequest { get; set; } = new GitHubPullRequest();

        public List<PullRequestProjectFileChange> ChangedProjectFiles { get; set; } = new List<PullRequestProjectFileChange>();

        public List<PullRequestDependencyChange> DependencyChanges { get; set; } = new List<PullRequestDependencyChange>();

        public List<PullRequestDependencyReview> DependencyReviews { get; set; } = new List<PullRequestDependencyReview>();

        public EvidenceAwareReviewResult? AIReviewResult { get; set; }

        public UpgradePlan? UpgradeOpportunityPlan { get; set; }

        public bool IsFilePaginationComplete { get; set; }

        public bool IsAllRelevantContentRetrieved { get; set; }

        public bool IsCentralConfigurationResolved { get; set; }

        public bool IsDependencyAnalysisComplete { get; set; }

        public bool IsAIReviewAvailable { get; set; }

        public bool HasMissingNuGetMetadata { get; set; }

        public bool HasMissingVulnerabilityEvidence { get; set; }

        public bool HasIncompleteReleaseCoverage { get; set; }

        public bool HasUnknownCompatibility { get; set; }

        public string OverallStatus { get; set; } = "Incomplete";

        public List<string> Limitations { get; set; } = new List<string>();
    }
}
