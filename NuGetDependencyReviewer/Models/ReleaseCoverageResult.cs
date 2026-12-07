using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents release history coverage completeness between an installed and target version.
    /// </summary>
    public class ReleaseCoverageResult
    {
        public string InstalledVersion { get; set; } = string.Empty;

        public string TargetVersion { get; set; } = string.Empty;

        public int RetrievedReleaseCount { get; set; }

        public List<string> MissingVersionInformation { get; set; } = new List<string>();

        public bool IsCoverageComplete { get; set; }

        public string CoverageStatus { get; set; } = "Unavailable";
    }
}
