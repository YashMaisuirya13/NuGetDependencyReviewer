using NuGetDependencyReviewer.Models.Enums;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a single deterministic compatibility finding for a package upgrade.
    /// </summary>
    public class CompatibilityFinding
    {
        public string PackageId { get; set; } = string.Empty;

        public string InstalledVersion { get; set; } = string.Empty;

        public string TargetVersion { get; set; } = string.Empty;

        public string TargetFramework { get; set; } = string.Empty;

        public CompatibilityStatus CompatibilityStatus { get; set; } = CompatibilityStatus.Unknown;

        public string FindingType { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string EvidenceSource { get; set; } = string.Empty;

        public string Confidence { get; set; } = "Medium";

        public string ValidationReason { get; set; } = string.Empty;
    }
}
