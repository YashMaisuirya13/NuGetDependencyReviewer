using NuGetDependencyReviewer.Models;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Evaluates deterministic framework and breaking-change compatibility for NuGet package upgrades.
    /// </summary>
    public interface ICompatibilityAnalysisEngine
    {
        CompatibilityAnalysisResult Analyze(
            IReadOnlyList<string> targetFrameworks,
            IReadOnlyList<NugetDependency> dependencies,
            IReadOnlyList<PackageChangeAnalysis> changeAnalyses);
    }
}
