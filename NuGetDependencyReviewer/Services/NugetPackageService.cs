using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.Json;

namespace NuGetDependencyReviewer.Services
{
    public class NugetPackageService : INugetPackageService
    {
        private readonly HttpClient _httpClient;
        private string? _registrationBaseUrl;
        private Dictionary<string, List<VulnerabilityFinding>>? _vulnerabilityCache;

        public NugetPackageService()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            _httpClient = new HttpClient(handler);
        }
        private async Task<string> GetRegistrationBaseUrlAsync()
        {
            try
            {
                if (_registrationBaseUrl != null) return _registrationBaseUrl;

                var json = await _httpClient.GetStringAsync("https://api.nuget.org/v3/index.json");
                using var doc = JsonDocument.Parse(json);

                var resource = doc.RootElement.GetProperty("resources")
                    .EnumerateArray()
                    .First(r => r.GetProperty("@type").GetString() == "RegistrationsBaseUrl/3.6.0");

                _registrationBaseUrl = resource.GetProperty("@id").GetString()!;
                return _registrationBaseUrl;
            }
            catch (Exception ex)
            {
                throw;
            }
        }
        public async Task<string?> GetLatestVersionAsync(string packageId)
        {
            var baseUrl = await GetRegistrationBaseUrlAsync();
            var url = $"{baseUrl}{packageId.ToLowerInvariant()}/index.json";

            using var response = await _httpClient.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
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
                    pageDoc = JsonDocument.Parse(await _httpClient.GetStringAsync(pageUrl));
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
                            return version;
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

        public async Task<Dictionary<string, List<VulnerabilityFinding>>> LoadVulnerabilitiesAsync()
        {
            if (_vulnerabilityCache != null) return _vulnerabilityCache;

            var indexJson = await _httpClient.GetStringAsync("https://api.nuget.org/v3/index.json");
            using var indexDoc = JsonDocument.Parse(indexJson);

            var vulnResource = indexDoc.RootElement.GetProperty("resources")
                .EnumerateArray()
                .First(r => r.GetProperty("@type").GetString() == "VulnerabilityInfo/6.7.0");

            var vulnIndexUrl = vulnResource.GetProperty("@id").GetString()!;
            var vulnIndexJson = await _httpClient.GetStringAsync(vulnIndexUrl);
            using var vulnIndexDoc = JsonDocument.Parse(vulnIndexJson);

            var cache = new Dictionary<string, List<VulnerabilityFinding>>(StringComparer.OrdinalIgnoreCase);

            foreach (var page in vulnIndexDoc.RootElement.EnumerateArray())
            {
                var pageUrl = page.GetProperty("@id").GetString()!;
                var pageJson = await _httpClient.GetStringAsync(pageUrl);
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
        public async Task<List<VulnerabilityFinding>> GetVulnerabilitiesAsync(string packageName, string installedVersion)
        {
            var cache = await LoadVulnerabilitiesAsync();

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
