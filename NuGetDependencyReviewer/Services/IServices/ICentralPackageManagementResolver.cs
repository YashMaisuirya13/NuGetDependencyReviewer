using NuGetDependencyReviewer.Models;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Locates and parses Central Package Management (Directory.Packages.props) configuration
    /// for a project at a specific GitHub commit SHA.
    /// </summary>
    public interface ICentralPackageManagementResolver
    {
        Task<CentralPackageManagementContext> ResolveAsync(
            string owner,
            string repository,
            string projectFilePath,
            string commitSha,
            CancellationToken cancellationToken = default);
    }
}
