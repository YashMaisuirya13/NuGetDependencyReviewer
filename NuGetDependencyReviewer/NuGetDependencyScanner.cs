using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

public class NuGetDependencyScanner
{
    private readonly string csprojPath;
    private readonly XDocument doc;
    private readonly INugetPackageService nugetPackageService;
    private readonly IDependencyRiskAnalyzer riskAnalyzer;
    private readonly IPackageEvidenceCollector evidenceCollector;
    private readonly IReleaseHistoryService releaseHistoryService;
    private readonly IReleaseChangeAnalyzer releaseChangeAnalyzer;
    private readonly ITargetFrameworkDetector targetFrameworkDetector;
    private readonly ICompatibilityAnalysisEngine compatibilityAnalysisEngine;

    public NuGetDependencyScanner(
        string path,
        INugetPackageService nugetPackageService,
        IDependencyRiskAnalyzer riskAnalyzer,
        IPackageEvidenceCollector evidenceCollector,
        IReleaseHistoryService releaseHistoryService,
        IReleaseChangeAnalyzer releaseChangeAnalyzer,
        ITargetFrameworkDetector targetFrameworkDetector,
        ICompatibilityAnalysisEngine compatibilityAnalysisEngine)
    {
        csprojPath = path ?? throw new ArgumentNullException(nameof(path));
        this.nugetPackageService = nugetPackageService ?? throw new ArgumentNullException(nameof(nugetPackageService));
        this.riskAnalyzer = riskAnalyzer ?? throw new ArgumentNullException(nameof(riskAnalyzer));
        this.evidenceCollector = evidenceCollector ?? throw new ArgumentNullException(nameof(evidenceCollector));
        this.releaseHistoryService = releaseHistoryService ?? throw new ArgumentNullException(nameof(releaseHistoryService));
        this.releaseChangeAnalyzer = releaseChangeAnalyzer ?? throw new ArgumentNullException(nameof(releaseChangeAnalyzer));
        this.targetFrameworkDetector = targetFrameworkDetector ?? throw new ArgumentNullException(nameof(targetFrameworkDetector));
        this.compatibilityAnalysisEngine = compatibilityAnalysisEngine ?? throw new ArgumentNullException(nameof(compatibilityAnalysisEngine));
        doc = XDocument.Load(csprojPath);
    }

    public async Task<DependencyReviewResult> ReviewAsync(CancellationToken cancellationToken = default)
    {
        var result = new DependencyReviewResult();

        // Step 1: Read packages from project file
        var packages = ReadPackages();

        // Step 2: Collect package evidence, versions, vulnerabilities, and risk
        foreach (var pkg in packages)
        {
            var evidence = await evidenceCollector.CollectEvidenceAsync(
                pkg.PackageName,
                pkg.InstalledVersion,
                cancellationToken);

            var latestVersion = evidence.LatestVersion;
            var updateType = nugetPackageService.GetUpdateType(pkg.InstalledVersion, latestVersion);

            var dependency = new NugetDependency
            {
                PackageName = pkg.PackageName,
                InstalledVersion = pkg.InstalledVersion,
                LatestVersion = latestVersion,
                UpdateType = updateType,
                ProjectUrl = evidence.ProjectUrl,
                RepositoryUrl = evidence.RepositoryUrl,
                ReleaseNotes = evidence.ReleaseNotes,
                NuGetPackageUrl = evidence.NuGetPackageUrl,
                SupportedFrameworks = evidence.SupportedFrameworks,
                PackageDependencies = evidence.PackageDependencies
            };

            // Step 4: Check vulnerabilities for this package
            var findings = await nugetPackageService.GetVulnerabilitiesAsync(
                pkg.PackageName,
                pkg.InstalledVersion,
                cancellationToken);
            result.Vulnerabilities.AddRange(findings);

            // Step 3: Analyze risk based on vulnerabilities and update type
            dependency.Risk = riskAnalyzer.AnalyzeRisk(dependency, findings);

            result.Dependencies.Add(dependency);
            result.PackageEvidences.Add(evidence);

            // Step 5: Retrieve official release history for outdated packages and analyze version-to-version changes
            PackageReleaseHistory? releaseHistory = null;
            if (dependency.IsOutdated)
            {
                releaseHistory = await releaseHistoryService.GetReleaseHistoryAsync(
                    pkg.PackageName,
                    evidence.RepositoryUrl,
                    pkg.InstalledVersion,
                    latestVersion,
                    cancellationToken);
                result.ReleaseHistories.Add(releaseHistory);
            }

            var changeAnalysis = releaseChangeAnalyzer.Analyze(
                pkg.PackageName,
                pkg.InstalledVersion,
                latestVersion,
                releaseHistory);
            result.ChangeAnalyses.Add(changeAnalysis);
        }

        // Step 6: Run deterministic compatibility analysis against project target frameworks
        var targetFrameworks = targetFrameworkDetector.DetectTargetFrameworks(doc);
        result.CompatibilityAnalysis = compatibilityAnalysisEngine.Analyze(
            targetFrameworks,
            result.Dependencies,
            result.ChangeAnalyses);

        return result;
    }

