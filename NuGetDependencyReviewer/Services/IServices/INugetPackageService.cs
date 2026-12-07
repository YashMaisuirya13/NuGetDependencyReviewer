using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    public record NugetPackageMetadata(
        string PackageId,
        string? Version,
        string? ProjectUrl,
        string? RepositoryUrl,
        string? ReleaseNotes,
        string? NuGetPackageUrl,
        IReadOnlyList<string>? SupportedFrameworks = null);

    public interface INugetPackageService
    {
        Task<string?> GetLatestVersionAsync(string packageId, CancellationToken cancellationToken = default);
        Task<NugetPackageMetadata?> GetPackageMetadataAsync(string packageId, CancellationToken cancellationToken = default);
        UpdateType GetUpdateType(string installedVersion, string latestVersion);
        Task<List<VulnerabilityFinding>> GetVulnerabilitiesAsync(string packageName, string installedVersion, CancellationToken cancellationToken = default);
    }
}
