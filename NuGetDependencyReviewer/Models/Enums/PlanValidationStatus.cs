namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Deterministic validation status for an automated upgrade plan.
    /// </summary>
    public enum PlanValidationStatus
    {
        Valid,
        ValidWithWarnings,
        RequiresInvestigation,
        Blocked,
        Invalid
    }
}
