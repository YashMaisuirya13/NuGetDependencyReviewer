using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.IServices;
using System.Xml.Linq;

public class NuGetDependencyScanner
{
    private readonly string csprojPath;
    private readonly XDocument doc;
    private readonly INugetPackageService nugetPackageService;
    public NuGetDependencyScanner(string path)
    {
        csprojPath = path;
        doc = XDocument.Load(csprojPath);
        nugetPackageService = new NugetPackageService();
    }

    public async Task PrintDependencies()
    {
        var packages = doc.Descendants("PackageReference")
            .Select(x => new
            {
                Name = x.Attribute("Include")?.Value ?? "Unknown",
                Version = x.Attribute("Version")?.Value ?? x.Element("Version")?.Value ?? "N/A"
            })
            .ToList();

        int nameColWidth = Math.Max(
            "Package".Length,
            packages.Any() ? packages.Max(p => p.Name.Length) : 0
        ) + 2;
        const int installedColWidth = 12;
        const int latestColWidth = 10;

        Console.WriteLine(
            $"{"Package".PadRight(nameColWidth)}" +
            $"{"Installed".PadRight(installedColWidth)}" +
            $"{"Latest".PadRight(latestColWidth)}" +
            "Update Type"
        );
        Console.WriteLine(new string('-', nameColWidth + installedColWidth + latestColWidth + "Update Type".Length));

        foreach (var pkg in packages)
        {
            var latestVersion = await nugetPackageService.GetLatestVersionAsync(pkg.Name) ?? "N/A";
            var updateType = nugetPackageService.GetUpdateType(pkg.Version, latestVersion);

            Console.WriteLine(
                $"{pkg.Name.PadRight(nameColWidth)}" +
                $"{pkg.Version.PadRight(installedColWidth)}" +
                $"{latestVersion.PadRight(latestColWidth)}" +
                updateType
            );
        }

        Console.WriteLine();
        Console.WriteLine($"Total Packages: {packages.Count}");
    }

    private static string GetStatus(string current, string latest)
    {
        if (latest == "N/A" || current == "N/A") return "Unknown";
        return string.Equals(current, latest, StringComparison.OrdinalIgnoreCase)
            ? "Up to date"
            : "Outdated";
    }
}