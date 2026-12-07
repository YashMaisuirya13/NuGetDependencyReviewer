namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Classifies the epistemic status of a dependency review claim.
    /// Assigned deterministically by the application based on the evidence source.
    /// </summary>
    public enum ClaimClassification
    {
        /// <summary>
        /// Verified by deterministic scanning (versions, update type, risk, NuGet advisories).
        /// </summary>
        ConfirmedByScanner,

        /// <summary>
        /// Supported by retrieved official release notes or advisory documentation.
        /// </summary>
        VerifiedByOfficialDocumentation,

        /// <summary>
        /// Confirmed breaking change explicitly documented in retrieved official release notes.
        /// </summary>
        BreakingChange,

        /// <summary>
        /// Reasonable AI-generated risk assessment without direct verification.
        /// </summary>
        AIInference,

        /// <summary>
        /// Insufficient evidence; requires release-note evidence or testing.
        /// </summary>
        UnknownRequiresInvestigation
    }
}
