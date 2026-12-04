using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    public class DependencyReviewResult
    {
        public List<NugetDependency> Dependencies { get; set; } = new List<NugetDependency>();
        public List<VulnerabilityFinding> Vulnerabilities { get; set; } = new List<VulnerabilityFinding>();
        public List<PackageEvidence> PackageEvidences { get; set; } = new List<PackageEvidence>();
        public int TotalPackages => Dependencies.Count;
        public int TotalVulnerabilities => Vulnerabilities.Count;
        public int OutdatedPackages => Dependencies.FindAll(d => d.IsOutdated).Count;
    }
}
