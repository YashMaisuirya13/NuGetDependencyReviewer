using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.IServices;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    public class NugetDependency
    {
        public string PackageName { get; set; } = string.Empty;
        public string InstalledVersion { get; set; } = string.Empty;
        public string? LatestVersion { get; set; }
        public UpdateType UpdateType { get; set; } = UpdateType.UpToDate;
        public DependencyRisk Risk { get; set; } = DependencyRisk.Low;
        public bool IsOutdated => UpdateType != UpdateType.UpToDate;
        public string? ProjectUrl { get; set; }
        public string? RepositoryUrl { get; set; }
        public string? ReleaseNotes { get; set; }
        public string? NuGetPackageUrl { get; set; }
        public List<string> SupportedFrameworks { get; set; } = new List<string>();
        public List<PackageDependencySpec> PackageDependencies { get; set; } = new List<PackageDependencySpec>();
    }
}
