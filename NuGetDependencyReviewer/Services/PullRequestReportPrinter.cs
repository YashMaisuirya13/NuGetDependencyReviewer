using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Prints a structured, read-only Pull Request dependency analysis report
    /// keeping PR Change Assessment separate from Upgrade Opportunity Assessment.
    /// </summary>
    public class PullRequestReportPrinter : IPullRequestReportPrinter
    {
        private readonly GitHubPullRequestOptions _options;

        public PullRequestReportPrinter(GitHubPullRequestOptions? options = null)
        {
            _options = options ?? new GitHubPullRequestOptions();
        }

        public void PrintReport(
            PullRequestAnalysisResult result,
            string? repositoryFullName = null,
            TextWriter? output = null)
        {
            if (result == null)
                throw new ArgumentNullException(nameof(result));

            var writer = output ?? Console.Out;
            var repoDisplay = !string.IsNullOrWhiteSpace(repositoryFullName)
                ? repositoryFullName
                : (!string.IsNullOrWhiteSpace(_options.Owner) && !string.IsNullOrWhiteSpace(_options.Repository)
                    ? $"{_options.Owner}/{_options.Repository}"
                    : "N/A");

            // 1. Pull Request Metadata
            writer.WriteLine(new string('=', 80));
            writer.WriteLine("GITHUB PULL REQUEST DEPENDENCY REVIEW REPORT (READ-ONLY)");
            writer.WriteLine(new string('=', 80));
            writer.WriteLine($"Repository:    {repoDisplay}");
            writer.WriteLine($"PR Number:     #{result.PullRequest.Number}");
            writer.WriteLine($"Title:         {_options.RedactSecret(result.PullRequest.Title)}");
            writer.WriteLine($"Source Branch: {result.PullRequest.SourceBranch}");
            writer.WriteLine($"Target Branch: {result.PullRequest.TargetBranch}");
            writer.WriteLine($"Commits:       {result.PullRequest.BaseCommitSha} -> {result.PullRequest.HeadCommitSha}");
            if (!string.IsNullOrWhiteSpace(result.PullRequest.HtmlUrl))
                writer.WriteLine($"PR URL:        {result.PullRequest.HtmlUrl}");

            // 2. Completeness & Changed Project Files
            writer.WriteLine();
            writer.WriteLine("ANALYSIS COMPLETENESS & CHANGED PROJECT FILES");
            writer.WriteLine(new string('-', 80));
            writer.WriteLine($"Overall Status:             {result.OverallStatus}");
            writer.WriteLine($"File Pagination Complete:   {result.IsFilePaginationComplete}");
            writer.WriteLine($"Relevant Content Retrieved: {result.IsAllRelevantContentRetrieved}");
            writer.WriteLine($"Central Config Resolved:    {result.IsCentralConfigurationResolved}");
            writer.WriteLine($"Dependency Analysis Complete: {result.IsDependencyAnalysisComplete}");
            writer.WriteLine($"AI Review Available:        {result.IsAIReviewAvailable}");
            writer.WriteLine($"Changed Project Files ({result.ChangedProjectFiles.Count}):");

            if (result.ChangedProjectFiles.Count == 0)
            {
                writer.WriteLine("  - None");
            }
            else
            {
                foreach (var file in result.ChangedProjectFiles)
                {
                    var renameInfo = string.IsNullOrWhiteSpace(file.PreviousFileName)
                        ? string.Empty
                        : $" (from {file.PreviousFileName})";
                    var contentStatus = file.IsContentRetrieved ? "Retrieved" : $"Incomplete: {_options.RedactSecret(file.RetrievalError)}";
                    writer.WriteLine($"  - [{file.ChangeType}] {file.FilePath}{renameInfo} ({contentStatus})");
                }
            }

            // 3. Dependency Changes Grouped by Status
            writer.WriteLine();
            writer.WriteLine("DEPENDENCY CHANGES BY STATUS");
            writer.WriteLine(new string('-', 80));
            if (result.DependencyChanges.Count == 0)
            {
                writer.WriteLine("No PackageReference changes detected.");
            }
            else
            {
                foreach (DependencyChangeType status in Enum.GetValues<DependencyChangeType>())
                {
                    var group = result.DependencyChanges.Where(c => c.ChangeType == status).ToList();
                    if (group.Count == 0)
                        continue;

                    writer.WriteLine($"{status} ({group.Count}):");
                    foreach (var item in group)
                    {
                        var verInfo = status switch
                        {
                            DependencyChangeType.Added => $"(new) -> {item.HeadVersion ?? "Unresolved"}",
                            DependencyChangeType.Removed => $"{item.BaseVersion ?? "Unresolved"} -> (removed)",
                            _ => $"{item.BaseVersion ?? "Unresolved"} -> {item.HeadVersion ?? "Unresolved"}"
                        };
                        var cpmTag = item.IsCentrallyManaged ? " [CPM]" : string.Empty;
                        writer.WriteLine($"  - {item.PackageId}: {verInfo} ({item.ProjectFilePath}){cpmTag}");
                    }
                }
            }

            // 4. PR Change Assessment (BaseVersion -> PRVersion)
            writer.WriteLine();
            writer.WriteLine("PR CHANGE ASSESSMENT (BaseVersion -> PRVersion)");
            writer.WriteLine(new string('-', 80));
            if (result.DependencyReviews.Count == 0)
            {
                writer.WriteLine("No dependency reviews generated.");
            }
            else
            {
                foreach (var review in result.DependencyReviews)
                {
                    var pr = review.PrChangeAssessment;
                    writer.WriteLine($"Package: {pr.PackageId} [{pr.ChangeType}] ({pr.BaseVersion ?? "None"} -> {pr.PrVersion ?? "None"})");
                    writer.WriteLine($"  Deterministic PR Risk: {pr.DeterministicRisk}");
                    writer.WriteLine($"  Evidence Complete:     {pr.IsEvidenceComplete}");

                    if (pr.AggregatedRisk != null)
                    {
                        writer.WriteLine($"  Aggregated PR Risk:    {pr.AggregatedRisk.OverallRisk} | Recommendation: {pr.AggregatedRisk.Recommendation}");
                    }

                    if (pr.Vulnerabilities.Count > 0)
                    {
                        writer.WriteLine("  Vulnerabilities (PR Version):");
                        foreach (var v in pr.Vulnerabilities)
                            writer.WriteLine($"    - [{v.Severity}] {v.AffectedVersionRange} ({v.AdvisoryUrl})");
                    }
                    else
                    {
                        writer.WriteLine("  Vulnerabilities (PR Version): None found (subject to evidence completeness)");
                    }

                    if (pr.ReleaseChangeAnalysis != null)
                    {
                        var ca = pr.ReleaseChangeAnalysis;
                        writer.WriteLine($"  Release Analysis: {ca.ReleasesAnalyzed} release(s) | Coverage: {ca.Coverage.CoverageStatus} (Complete: {ca.Coverage.IsCoverageComplete})");
                        foreach (var ch in ca.Changes.Where(c => c.Category == ChangeCategory.BreakingChange))
                            writer.WriteLine($"    - [BreakingChange] [{ch.ReleaseTag}] {ch.Description} ({ch.SourceUrl})");
                    }

                    // Check metadata-version mismatch limitation explicitly
                    var metadataVersion = pr.Evidence?.LatestVersion;
                    var hasMetadataVersionMismatch =
                        !string.IsNullOrWhiteSpace(metadataVersion) &&
                        !string.Equals(metadataVersion, "N/A", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(pr.PrVersion) &&
                        !string.Equals(metadataVersion, pr.PrVersion, StringComparison.OrdinalIgnoreCase);

                    if (pr.CompatibilityFindings.Count > 0)
                    {
                        writer.WriteLine("  Compatibility Findings:");
                        foreach (var f in pr.CompatibilityFindings)
                        {
                            var verifiedNote = hasMetadataVersionMismatch && f.FindingType == "FrameworkCompatibility"
                                ? " [UNVERIFIED - METADATA VERSION MISMATCH]"
                                : string.Empty;
                            writer.WriteLine($"    - [{f.CompatibilityStatus}] [{f.FindingType}]{verifiedNote} [{f.TargetFramework}] {f.Description}");
                        }

                        if (hasMetadataVersionMismatch)
                        {
                            writer.WriteLine($"    ! Limitation: Framework metadata was retrieved for package version {metadataVersion}, not PR version {pr.PrVersion}; compatibility for {pr.PrVersion} cannot be labeled verified.");
                        }
                    }

                    foreach (var lim in pr.Limitations)
                        writer.WriteLine($"  ! Limitation: {_options.RedactSecret(lim)}");
                }
            }

            // 5. AI Review
            writer.WriteLine();
            writer.WriteLine("AI REVIEW (ADVISORY ONLY)");
            writer.WriteLine(new string('-', 80));
            writer.WriteLine($"AI Review Available: {result.IsAIReviewAvailable}");
            if (!result.IsAIReviewAvailable)
            {
                writer.WriteLine("AI review was not executed or is unavailable (deterministic assessment unaffected).");
            }
            else if (result.AIReviewResult != null)
            {
                var verifiedClaims = result.AIReviewResult.AiClaims.Where(c => c.Evidence.Verified).ToList();
                var unverifiedClaims = result.AIReviewResult.AiClaims.Where(c => !c.Evidence.Verified).ToList();

                writer.WriteLine($"Verified Documentation Claims ({verifiedClaims.Count}):");
                foreach (var c in verifiedClaims)
                {
                    writer.WriteLine($"  - [VERIFIED] [{c.Classification}] ({c.PackageName}) {_options.RedactSecret(c.Claim)}");
                    writer.WriteLine($"    Validation: {_options.RedactSecret(c.ValidationReason)}");
                    if (!string.IsNullOrWhiteSpace(c.Evidence.SourceUrl))
                        writer.WriteLine($"    Source: {c.Evidence.SourceUrl}");
                }

                writer.WriteLine($"AI Inferences & Unverified Claims ({unverifiedClaims.Count}):");
                foreach (var c in unverifiedClaims)
                {
                    writer.WriteLine($"  - [UNVERIFIED] [{c.Classification}] ({c.PackageName}) {_options.RedactSecret(c.Claim)}");
                    writer.WriteLine($"    Validation: {_options.RedactSecret(c.ValidationReason)}");
                }
            }

            // 6. Independent Upgrade Opportunity (PRVersion -> LatestAvailableVersion)
            writer.WriteLine();
            writer.WriteLine("INDEPENDENT UPGRADE OPPORTUNITY (PRVersion -> LatestAvailableVersion)");
            writer.WriteLine(new string('-', 80));
            var opportunities = result.DependencyReviews
                .Where(r => r.UpgradeOpportunity != null)
                .Select(r => r.UpgradeOpportunity!)
                .ToList();

            if (opportunities.Count == 0)
            {
                writer.WriteLine("No additional upgrade opportunities evaluated.");
            }
            else
            {
                foreach (var opp in opportunities)
                {
                    var recText = opp.AggregatedRisk?.Recommendation.ToString() ?? "N/A";
                    var riskText = opp.AggregatedRisk?.OverallRisk.ToString() ?? "N/A";
                    writer.WriteLine($"  - {opp.PackageId}: {opp.PrVersion} -> {opp.LatestAvailableVersion ?? "N/A"} | UpdateType: {opp.OpportunityUpdateType} | Risk: {riskText} | Recommendation: {recText}");
                }
            }

            if (result.UpgradeOpportunityPlan != null)
            {
                var plan = result.UpgradeOpportunityPlan;
                writer.WriteLine($"Advisory Upgrade Plan Validation: {plan.ValidationResult.Status} (Executable: {plan.IsExecutable})");
                foreach (var step in plan.Steps)
                {
                    writer.WriteLine($"  Step {step.StepNumber}: {step.PackageId} ({step.InstalledVersion} -> {step.TargetVersion}) | Priority: {step.Priority} | Recommendation: {step.Recommendation}");
                }
                foreach (var blocked in plan.BlockedPackages)
                {
                    writer.WriteLine($"  Blocked: {blocked.PackageId} ({blocked.InstalledVersion} -> {blocked.TargetVersion}) | Reason: {blocked.BlockReason}");
                }
            }

            // 7. Evidence Completeness & Limitations
            writer.WriteLine();
            writer.WriteLine("EVIDENCE COMPLETENESS & LIMITATIONS");
            writer.WriteLine(new string('-', 80));
            writer.WriteLine($"Missing NuGet Metadata:         {result.HasMissingNuGetMetadata}");
            writer.WriteLine($"Missing Vulnerability Evidence: {result.HasMissingVulnerabilityEvidence}");
            writer.WriteLine($"Incomplete Release Coverage:    {result.HasIncompleteReleaseCoverage}");
            writer.WriteLine($"Unknown Compatibility:          {result.HasUnknownCompatibility}");

            if (result.Limitations.Count == 0)
            {
                writer.WriteLine("Limitations: None reported.");
            }
            else
            {
                writer.WriteLine("Limitations:");
                foreach (var lim in result.Limitations.Distinct(StringComparer.Ordinal))
                    writer.WriteLine($"  ! {_options.RedactSecret(lim)}");
            }
            writer.WriteLine(new string('=', 80));
        }
    }
}
