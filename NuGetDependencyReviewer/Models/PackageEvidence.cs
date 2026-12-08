using NuGetDependencyReviewer.Services.IServices;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents authoritative package metadata and release evidence collected for a dependency.
    /// </summary>
    public class PackageEvidence
    {
        public string PackageId { get; set; } = string.Empty;

        public string InstalledVersion { get; set; } = string.Empty;

        public string LatestVersion { get; set; } = string.Empty;

        public string? ProjectUrl { get; set; }

        public string? RepositoryUrl { get; set; }

        public string? ReleaseNotes { get; set; }

        public string? NuGetPackageUrl { get; set; }

        public List<string> SupportedFrameworks { get; set; } = new List<string>();

        public List<PackageDependencySpec> PackageDependencies { get; set; } = new List<PackageDependencySpec>();
    }
}
