namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a migration or preparation action required for a package upgrade step.
    /// </summary>
    public class MigrationAction
    {
        public string Title { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string EvidenceSource { get; set; } = string.Empty;

        public string SourceUrl { get; set; } = string.Empty;

        public bool IsAIGenerated { get; set; }

        public bool IsRequired { get; set; }
    }
}
