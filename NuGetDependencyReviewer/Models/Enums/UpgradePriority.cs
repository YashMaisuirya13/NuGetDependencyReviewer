namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Deterministic upgrade priority for a package upgrade step.
    /// </summary>
    public enum UpgradePriority
    {
        Critical,
        High,
        RequiresMigration,
        RequiresInvestigation,
        Normal,
        Low,
        Blocked
    }
}
