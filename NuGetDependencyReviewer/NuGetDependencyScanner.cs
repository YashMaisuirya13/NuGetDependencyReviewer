using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.IServices;
using System.Xml.Linq;

public class NuGetDependencyScanner
{
    private readonly string csprojPath;
    private readonly XDocument doc;
    private readonly INugetPackageService nugetPackageService;
    private readonly IDependencyRiskAnalyzer riskAnalyzer;

    public NuGetDependencyScanner(string path)
    {
        csprojPath = path;
        doc = XDocument.Load(csprojPath);
        nugetPackageService = new NugetPackageService();
        riskAnalyzer = new DependencyRiskAnalyzer();
    }

    public async Task<DependencyReviewResult> ReviewAsync()
    {
        var result = new DependencyReviewResult();

        // Step 1: Read packages from project file
        var packages = ReadPackages();

        // Step 2: Fetch latest versions and analyze each package
        foreach (var pkg in packages)
        {
            var latestVersion = await nugetPackageService.GetLatestVersionAsync(pkg.PackageName) ?? "N/A";
            var updateType = nugetPackageService.GetUpdateType(pkg.InstalledVersion, latestVersion);

            var dependency = new NugetDependency
            {
                PackageName = pkg.PackageName,
                InstalledVersion = pkg.InstalledVersion,
                LatestVersion = latestVersion,
                UpdateType = updateType
            };

            // Step 4: Check vulnerabilities for this package
            var findings = await nugetPackageService.GetVulnerabilitiesAsync(pkg.PackageName, pkg.InstalledVersion);
            result.Vulnerabilities.AddRange(findings);

            // Step 3: Analyze risk based on vulnerabilities and update type
            dependency.Risk = riskAnalyzer.AnalyzeRisk(dependency, findings);

            result.Dependencies.Add(dependency);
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