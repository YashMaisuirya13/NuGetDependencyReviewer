using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace NuGetDependencyReviewer.Services
{
    public class NugetPackageService : INugetPackageService
    {
        private const string ServiceIndexUrl = "https://api.nuget.org/v3/index.json";

        private readonly HttpClient _httpClient;
        private string? _registrationBaseUrl;
        private string? _packageBaseAddress;
        private string? _vulnerabilityIndexUrl;
        private Dictionary<string, List<VulnerabilityFinding>>? _vulnerabilityCache;

        public NugetPackageService(HttpClient httpClient)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        private async Task EnsureServiceEndpointsAsync(CancellationToken cancellationToken)
        {
            if (_registrationBaseUrl != null && _packageBaseAddress != null && _vulnerabilityIndexUrl != null)
                return;

            var json = await _httpClient.GetStringAsync(ServiceIndexUrl, cancellationToken);
            using var doc = JsonDocument.Parse(json);

            foreach (var resource in doc.RootElement.GetProperty("resources").EnumerateArray())
            {
                var type = resource.GetProperty("@type").GetString();
                var id = resource.GetProperty("@id").GetString();

                if (string.IsNullOrEmpty(id)) continue;

                switch (type)
                {
                    case "RegistrationsBaseUrl/3.6.0":
                        _registrationBaseUrl ??= id;
                        break;
                    case "PackageBaseAddress/3.0.0":
                        _packageBaseAddress ??= id;
                        break;
                    case "VulnerabilityInfo/6.7.0":
                        _vulnerabilityIndexUrl ??= id;
                        break;
                }
            }
        }

        public async Task<string?> GetLatestVersionAsync(string packageId, CancellationToken cancellationToken = default)
        {
            var metadata = await GetPackageMetadataAsync(packageId, cancellationToken);
            return metadata?.Version;
        }

        public async Task<NugetPackageMetadata?> GetPackageMetadataAsync(
            string packageId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(packageId))
                throw new ArgumentException("Package ID cannot be null or empty.", nameof(packageId));

            await EnsureServiceEndpointsAsync(cancellationToken);
            if (string.IsNullOrEmpty(_registrationBaseUrl))
                return null;

            var url = $"{_registrationBaseUrl.TrimEnd('/')}/{packageId.ToLowerInvariant()}/index.json";

            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var pages = doc.RootElement.GetProperty("items").EnumerateArray().Reverse();

            foreach (var page in pages)
            {
                JsonElement leaves;
                JsonDocument? pageDoc = null;

                // Packages with 128+ versions omit inline "items" and require fetching the page @id
                if (page.TryGetProperty("items", out var inlineItems))
                {
                    leaves = inlineItems;
                }
                else
                {
                    var pageUrl = page.GetProperty("@id").GetString()!;
                    pageDoc = JsonDocument.Parse(await _httpClient.GetStringAsync(pageUrl, cancellationToken));
                    leaves = pageDoc.RootElement.GetProperty("items");
                }

                try
                {
                    foreach (var leaf in leaves.EnumerateArray().Reverse())
                    {
                        var catalog = leaf.GetProperty("catalogEntry");
                        var version = catalog.GetProperty("version").GetString();
                        var isListed = !catalog.TryGetProperty("listed", out var listedProp) || listedProp.GetBoolean();

                        // Return the newest listed, non-prerelease version
                        if (isListed && version != null && !version.Contains('-'))
                        {
                            var projectUrl = catalog.TryGetProperty("projectUrl", out var projProp)
                                ? projProp.GetString()
                                : null;
                            var releaseNotes = catalog.TryGetProperty("releaseNotes", out var notesProp)
                                ? notesProp.GetString()
                                : null;

                            var (repoUrl, nuspecProjectUrl, nuspecReleaseNotes, nuspecFrameworks, nuspecDependencies) =
                                await TryGetNuspecMetadataAsync(packageId, version, cancellationToken);

                            var (catalogFrameworks, catalogDependencies) = ExtractRegistrationMetadata(catalog);
                            var supportedFrameworks = catalogFrameworks.Count > 0
                                ? catalogFrameworks
                                : nuspecFrameworks;
                            var packageDependencies = catalogDependencies.Count > 0
                                ? catalogDependencies
                                : nuspecDependencies;

                            projectUrl = NormalizeOptional(projectUrl) ?? NormalizeOptional(nuspecProjectUrl);
                            releaseNotes = NormalizeOptional(releaseNotes) ?? NormalizeOptional(nuspecReleaseNotes);

                            if (releaseNotes != null && releaseNotes.Length > 1500)
                                releaseNotes = releaseNotes[..1500] + "...";

                            var nugetUrl = $"https://www.nuget.org/packages/{packageId}/{version}";
                            return new NugetPackageMetadata(
                                packageId,
                                version,
                                projectUrl,
                                NormalizeOptional(repoUrl),
                                releaseNotes,
                                nugetUrl,
                                supportedFrameworks,
                                packageDependencies);
                        }
                    }
                }
                finally
                {
                    pageDoc?.Dispose();
                }
            }

            return null;
        }

        private static (List<string> Frameworks, List<PackageDependencySpec> Dependencies) ExtractRegistrationMetadata(JsonElement catalog)
        {
            var frameworks = new List<string>();
            var dependencies = new List<PackageDependencySpec>();

            if (!catalog.TryGetProperty("dependencyGroups", out var groups) ||
                groups.ValueKind != JsonValueKind.Array)
            {
                return (frameworks, dependencies);
            }

            foreach (var group in groups.EnumerateArray())
            {
                var tfm = group.TryGetProperty("targetFramework", out var tfmProp)
                    ? tfmProp.GetString()
                    : null;
                var normalizedTfm = string.IsNullOrWhiteSpace(tfm) ? "Any" : tfm.Trim();
                frameworks.Add(normalizedTfm);

                if (group.TryGetProperty("dependencies", out var depsProp) &&
                    depsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var dep in depsProp.EnumerateArray())
                    {
                        var depId = dep.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                        var range = dep.TryGetProperty("range", out var rangeProp) ? rangeProp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(depId))
                        {
                            dependencies.Add(new PackageDependencySpec(
                                normalizedTfm,
                                depId.Trim(),
                                range?.Trim() ?? string.Empty));
                        }
                    }
                }
            }

            return (frameworks.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), dependencies);
        }

        private async Task<(string? RepositoryUrl, string? ProjectUrl, string? ReleaseNotes, List<string> SupportedFrameworks, List<PackageDependencySpec> Dependencies)> TryGetNuspecMetadataAsync(
            string packageId,
            string version,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(_packageBaseAddress))
                return (null, null, null, new List<string>(), new List<PackageDependencySpec>());

            var idLower = packageId.ToLowerInvariant();
            var versionLower = version.ToLowerInvariant();
            var nuspecUrl = $"{_packageBaseAddress.TrimEnd('/')}/{idLower}/{versionLower}/{idLower}.nuspec";

            try
            {
                using var response = await _httpClient.GetAsync(nuspecUrl, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return (null, null, null, new List<string>(), new List<PackageDependencySpec>());

                var xml = await response.Content.ReadAsStringAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(xml))
                    return (null, null, null, new List<string>(), new List<PackageDependencySpec>());

                var xdoc = XDocument.Parse(xml);
                var metadata = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata");
                if (metadata == null)
                    return (null, null, null, new List<string>(), new List<PackageDependencySpec>());

                var repoUrl = metadata.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "repository")
                    ?.Attribute("url")?.Value;

                var projectUrl = metadata.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "projectUrl")
                    ?.Value;

                var releaseNotes = metadata.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "releaseNotes")
                    ?.Value;

                var frameworks = new List<string>();
                var dependencies = new List<PackageDependencySpec>();
                var dependenciesEl = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "dependencies");
                if (dependenciesEl != null)
                {
                    foreach (var group in dependenciesEl.Elements().Where(e => e.Name.LocalName == "group"))
                    {
                        var tfm = group.Attribute("targetFramework")?.Value;
                        var normalizedTfm = string.IsNullOrWhiteSpace(tfm) ? "Any" : tfm.Trim();
                        frameworks.Add(normalizedTfm);

                        foreach (var depEl in group.Elements().Where(e => e.Name.LocalName == "dependency"))
                        {
                            var depId = depEl.Attribute("id")?.Value;
                            var ver = depEl.Attribute("version")?.Value;
                            if (!string.IsNullOrWhiteSpace(depId))
                            {
                                dependencies.Add(new PackageDependencySpec(
                                    normalizedTfm,
                                    depId.Trim(),
                                    ver?.Trim() ?? string.Empty));
                            }
                        }
                    }
                }

                return (repoUrl, projectUrl, releaseNotes, frameworks.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), dependencies);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Missing or malformed .nuspec metadata should not fail the dependency scan.
                return (null, null, null, new List<string>(), new List<PackageDependencySpec>());
            }
        }

        private static string? NormalizeOptional(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        public UpdateType GetUpdateType(string installedVersion, string latestVersion)
        {
            if (!TryParseSemVer(installedVersion, out var installed) ||
                !TryParseSemVer(latestVersion, out var latest))
            {
                return UpdateType.UpToDate;
            }

            if (latest <= installed)
                return UpdateType.UpToDate;

            if (latest.Major > installed.Major)
                return UpdateType.Major;

            if (latest.Minor > installed.Minor)
                return UpdateType.Minor;

            return UpdateType.Patch;
        }

        private static bool TryParseSemVer(string versionStr, out Version version)
        {
            version = new Version(0, 0, 0);
            if (string.IsNullOrWhiteSpace(versionStr)) return false;

            // Remove prerelease (-preview.1) and metadata (+abc123) tags
            var clean = versionStr.Split('-', '+')[0].Trim();

            if (!Version.TryParse(clean, out var parsed)) return false;

            // Normalize missing components (-1) to 0 so comparisons like 1.0 vs 1.0.0 work
            version = new Version(
                parsed.Major,
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build),
                Math.Max(0, parsed.Revision)
            );
            return true;
        }

        public async Task<Dictionary<string, List<VulnerabilityFinding>>> LoadVulnerabilitiesAsync(
            CancellationToken cancellationToken = default)
        {
            if (_vulnerabilityCache != null) return _vulnerabilityCache;

            await EnsureServiceEndpointsAsync(cancellationToken);
            if (string.IsNullOrEmpty(_vulnerabilityIndexUrl))
                return new Dictionary<string, List<VulnerabilityFinding>>(StringComparer.OrdinalIgnoreCase);

            var vulnIndexJson = await _httpClient.GetStringAsync(_vulnerabilityIndexUrl, cancellationToken);
            using var vulnIndexDoc = JsonDocument.Parse(vulnIndexJson);

            var cache = new Dictionary<string, List<VulnerabilityFinding>>(StringComparer.OrdinalIgnoreCase);

            foreach (var page in vulnIndexDoc.RootElement.EnumerateArray())
            {
                var pageUrl = page.GetProperty("@id").GetString()!;
                var pageJson = await _httpClient.GetStringAsync(pageUrl, cancellationToken);
                using var pageDoc = JsonDocument.Parse(pageJson);

                foreach (var packageEntry in pageDoc.RootElement.EnumerateObject())
                {
                    if (!cache.TryGetValue(packageEntry.Name, out var list))
                    {
                        list = new List<VulnerabilityFinding>();
                        cache[packageEntry.Name] = list;
                    }

                    foreach (var advisory in packageEntry.Value.EnumerateArray())
                    {
                        list.Add(new VulnerabilityFinding
                        {
                            PackageName = packageEntry.Name,
                            AdvisoryUrl = advisory.GetProperty("url").GetString() ?? "",
                            AffectedVersionRange = advisory.GetProperty("versions").GetString() ?? "",
                            Severity = MapSeverity(advisory.GetProperty("severity").GetInt32())
                        });
                    }
                }
            }

            _vulnerabilityCache = cache;
            return _vulnerabilityCache;
        }

        public async Task<List<VulnerabilityFinding>> GetVulnerabilitiesAsync(
            string packageName,
            string installedVersion,
            CancellationToken cancellationToken = default)
        {
            var cache = await LoadVulnerabilitiesAsync(cancellationToken);

            if (!cache.TryGetValue(packageName, out var findings))
                return new List<VulnerabilityFinding>();

            return findings
                .Where(f => IsVersionInRange(installedVersion, f.AffectedVersionRange))
                .Select(f => new VulnerabilityFinding
                {
                    PackageName = packageName,
                    AffectedVersionRange = f.AffectedVersionRange,
                    AdvisoryUrl = f.AdvisoryUrl,
                    Severity = f.Severity
                })
                .ToList();
        }

        private static string MapSeverity(int severity) => severity switch
        {
            0 => "Low",
            1 => "Moderate",
            2 => "High",
            3 => "Critical",
            _ => "Unknown"
        };

        private static bool IsVersionInRange(string installedVersion, string range)
        {
            if (!TryParseSemVer(installedVersion, out var installed) || string.IsNullOrWhiteSpace(range))
                return false;

            range = range.Trim();

            // Exact version match like [1.0.0]
            if (range.StartsWith('[') && range.EndsWith(']') && !range.Contains(','))
            {
                return TryParseSemVer(range[1..^1], out var exact) && installed == exact;
            }

            bool minInclusive = range.StartsWith('[');
            bool maxInclusive = range.EndsWith(']');
            var parts = range[1..^1].Split(',');

            if (parts.Length != 2) return false;

            var minStr = parts[0].Trim();
            var maxStr = parts[1].Trim();

            if (!string.IsNullOrEmpty(minStr) && TryParseSemVer(minStr, out var min))
            {
                if (minInclusive ? installed < min : installed <= min)
                    return false;
            }

            if (!string.IsNullOrEmpty(maxStr) && TryParseSemVer(maxStr, out var max))
            {
                if (maxInclusive ? installed > max : installed >= max)
                    return false;
            }

            return true;
        }
    }
}
