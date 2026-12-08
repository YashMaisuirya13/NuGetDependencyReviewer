using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Collects authoritative NuGet package metadata and release evidence using <see cref="INugetPackageService"/>.
    /// </summary>
    public class PackageEvidenceCollector : IPackageEvidenceCollector
    {
        private readonly INugetPackageService _nugetPackageService;

        public PackageEvidenceCollector(INugetPackageService nugetPackageService)
        {
            _nugetPackageService = nugetPackageService ?? throw new ArgumentNullException(nameof(nugetPackageService));
        }

        public async Task<PackageEvidence> CollectEvidenceAsync(
            string packageId,
            string installedVersion,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(packageId))
                throw new ArgumentException("Package ID cannot be null or empty.", nameof(packageId));

            var metadata = await _nugetPackageService.GetPackageMetadataAsync(packageId, cancellationToken);

            return new PackageEvidence
            {
                PackageId = metadata?.PackageId ?? packageId,
                InstalledVersion = installedVersion ?? string.Empty,
                LatestVersion = metadata?.Version ?? "N/A",
                ProjectUrl = metadata?.ProjectUrl,
                RepositoryUrl = metadata?.RepositoryUrl,
                ReleaseNotes = metadata?.ReleaseNotes,
                NuGetPackageUrl = metadata?.NuGetPackageUrl,
                SupportedFrameworks = metadata?.SupportedFrameworks != null
                    ? new System.Collections.Generic.List<string>(metadata.SupportedFrameworks)
                    : new System.Collections.Generic.List<string>(),
                PackageDependencies = metadata?.PackageDependencies != null
                    ? new System.Collections.Generic.List<PackageDependencySpec>(metadata.PackageDependencies)
                    : new System.Collections.Generic.List<PackageDependencySpec>()
            };
        }
    }
}