    public void PrintReport(DependencyReviewResult result)
    {
        var packages = result.Dependencies;

        int nameColWidth = Math.Max(
            "Package".Length,
            packages.Any() ? packages.Max(p => p.PackageName.Length) : 0
        ) + 2;
        const int installedColWidth = 12;
        const int latestColWidth = 10;
        const int updateTypeColWidth = 12;
        const int riskColWidth = 10;

        Console.WriteLine(
            $"{"Package".PadRight(nameColWidth)}" +
            $"{"Installed".PadRight(installedColWidth)}" +
            $"{"Latest".PadRight(latestColWidth)}" +
            $"{"Update Type".PadRight(updateTypeColWidth)}" +
            "Risk"
        );
        Console.WriteLine(new string('-', nameColWidth + installedColWidth + latestColWidth + updateTypeColWidth + riskColWidth + 5));

        foreach (var pkg in packages)
        {
            Console.WriteLine(
                $"{pkg.PackageName.PadRight(nameColWidth)}" +
                $"{pkg.InstalledVersion.PadRight(installedColWidth)}" +
                $"{(pkg.LatestVersion ?? "N/A").PadRight(latestColWidth)}" +
                $"{pkg.UpdateType.ToString().PadRight(updateTypeColWidth)}" +
                pkg.Risk
            );
        }

        Console.WriteLine();
        Console.WriteLine($"Total Packages: {result.TotalPackages}");
        Console.WriteLine($"Outdated Packages: {result.OutdatedPackages}");

        if (result.Vulnerabilities.Any())
        {
            Console.WriteLine();
            Console.WriteLine($"Vulnerabilities Found: {result.TotalVulnerabilities}");
            Console.WriteLine(new string('-', 60));

            foreach (var v in result.Vulnerabilities)
            {
                Console.WriteLine($"[{v.Severity}] {v.PackageName} (Affected: {v.AffectedVersionRange})");
                Console.WriteLine($"  Advisory: {v.AdvisoryUrl}");
            }
        }
        else
        {
            Console.WriteLine("No known vulnerabilities found.");
        }

        if (result.PackageEvidences.Any())
        {
            Console.WriteLine();
            Console.WriteLine("COLLECTED PACKAGE EVIDENCE & SOURCE URLS");
            Console.WriteLine(new string('-', 60));

            foreach (var ev in result.PackageEvidences)
            {
                Console.WriteLine($"{ev.PackageId} ({ev.InstalledVersion} -> {ev.LatestVersion})");
                Console.WriteLine($"  NuGet URL:      {ev.NuGetPackageUrl ?? "N/A"}");
                Console.WriteLine($"  Project URL:    {ev.ProjectUrl ?? "N/A"}");
                Console.WriteLine($"  Repository URL: {ev.RepositoryUrl ?? "N/A"}");
                Console.WriteLine($"  Release Notes:  {(string.IsNullOrWhiteSpace(ev.ReleaseNotes) ? "Not provided" : "Available")}");
            }
        }

        if (result.ReleaseHistories.Any())
        {
            Console.WriteLine();
            Console.WriteLine("OFFICIAL RELEASE HISTORY (OUTDATED PACKAGES)");
            Console.WriteLine(new string('-', 60));

            foreach (var history in result.ReleaseHistories)
            {
                Console.WriteLine($"{history.PackageId} (Repo: {history.RepositoryUrl ?? "N/A"})");
                if (!history.IsAvailable)
                {
                    Console.WriteLine($"  Status: Unavailable ({history.UnavailableReason})");
                    continue;
                }

                Console.WriteLine($"  Source Type: {history.SourceType} ({history.Releases.Count} entries)");
                foreach (var rel in history.Releases)
                {
                    var date = rel.PublishedAt?.ToString("yyyy-MM-dd") ?? "N/A";
                    Console.WriteLine($"  - {rel.Title} [{rel.Tag}] ({date})");
                    Console.WriteLine($"    Source: {rel.SourceUrl}");
                }
            }
        }

        if (result.ChangeAnalyses.Any())
        {
            Console.WriteLine();
            Console.WriteLine("VERSION-TO-VERSION RELEASE ANALYSIS");
            Console.WriteLine(new string('-', 60));

            foreach (var analysis in result.ChangeAnalyses)
            {
                Console.WriteLine($"Package:            {analysis.PackageId}");
                Console.WriteLine($"Installed Version:  {analysis.InstalledVersion}");
                Console.WriteLine($"Target Version:     {analysis.TargetVersion}");
                Console.WriteLine($"Releases Analyzed:  {analysis.ReleasesAnalyzed}");
                Console.WriteLine($"Coverage Status:    {analysis.Coverage.CoverageStatus} (Complete: {analysis.Coverage.IsCoverageComplete})");
                Console.WriteLine($"Evidence Status:    {analysis.EvidenceStatus}" +
                    (string.IsNullOrWhiteSpace(analysis.UnavailableReason) ? "" : $" ({analysis.UnavailableReason})"));

                if (analysis.Changes.Any())
                {
                    Console.WriteLine("Documented Changes:");
                    foreach (var change in analysis.Changes)
                    {
                        Console.WriteLine($"  - [{change.Category}] ({change.ReleaseTag}) {change.Description}");
                        Console.WriteLine($"    Source: {change.SourceUrl}");
                    }
                }
                else
                {
                    Console.WriteLine("Documented Changes: None available");
                }
                Console.WriteLine();
            }
        }

        if (result.CompatibilityAnalysis.Findings.Any())
        {
            Console.WriteLine();
            Console.WriteLine("COMPATIBILITY ANALYSIS");
            Console.WriteLine(new string('-', 60));
            Console.WriteLine($"Target Frameworks: {(result.CompatibilityAnalysis.TargetFrameworks.Any() ? string.Join(", ", result.CompatibilityAnalysis.TargetFrameworks) : "None detected")}");

            foreach (var finding in result.CompatibilityAnalysis.Findings)
            {
                Console.WriteLine($"- [{finding.CompatibilityStatus}] [{finding.FindingType}] {finding.PackageId} ({finding.InstalledVersion} -> {finding.TargetVersion}) [{finding.TargetFramework}]");
                Console.WriteLine($"  Description: {finding.Description}");
                Console.WriteLine($"  Confidence:  {finding.Confidence} | Validation: {finding.ValidationReason}");
                if (!string.IsNullOrWhiteSpace(finding.EvidenceSource))
                    Console.WriteLine($"  Source:      {finding.EvidenceSource}");
            }
        }
        Console.WriteLine();
    }

