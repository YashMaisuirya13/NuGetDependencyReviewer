namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a dependency relationship or constraint between two packages in an upgrade plan.
    /// </summary>
    public class UpgradeDependency
    {
        public string PackageId { get; set; } = string.Empty;

        public string DependsOnPackageId { get; set; } = string.Empty;

        public string VersionRange { get; set; } = string.Empty;

        public string RelationshipType { get; set; } = "Confirmed";

        public bool IsConfirmed { get; set; }

        public bool HasConflict { get; set; }

        public string? ConflictReason { get; set; }
    }
}
