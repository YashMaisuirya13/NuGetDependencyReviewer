namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents verifiable evidence backing a dependency review claim.
    /// </summary>
    public class ReviewEvidence
    {
        public string Claim { get; set; } = "";

        public string SourceUrl { get; set; } = "";

        public string SourceType { get; set; } = "";

        public bool Verified { get; set; }
    }
}
