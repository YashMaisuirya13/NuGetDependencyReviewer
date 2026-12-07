using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a single official release or tag entry retrieved from a package's source repository.
    /// </summary>
    public class ReleaseEntry
    {
        public string Title { get; set; } = string.Empty;

        public string Tag { get; set; } = string.Empty;

        public string? Description { get; set; }

        public DateTimeOffset? PublishedAt { get; set; }

        public string SourceUrl { get; set; } = string.Empty;

        public bool IsPrerelease { get; set; }

        public bool IsTagOnly { get; set; }
    }

    /// <summary>
    /// Represents official release history collected for an outdated NuGet package.
    /// </summary>
    public class PackageReleaseHistory
    {
        public string PackageId { get; set; } = string.Empty;

        public string? RepositoryUrl { get; set; }

        public bool IsAvailable { get; set; }

        public string SourceType { get; set; } = "Unavailable";

        public string? UnavailableReason { get; set; }

        public bool IsPaginationExhausted { get; set; } = true;

        public bool IsFilteringUncertain { get; set; }

        public List<ReleaseEntry> Releases { get; set; } = new List<ReleaseEntry>();
    }
}
