namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Represents the deterministic compatibility status of a package upgrade against target frameworks.
    /// </summary>
    public enum CompatibilityStatus
    {
        Compatible,
        PotentiallyIncompatible,
        Incompatible,
        Unknown
    }
}
