namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Categorizes an individual documented change extracted from official release notes.
    /// </summary>
    public enum ChangeCategory
    {
        NewFeature,
        BugFix,
        BreakingChange,
        Performance,
        Security,
        Other
    }
}
