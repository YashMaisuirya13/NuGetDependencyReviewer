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

    public NuGetDependencyScanner(
        string path,
        INugetPackageService nugetPackageService,
        IDependencyRiskAnalyzer riskAnalyzer,
        IPackageEvidenceCollector evidenceCollector)
    {
        csprojPath = path ?? throw new ArgumentNullException(nameof(path));
        this.nugetPackageService = nugetPackageService ?? throw new ArgumentNullException(nameof(nugetPackageService));
        this.riskAnalyzer = riskAnalyzer ?? throw new ArgumentNullException(nameof(riskAnalyzer));
        this.evidenceCollector = evidenceCollector ?? throw new ArgumentNullException(nameof(evidenceCollector));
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
                NuGetPackageUrl = evidence.NuGetPackageUrl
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
        }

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
        Console.WriteLine();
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