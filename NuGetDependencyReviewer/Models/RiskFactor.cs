using NuGetDependencyReviewer.Models.Enums;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a single contributing factor in an aggregated dependency risk assessment.
    /// </summary>
    public class RiskFactor
    {
        public string FactorType { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public DependencyRisk Severity { get; set; } = DependencyRisk.Low;

        public bool IsDeterministic { get; set; }

        public string EvidenceSource { get; set; } = string.Empty;

        public string SourceReference { get; set; } = string.Empty;

        public string ValidationStatus { get; set; } = string.Empty;

        public string ValidationReason { get; set; } = string.Empty;
    }
}
