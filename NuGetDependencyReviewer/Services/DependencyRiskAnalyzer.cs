using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NuGetDependencyReviewer.Services
{
    public class DependencyRiskAnalyzer : IDependencyRiskAnalyzer
    {
        /// <summary>
        /// Analyzes a dependency and its vulnerabilities to determine risk level.
        /// Risk determination logic:
        /// 1. Critical vulnerability → Critical risk
        /// 2. High vulnerability → High risk
        /// 3. Moderate vulnerability → Medium risk
        /// 4. Major update without vulnerability → Medium risk
        /// 5. Patch/Minor update without vulnerability → Low risk
        /// 6. No update required and no vulnerability → Low risk
        /// </summary>
        public DependencyRisk AnalyzeRisk(NugetDependency dependency, List<VulnerabilityFinding> vulnerabilities)
        {
            // Step 1: Check for vulnerabilities first (highest priority)
            if (vulnerabilities != null && vulnerabilities.Any())
            {
                var maxSeverity = GetMaxVulnerabilitySeverity(vulnerabilities);
                return SeverityToDependencyRisk(maxSeverity);
            }

            // Step 2: If no vulnerabilities, determine risk based on update type
            return UpdateTypeToRisk(dependency.UpdateType);
        }

        /// <summary>
        /// Determines the maximum (most severe) vulnerability level in a list.
        /// </summary>
        private string GetMaxVulnerabilitySeverity(List<VulnerabilityFinding> vulnerabilities)
        {
            if (!vulnerabilities.Any()) return "Low";

            // Order by severity priority: Critical > High > Moderate > Low
            foreach (var vuln in vulnerabilities)
            {
                if (vuln.Severity == "Critical") return "Critical";
            }

            foreach (var vuln in vulnerabilities)
            {
                if (vuln.Severity == "High") return "High";
            }

            foreach (var vuln in vulnerabilities)
            {
                if (vuln.Severity == "Moderate") return "Moderate";
            }

            return "Low";
        }

        /// <summary>
        /// Converts vulnerability severity to DependencyRisk level.
        /// </summary>
        private DependencyRisk SeverityToDependencyRisk(string severity)
        {
            return severity switch
            {
                "Critical" => DependencyRisk.Critical,
                "High" => DependencyRisk.High,
                "Moderate" => DependencyRisk.Medium,
                "Low" => DependencyRisk.Low,
                _ => DependencyRisk.Low
            };
        }

        /// <summary>
        /// Determines risk level based on update type when there are no vulnerabilities.
        /// </summary>
        private DependencyRisk UpdateTypeToRisk(UpdateType updateType)
        {
            return updateType switch
            {
                UpdateType.Major => DependencyRisk.Medium,      // Major update requires careful testing
                UpdateType.Minor => DependencyRisk.Low,         // Minor update is safer
                UpdateType.Patch => DependencyRisk.Low,         // Patch is safe
                UpdateType.UpToDate => DependencyRisk.Low,      // No update needed
                _ => DependencyRisk.Low
            };
        }
    }
}
