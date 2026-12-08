namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a targeted testing recommendation for a package upgrade step.
    /// </summary>
    public class UpgradeTestRecommendation
    {
        public string TestCategory { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string RelatedPackage { get; set; } = string.Empty;

        public string Reason { get; set; } = string.Empty;

        public string EvidenceSource { get; set; } = string.Empty;

        public bool IsRequired { get; set; }
    }
}
