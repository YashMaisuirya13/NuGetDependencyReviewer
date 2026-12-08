using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    public class DependencyReviewResult
    {
        public List<NugetDependency> Dependencies { get; set; } = new List<NugetDependency>();
        public List<VulnerabilityFinding> Vulnerabilities { get; set; } = new List<VulnerabilityFinding>();
        public List<PackageEvidence> PackageEvidences { get; set; } = new List<PackageEvidence>();
        public List<PackageReleaseHistory> ReleaseHistories { get; set; } = new List<PackageReleaseHistory>();
        public List<PackageChangeAnalysis> ChangeAnalyses { get; set; } = new List<PackageChangeAnalysis>();
        public CompatibilityAnalysisResult CompatibilityAnalysis { get; set; } = new CompatibilityAnalysisResult();
        public List<AggregatedDependencyRisk> AggregatedRisks { get; set; } = new List<AggregatedDependencyRisk>();
        public UpgradePlan? UpgradePlan { get; set; }
        public int TotalPackages => Dependencies.Count;
        public int TotalVulnerabilities => Vulnerabilities.Count;
        public int OutdatedPackages => Dependencies.FindAll(d => d.IsOutdated).Count;
    }
}
