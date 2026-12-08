namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Classifies how a package dependency changed between the PR base and head commits.
    /// </summary>
    public enum DependencyChangeType
    {
        Added,
        Removed,
        Upgraded,
        Downgraded,
        Unchanged,
        Unresolved
    }
}
