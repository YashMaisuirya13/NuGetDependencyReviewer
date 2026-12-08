namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Deterministic upgrade recommendation produced by the Dependency Risk Aggregator.
    /// </summary>
    public enum UpgradeRecommendation
    {
        UpgradeImmediately,
        UpgradeWithMigrationPlan,
        UpgradeAfterInvestigation,
        DeferUpgrade,
        NoUpgradeRequired
    }
}
