using NuGetDependencyReviewer.Models;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Analyzes collected release histories between an installed package version and a target version.
    /// </summary>
    public interface IReleaseChangeAnalyzer
    {
        PackageChangeAnalysis Analyze(
            string packageId,
            string installedVersion,
            string targetVersion,
            PackageReleaseHistory? releaseHistory);
    }
}