    public void PrintAggregatedRiskReport(IReadOnlyList<AggregatedDependencyRisk> aggregatedRisks)
    {
        if (aggregatedRisks == null || aggregatedRisks.Count == 0)
            return;

        Console.WriteLine();
        Console.WriteLine("CONSOLIDATED DEPENDENCY RISK ASSESSMENT");
        Console.WriteLine(new string('=', 80));

        foreach (var item in aggregatedRisks)
        {
            Console.WriteLine($"Package:              {item.PackageId}");
            Console.WriteLine($"Versions:             {item.InstalledVersion} -> {item.TargetVersion}");
            Console.WriteLine($"Overall Risk:         {item.OverallRisk}");
            Console.WriteLine($"Recommendation:       {item.Recommendation}");
            Console.WriteLine($"Assessment Complete:  {item.IsAssessmentComplete}");
            Console.WriteLine($"AI Review Available:  {item.IsAIReviewAvailable}");
            Console.WriteLine($"Summary:              {item.Summary}");

            if (item.RiskFactors.Any())
            {
                Console.WriteLine("Contributing Risk Factors:");
                foreach (var factor in item.RiskFactors)
                {
                    var kind = factor.IsDeterministic ? "Deterministic" : "AI";
                    Console.WriteLine($"  - [{factor.Severity}] [{kind}] [{factor.FactorType}] ({factor.ValidationStatus}) {factor.Description}");
                    if (!string.IsNullOrWhiteSpace(factor.ValidationReason))
                        Console.WriteLine($"    Validation: {factor.ValidationReason}");
                    if (!string.IsNullOrWhiteSpace(factor.SourceReference))
                        Console.WriteLine($"    Source ({factor.EvidenceSource}): {factor.SourceReference}");
                    else
                        Console.WriteLine($"    EvidenceSource: {factor.EvidenceSource}");
                }
            }

            if (item.MissingAnalysisAreas.Any())
            {
                Console.WriteLine("Missing / Uncertain Analysis Warnings:");
                foreach (var missing in item.MissingAnalysisAreas)
                {
                    Console.WriteLine($"  ! {missing}");
                }
            }

            Console.WriteLine(new string('-', 80));
        }
    }

