using NuGetDependencyReviewer.Models.Enums;
using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a single documented change item extracted from an official release entry.
    /// </summary>
    public class DocumentedChange
    {
        public string ReleaseTag { get; set; } = string.Empty;

        public string ReleaseTitle { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string? OriginalReleaseDescription { get; set; }

        public ChangeCategory Category { get; set; } = ChangeCategory.Other;

        public string SourceUrl { get; set; } = string.Empty;

        public DateTimeOffset? PublishedAt { get; set; }
    }

    /// <summary>
    /// Represents the version-to-version release analysis for a single NuGet dependency.
    /// </summary>
    public class PackageChangeAnalysis
    {
        public string PackageId { get; set; } = string.Empty;

        public string InstalledVersion { get; set; } = string.Empty;

        public string TargetVersion { get; set; } = string.Empty;

        public int ReleasesAnalyzed { get; set; }

        public string EvidenceStatus { get; set; } = "Unavailable";

        public string? UnavailableReason { get; set; }

        public ReleaseCoverageResult Coverage { get; set; } = new ReleaseCoverageResult();

        public List<ReleaseEntry> AnalyzedReleases { get; set; } = new List<ReleaseEntry>();

        public List<DocumentedChange> Changes { get; set; } = new List<DocumentedChange>();
    }
}
