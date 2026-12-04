using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Services.IServices
{
    public interface IDependencyRiskAnalyzer
    {
        /// <summary>
        /// Analyzes a dependency and its vulnerabilities to determine risk level.
        /// </summary>
        /// <param name="dependency">The dependency to analyze</param>
        /// <param name="vulnerabilities">List of vulnerabilities affecting this dependency</param>
        /// <returns>The calculated DependencyRisk level</returns>
        DependencyRisk AnalyzeRisk(NugetDependency dependency, List<VulnerabilityFinding> vulnerabilities);
    }
}