    public void PrintUpgradePlanReport(UpgradePlan? plan)
    {
        if (plan == null)
            return;

        Console.WriteLine();
        Console.WriteLine("AUTOMATED NUGET UPGRADE PLAN");
        Console.WriteLine(new string('=', 80));
        Console.WriteLine($"PROJECT: {Path.GetFileNameWithoutExtension(plan.ProjectPath)}");
        Console.WriteLine();

        if (!plan.Steps.Any() && !plan.BlockedPackages.Any())
        {
            Console.WriteLine("No upgrade steps required.");
        }

        foreach (var step in plan.Steps)
        {
            Console.WriteLine($"STEP {step.StepNumber}:");
            Console.WriteLine($"Package:        {step.PackageId}");
            Console.WriteLine($"From:           {step.InstalledVersion}");
            Console.WriteLine($"To:             {step.TargetVersion}");
            Console.WriteLine($"Priority:       {step.Priority}");
            Console.WriteLine($"Recommendation: {step.Recommendation}");
            if (!string.IsNullOrWhiteSpace(step.GroupKey))
                Console.WriteLine($"Group:          {step.GroupKey}");
            if (step.Prerequisites.Any())
                Console.WriteLine($"Prerequisites:  {string.Join(", ", step.Prerequisites)}");
            if (!string.IsNullOrWhiteSpace(step.PositionReason))
                Console.WriteLine($"Order Reason:   {step.PositionReason}");

            if (step.MigrationActions.Any() || step.TestingRecommendations.Any())
            {
                Console.WriteLine();
                Console.WriteLine("Actions:");
                foreach (var action in step.MigrationActions)
                {
                    var sourceSuffix = string.IsNullOrWhiteSpace(action.SourceUrl)
                        ? string.Empty
                        : $" [{action.SourceUrl}]";
                    Console.WriteLine($"- {action.Title}: {action.Description}{sourceSuffix}");
                }

                foreach (var test in step.TestingRecommendations)
                {
                    Console.WriteLine($"- [{test.TestCategory}] {test.Description}");
                }
            }

            Console.WriteLine(new string('-', 80));
        }

        if (plan.BlockedPackages.Any())
        {
            Console.WriteLine("BLOCKED PACKAGES (EXCLUDED FROM EXECUTION):");
            foreach (var blocked in plan.BlockedPackages)
            {
                Console.WriteLine($"- {blocked.PackageId} ({blocked.InstalledVersion} -> {blocked.TargetVersion}): {blocked.BlockReason}");
            }
            Console.WriteLine(new string('-', 80));
        }

        Console.WriteLine("PLAN VALIDATION:");
        Console.WriteLine($"Status:            {plan.ValidationResult.Status}");
        Console.WriteLine($"Summary:           {plan.ValidationResult.Summary}");
        Console.WriteLine($"Execution Allowed: {(plan.IsExecutable ? "Yes (plan only; manual approval required)" : "No")}");

        foreach (var err in plan.ValidationResult.Errors)
            Console.WriteLine($"  [Error] {err}");
        foreach (var blk in plan.ValidationResult.BlockingIssues)
            Console.WriteLine($"  [Blocked] {blk}");
        foreach (var inv in plan.ValidationResult.InvestigationReasons)
            Console.WriteLine($"  [Investigate] {inv}");
        foreach (var warn in plan.ValidationResult.Warnings)
            Console.WriteLine($"  [Warning] {warn}");
    }

    private List<(string PackageName, string InstalledVersion)> ReadPackages()
    {
        return doc.Descendants("PackageReference")
            .Select(x => (
                PackageName: x.Attribute("Include")?.Value ?? "Unknown",
                InstalledVersion: x.Attribute("Version")?.Value ?? x.Element("Version")?.Value ?? "N/A"
            ))
            .ToList();
    }
}