using NuGet.Frameworks;
using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Deterministic compatibility engine using NuGet.Frameworks and documented release changes.
    /// </summary>
    public class CompatibilityAnalysisEngine : ICompatibilityAnalysisEngine
    {
        private readonly IFrameworkCompatibilityProvider _compatibilityProvider = DefaultCompatibilityProvider.Instance;

        public CompatibilityAnalysisResult Analyze(
            IReadOnlyList<string> targetFrameworks,
            IReadOnlyList<NugetDependency> dependencies,
            IReadOnlyList<PackageChangeAnalysis> changeAnalyses)
        {
            var result = new CompatibilityAnalysisResult
            {
                TargetFrameworks = targetFrameworks?.ToList() ?? new List<string>()
            };

            if (dependencies == null || dependencies.Count == 0)
                return result;

            var parsedAppFrameworks = ParseAppFrameworks(result.TargetFrameworks);

            foreach (var dep in dependencies)
            {
                var targetVersion = dep.LatestVersion ?? dep.InstalledVersion;

                if (parsedAppFrameworks.Count == 0)
                {
                    result.Findings.Add(new CompatibilityFinding
                    {
                        PackageId = dep.PackageName,
                        InstalledVersion = dep.InstalledVersion,
                        TargetVersion = targetVersion,
                        TargetFramework = "N/A",
                        CompatibilityStatus = CompatibilityStatus.Unknown,
                        FindingType = "MissingTargetFramework",
                        Description = "Project file does not declare TargetFramework or TargetFrameworks.",
                        EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                        Confidence = "High",
                        ValidationReason = "Target framework could not be determined from project file."
                    });
                }
                else
                {
                    EvaluateFrameworkCompatibility(dep, targetVersion, parsedAppFrameworks, result.Findings);
                }

                AddDocumentedBreakingChangeFindings(dep, targetVersion, result.TargetFrameworks, changeAnalyses, result.Findings);
            }

            return result;
        }

        private void EvaluateFrameworkCompatibility(
            NugetDependency dep,
            string targetVersion,
            List<(string Raw, NuGetFramework Parsed)> appFrameworks,
            List<CompatibilityFinding> findings)
        {
            var parsedPackageFrameworks = (dep.SupportedFrameworks ?? new List<string>())
                .Select(ParsePackageFramework)
                .Where(f => !f.IsUnsupported)
                .ToList();

            var compatibleCount = 0;
            var incompatibleCount = 0;
            var validAppTfms = new List<string>();

            foreach (var (rawTfm, appFramework) in appFrameworks)
            {
                if (appFramework.IsUnsupported || appFramework == NuGetFramework.UnsupportedFramework)
                {
                    findings.Add(new CompatibilityFinding
                    {
                        PackageId = dep.PackageName,
                        InstalledVersion = dep.InstalledVersion,
                        TargetVersion = targetVersion,
                        TargetFramework = rawTfm,
                        CompatibilityStatus = CompatibilityStatus.Unknown,
                        FindingType = "InvalidTargetFramework",
                        Description = $"Target framework '{rawTfm}' is invalid or unsupported.",
                        EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                        Confidence = "High",
                        ValidationReason = $"NuGet.Frameworks could not parse '{rawTfm}' into a supported target framework."
                    });
                    continue;
                }

                validAppTfms.Add(rawTfm);

                if (parsedPackageFrameworks.Count == 0)
                {
                    findings.Add(new CompatibilityFinding
                    {
                        PackageId = dep.PackageName,
                        InstalledVersion = dep.InstalledVersion,
                        TargetVersion = targetVersion,
                        TargetFramework = rawTfm,
                        CompatibilityStatus = CompatibilityStatus.Unknown,
                        FindingType = "MissingPackageFrameworkMetadata",
                        Description = $"No target framework metadata was found for {dep.PackageName} {targetVersion}.",
                        EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                        Confidence = "Low",
                        ValidationReason = "Package framework metadata is unavailable; compatibility cannot be assumed."
                    });
                    continue;
                }

                var matchingPkgFrameworks = parsedPackageFrameworks
                    .Where(pkgFw => _compatibilityProvider.IsCompatible(appFramework, pkgFw))
                    .Select(pkgFw => pkgFw.GetShortFolderName())
                    .ToList();

                if (matchingPkgFrameworks.Count > 0)
                {
                    compatibleCount++;
                    findings.Add(new CompatibilityFinding
                    {
                        PackageId = dep.PackageName,
                        InstalledVersion = dep.InstalledVersion,
                        TargetVersion = targetVersion,
                        TargetFramework = rawTfm,
                        CompatibilityStatus = CompatibilityStatus.Compatible,
                        FindingType = "FrameworkCompatibility",
                        Description = $"{dep.PackageName} {targetVersion} supports {rawTfm} (matched: {string.Join(", ", matchingPkgFrameworks)}).",
                        EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                        Confidence = "High",
                        ValidationReason = $"Verified via NuGet.Frameworks against retrieved package metadata."
                    });
                }
                else
                {
                    incompatibleCount++;
                    var supportedList = string.Join(", ", parsedPackageFrameworks.Select(f => f.GetShortFolderName()));
                    findings.Add(new CompatibilityFinding
                    {
                        PackageId = dep.PackageName,
                        InstalledVersion = dep.InstalledVersion,
                        TargetVersion = targetVersion,
                        TargetFramework = rawTfm,
                        CompatibilityStatus = CompatibilityStatus.Incompatible,
                        FindingType = "FrameworkCompatibility",
                        Description = $"{dep.PackageName} {targetVersion} does not support {rawTfm} (package supports: {supportedList}).",
                        EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                        Confidence = "High",
                        ValidationReason = $"NuGet.Frameworks reported incompatibility between {rawTfm} and [{supportedList}]."
                    });
                }
            }

            // Multi-TFM partial compatibility summary
            if (compatibleCount > 0 && incompatibleCount > 0)
            {
                findings.Add(new CompatibilityFinding
                {
                    PackageId = dep.PackageName,
                    InstalledVersion = dep.InstalledVersion,
                    TargetVersion = targetVersion,
                    TargetFramework = string.Join(";", validAppTfms),
                    CompatibilityStatus = CompatibilityStatus.PotentiallyIncompatible,
                    FindingType = "PartialFrameworkCompatibility",
                    Description = $"{dep.PackageName} {targetVersion} is compatible with {compatibleCount} target framework(s) and incompatible with {incompatibleCount} target framework(s).",
                    EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                    Confidence = "High",
                    ValidationReason = "Multi-target project has mixed framework compatibility results."
                });
            }
        }

        private static void AddDocumentedBreakingChangeFindings(
            NugetDependency dep,
            string targetVersion,
            List<string> targetFrameworks,
            IReadOnlyList<PackageChangeAnalysis> changeAnalyses,
            List<CompatibilityFinding> findings)
        {
            if (changeAnalyses == null || changeAnalyses.Count == 0)
                return;

            var analysis = changeAnalyses.FirstOrDefault(a =>
                string.Equals(a.PackageId, dep.PackageName, StringComparison.OrdinalIgnoreCase));

            if (analysis == null)
                return;

            var tfmLabel = targetFrameworks.Count > 0 ? string.Join(";", targetFrameworks) : "N/A";

            foreach (var change in analysis.Changes.Where(c => c.Category == ChangeCategory.BreakingChange))
            {
                findings.Add(new CompatibilityFinding
                {
                    PackageId = dep.PackageName,
                    InstalledVersion = dep.InstalledVersion,
                    TargetVersion = targetVersion,
                    TargetFramework = tfmLabel,
                    CompatibilityStatus = CompatibilityStatus.PotentiallyIncompatible,
                    FindingType = "DocumentedBreakingChange",
                    Description = $"[{change.ReleaseTag}] {change.Description}",
                    EvidenceSource = change.SourceUrl,
                    Confidence = "High",
                    ValidationReason = $"Explicitly documented breaking change in official release {change.ReleaseTag}."
                });
            }
        }

        private static List<(string Raw, NuGetFramework Parsed)> ParseAppFrameworks(List<string> rawFrameworks)
        {
            var list = new List<(string Raw, NuGetFramework Parsed)>();
            foreach (var raw in rawFrameworks)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                var parsed = NuGetFramework.Parse(raw.Trim());
                list.Add((raw.Trim(), parsed));
            }
            return list;
        }

        private static NuGetFramework ParsePackageFramework(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "Any", StringComparison.OrdinalIgnoreCase))
                return NuGetFramework.AnyFramework;

            return NuGetFramework.Parse(raw.Trim());
        }
    }
}
