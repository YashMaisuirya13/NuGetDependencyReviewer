using NuGetDependencyReviewer.Models;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Retrieves official release history from source repositories for outdated NuGet packages.
    /// </summary>
    public interface IReleaseHistoryService
    {
        Task<PackageReleaseHistory> GetReleaseHistoryAsync(
            string packageId,
            string? repositoryUrl,
            string installedVersion,
            string latestVersion,
            CancellationToken cancellationToken = default);
    }
}
