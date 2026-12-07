using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Aggregated compatibility analysis results across all target frameworks and packages.
    /// </summary>
    public class CompatibilityAnalysisResult
    {
        public List<string> TargetFrameworks { get; set; } = new List<string>();

        public List<CompatibilityFinding> Findings { get; set; } = new List<CompatibilityFinding>();
    }
}
