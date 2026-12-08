using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Deterministic Dependency Risk Aggregator that combines scanner, vulnerability,
    /// release change, compatibility, and optional AI review findings.
    /// </summary>
    public class DependencyRiskAggregator : IDependencyRiskAggregator
    {
        private readonly RiskAggregationPolicy _policy;

        public DependencyRiskAggregator(RiskAggregationPolicy? policy = null)
        {
            _policy = policy ?? new RiskAggregationPolicy();
        }

        public List<AggregatedDependencyRisk> Aggregate(
            DependencyReviewResult reviewResult,
            EvidenceAwareReviewResult? aiReviewResult = null)
        {
            if (reviewResult == null)
                throw new ArgumentNullException(nameof(reviewResult));

            var aggregated = new List<AggregatedDependencyRisk>();

            foreach (var dep in reviewResult.Dependencies)
            {
                aggregated.Add(AggregatePackage(dep, reviewResult, aiReviewResult));
            }

            return aggregated;
        }

        private AggregatedDependencyRisk AggregatePackage(
            NugetDependency dep,
            DependencyReviewResult reviewResult,
            EvidenceAwareReviewResult? aiReviewResult)
        {
            var targetVersion = dep.LatestVersion ?? dep.InstalledVersion;
            var riskFactors = new List<RiskFactor>();
            var missingAreas = new List<string>();

            // 1. Scanner update-type and baseline deterministic risk
            var hasResolvedLatest = !string.IsNullOrWhiteSpace(dep.LatestVersion) &&
                                    !string.Equals(dep.LatestVersion, "N/A", StringComparison.OrdinalIgnoreCase);
            if (!hasResolvedLatest)
                missingAreas.Add("Latest package version could not be resolved from NuGet.");

            var updateSeverity = _policy.MapUpdateType(dep.UpdateType);
            riskFactors.Add(new RiskFactor
            {
                FactorType = "UpdateType",
                Description = dep.IsOutdated
                    ? $"{dep.PackageName} has a {dep.UpdateType} update ({dep.InstalledVersion} -> {targetVersion})."
                    : $"{dep.PackageName} is up to date ({dep.InstalledVersion}).",
                Severity = updateSeverity,
                IsDeterministic = true,
                EvidenceSource = "Scanner",
                SourceReference = dep.NuGetPackageUrl ?? string.Empty,
                ValidationStatus = hasResolvedLatest ? "Verified" : "Unverified",
                ValidationReason = hasResolvedLatest
                    ? "Verified version comparison against NuGet registry."
                    : "Latest version could not be resolved from NuGet registry."
            });

            // 2. Vulnerability findings
            var pkgVulns = reviewResult.Vulnerabilities
                .Where(v => string.Equals(v.PackageName, dep.PackageName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var vuln in pkgVulns)
            {
                var hasAdvisoryUrl = !string.IsNullOrWhiteSpace(vuln.AdvisoryUrl);
                riskFactors.Add(new RiskFactor
                {
                    FactorType = "Vulnerability",
                    Description = $"{vuln.Severity} vulnerability affecting {vuln.AffectedVersionRange}.",
                    Severity = _policy.MapVulnerabilitySeverity(vuln.Severity),
                    IsDeterministic = true,
                    EvidenceSource = "NuGetAdvisory",
                    SourceReference = vuln.AdvisoryUrl,
                    ValidationStatus = hasAdvisoryUrl ? "Verified" : "Unverified",
                    ValidationReason = hasAdvisoryUrl
                        ? "Matched against NuGet VulnerabilityInfo/6.7.0 advisory data."
                        : "Advisory URL is missing."
                });
            }

            // 3. Compatibility analysis findings (framework compatibility + documented breaking changes)
            var pkgCompatFindings = reviewResult.CompatibilityAnalysis?.Findings
                .Where(f => string.Equals(f.PackageId, dep.PackageName, StringComparison.OrdinalIgnoreCase))
                .ToList() ?? new List<CompatibilityFinding>();

            var hasIncompatibleFramework = false;
            var hasDocumentedBreakingChanges = false;

            if (pkgCompatFindings.Count == 0)
            {
                missingAreas.Add("Compatibility analysis was not performed.");
            }
            else
            {
                foreach (var finding in pkgCompatFindings)
                {
                    if (finding.FindingType == "DocumentedBreakingChange")
                    {
                        hasDocumentedBreakingChanges = true;
                        var hasEvidenceSource = !string.IsNullOrWhiteSpace(finding.EvidenceSource);
                        riskFactors.Add(new RiskFactor
                        {
                            FactorType = "DocumentedBreakingChange",
                            Description = finding.Description,
                            Severity = _policy.DocumentedBreakingChangeRisk,
                            IsDeterministic = true,
                            EvidenceSource = "GitHubRelease",
                            SourceReference = finding.EvidenceSource,
                            ValidationStatus = hasEvidenceSource ? "Verified" : "Unverified",
                            ValidationReason = !string.IsNullOrWhiteSpace(finding.ValidationReason)
                                ? finding.ValidationReason
                                : "Explicitly documented breaking change."
                        });
                        continue;
                    }

                    var severity = finding.CompatibilityStatus switch
                    {
                        CompatibilityStatus.Incompatible => _policy.IncompatibleFrameworkRisk,
                        CompatibilityStatus.PotentiallyIncompatible => DependencyRisk.Medium,
                        _ => DependencyRisk.Low
                    };

                    if (finding.CompatibilityStatus == CompatibilityStatus.Incompatible)
                        hasIncompatibleFramework = true;

                    if (finding.CompatibilityStatus == CompatibilityStatus.Unknown)
                        missingAreas.Add($"Compatibility for {finding.TargetFramework} is Unknown ({finding.Description}).");

                    riskFactors.Add(new RiskFactor
                    {
                        FactorType = "FrameworkCompatibility",
                        Description = finding.Description,
                        Severity = severity,
                        IsDeterministic = true,
                        EvidenceSource = "NuGet.Frameworks",
                        SourceReference = finding.EvidenceSource,
                        ValidationStatus = finding.CompatibilityStatus == CompatibilityStatus.Unknown
                            ? "Unverified"
                            : "Verified",
                        ValidationReason = !string.IsNullOrWhiteSpace(finding.ValidationReason)
                            ? finding.ValidationReason
                            : $"Framework compatibility evaluated as {finding.CompatibilityStatus}."
                    });
                }
            }

            // 4. Version-to-version release change analysis (if not already captured in CompatibilityAnalysis)
            var changeAnalysis = reviewResult.ChangeAnalyses
                .FirstOrDefault(a => string.Equals(a.PackageId, dep.PackageName, StringComparison.OrdinalIgnoreCase));

            if (dep.IsOutdated)
            {
                if (changeAnalysis == null)
                {
                    missingAreas.Add("Version-to-version release analysis was not performed.");
                }
                else
                {
                    if (!changeAnalysis.Coverage.IsCoverageComplete)
                    {
                        var reason = changeAnalysis.Coverage.MissingVersionInformation.Count > 0
                            ? string.Join(" ", changeAnalysis.Coverage.MissingVersionInformation)
                            : changeAnalysis.UnavailableReason ?? "Incomplete release history.";

                        missingAreas.Add($"Release coverage is {changeAnalysis.Coverage.CoverageStatus}: {reason}");

                        riskFactors.Add(new RiskFactor
                        {
                            FactorType = "ReleaseCoverage",
                            Description = $"Release history coverage is {changeAnalysis.Coverage.CoverageStatus}: {reason}",
                            Severity = DependencyRisk.Low,
                            IsDeterministic = true,
                            EvidenceSource = "ReleaseChangeAnalyzer",
                            SourceReference = dep.RepositoryUrl ?? string.Empty,
                            ValidationStatus = "Incomplete",
                            ValidationReason = reason
                        });
                    }

                    // Add documented breaking changes directly from ChangeAnalysis if CompatibilityAnalysis didn't emit them
                    var existingBreakingDescriptions = riskFactors
                        .Where(r => r.FactorType == "DocumentedBreakingChange")
                        .Select(r => r.Description)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    foreach (var change in changeAnalysis.Changes.Where(c => c.Category == ChangeCategory.BreakingChange))
                    {
                        hasDocumentedBreakingChanges = true;
                        var formattedDesc = $"[{change.ReleaseTag}] {change.Description}";
                        if (!existingBreakingDescriptions.Contains(formattedDesc))
                        {
                            var hasSourceUrl = !string.IsNullOrWhiteSpace(change.SourceUrl);
                            riskFactors.Add(new RiskFactor
                            {
                                FactorType = "DocumentedBreakingChange",
                                Description = formattedDesc,
                                Severity = _policy.DocumentedBreakingChangeRisk,
                                IsDeterministic = true,
                                EvidenceSource = "GitHubRelease",
                                SourceReference = change.SourceUrl,
                                ValidationStatus = hasSourceUrl ? "Verified" : "Unverified",
                                ValidationReason = hasSourceUrl
                                    ? $"Explicitly documented breaking change in official release {change.ReleaseTag}."
                                    : $"Breaking change in {change.ReleaseTag} lacks an official source URL."
                            });
                        }
                    }
                }
            }

            // 5. Optional Evidence-Aware AI Review (non-deterministic context; does not affect IsAssessmentComplete or Recommendation)
            var isAIReviewAvailable = aiReviewResult != null;
            if (aiReviewResult != null)
            {
                var pkgAiClaims = aiReviewResult.AiClaims
                    .Where(c => string.Equals(c.PackageName, dep.PackageName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var aiClaim in pkgAiClaims)
                {
                    riskFactors.Add(new RiskFactor
                    {
                        FactorType = aiClaim.Classification.ToString(),
                        Description = aiClaim.Claim,
                        Severity = DependencyRisk.Low,
                        IsDeterministic = false,
                        EvidenceSource = aiClaim.Evidence.SourceType,
                        SourceReference = aiClaim.Evidence.SourceUrl,
                        ValidationStatus = aiClaim.Evidence.Verified ? "Verified" : "Unverified",
                        ValidationReason = aiClaim.ValidationReason
                    });
                }
            }

            var isAssessmentComplete = missingAreas.Count == 0;
            var overallRisk = _policy.ComputeOverallRisk(riskFactors, dep.Risk);
            var recommendation = _policy.DetermineRecommendation(
                dep,
                overallRisk,
                hasIncompatibleFramework,
                hasDocumentedBreakingChanges,
                isAssessmentComplete);

            var summary = BuildSummary(
                dep.PackageName,
                overallRisk,
                recommendation,
                riskFactors,
                isAssessmentComplete,
                isAIReviewAvailable,
                missingAreas);

            return new AggregatedDependencyRisk
            {
                PackageId = dep.PackageName,
                InstalledVersion = dep.InstalledVersion,
                TargetVersion = targetVersion,
                OverallRisk = overallRisk,
                Recommendation = recommendation,
                RiskFactors = riskFactors,
                IsAssessmentComplete = isAssessmentComplete,
                IsAIReviewAvailable = isAIReviewAvailable,
                MissingAnalysisAreas = missingAreas,
                Summary = summary
            };
        }

        private static string BuildSummary(
            string packageId,
            DependencyRisk overallRisk,
            UpgradeRecommendation recommendation,
            List<RiskFactor> riskFactors,
            bool isAssessmentComplete,
            bool isAIReviewAvailable,
            List<string> missingAreas)
        {
            var deterministicDrivers = riskFactors
                .Where(f => f.IsDeterministic && f.Severity == overallRisk)
                .Select(f => f.FactorType)
                .Distinct()
                .ToList();

            var driverText = deterministicDrivers.Count > 0
                ? string.Join(", ", deterministicDrivers)
                : "Scanner";

            var completenessText = isAssessmentComplete
                ? "Deterministic assessment complete."
                : $"Deterministic assessment incomplete ({missingAreas.Count} missing/uncertain area(s)).";

            var aiText = isAIReviewAvailable ? "AI review included." : "AI review unavailable (optional).";

            return $"{packageId}: OverallRisk={overallRisk} (driven by {driverText}), Recommendation={recommendation}. {completenessText} {aiText}";
        }
    }
}
