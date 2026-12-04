using NuGetDependencyReviewer.Models;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Collects authoritative NuGet package metadata and release evidence for dependencies.
    /// </summary>
    public interface IPackageEvidenceCollector
    {
        Task<PackageEvidence> CollectEvidenceAsync(
            string packageId,
            string installedVersion,
            CancellationToken cancellationToken = default);
    }
}
