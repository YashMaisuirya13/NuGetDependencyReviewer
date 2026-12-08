namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a raw PackageReference declaration extracted from a .csproj file.
    /// </summary>
    public class PackageReferenceDeclaration
    {
        public string PackageId { get; set; } = string.Empty;

        public bool IsUpdate { get; set; }

        public string? ExplicitVersion { get; set; }

        public string? VersionOverride { get; set; }

        public string? PrivateAssets { get; set; }

        public string? IncludeAssets { get; set; }

        public string? ExcludeAssets { get; set; }

        public string? ResolvedVersion { get; set; }

        public string DeclarationSource { get; set; } = string.Empty;

        public bool IsCentrallyManaged { get; set; }

        public bool IsResolved { get; set; }

        public bool HasCondition { get; set; }

        public bool HasUnsupportedProperty { get; set; }

        public bool HasDuplicateConflict { get; set; }

        public string? InvestigationReason { get; set; }
    }
}
