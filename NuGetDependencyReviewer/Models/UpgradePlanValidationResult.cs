using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Validation outcome for an automated NuGet upgrade plan.
    /// </summary>
    public class UpgradePlanValidationResult
    {
        public PlanValidationStatus Status { get; set; } = PlanValidationStatus.Invalid;

        public string Summary { get; set; } = string.Empty;

        public List<string> Errors { get; set; } = new List<string>();

        public List<string> Warnings { get; set; } = new List<string>();

        public List<string> BlockingIssues { get; set; } = new List<string>();

        public List<string> InvestigationReasons { get; set; } = new List<string>();
    }
}
