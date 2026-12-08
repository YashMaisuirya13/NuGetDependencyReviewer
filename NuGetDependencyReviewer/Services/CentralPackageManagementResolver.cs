using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Probes Directory.Packages.props from a project's directory up to repository root
    /// and extracts deterministic PackageVersion declarations without custom MSBuild evaluation.
    /// </summary>
    public class CentralPackageManagementResolver : ICentralPackageManagementResolver
    {
        private const string PropsFileName = "Directory.Packages.props";
        private readonly IGitHubPullRequestClient _client;

        public CentralPackageManagementResolver(IGitHubPullRequestClient client)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
        }

        public async Task<CentralPackageManagementContext> ResolveAsync(
            string owner,
            string repository,
            string projectFilePath,
            string commitSha,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
                throw new ArgumentException("Project file path cannot be null or empty.", nameof(projectFilePath));

            foreach (var candidatePath in GetCandidatePropsPaths(projectFilePath))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var content = await _client.GetFileContentAsync(
                    owner, repository, candidatePath, commitSha, cancellationToken);

                if (content != null)
                {
                    return ParsePropsContent(candidatePath, content);
                }
            }

            return new CentralPackageManagementContext
            {
                IsFound = false
            };
        }

        internal static List<string> GetCandidatePropsPaths(string projectFilePath)
        {
            var normalized = projectFilePath.Replace('\\', '/').TrimStart('/');
            var lastSlash = normalized.LastIndexOf('/');
            var currentDir = lastSlash >= 0 ? normalized[..lastSlash] : string.Empty;

            var candidates = new List<string>();
            while (true)
            {
                candidates.Add(string.IsNullOrEmpty(currentDir)
                    ? PropsFileName
                    : $"{currentDir}/{PropsFileName}");

                if (string.IsNullOrEmpty(currentDir))
                    break;

                var parentSlash = currentDir.LastIndexOf('/');
                currentDir = parentSlash >= 0 ? currentDir[..parentSlash] : string.Empty;
            }

            return candidates;
        }

        private static CentralPackageManagementContext ParsePropsContent(string propsPath, string xmlContent)
        {
            var context = new CentralPackageManagementContext
            {
                PropsFilePath = propsPath,
                IsFound = true
            };

            XDocument doc;
            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                using var reader = XmlReader.Create(new StringReader(xmlContent), settings);
                doc = XDocument.Load(reader);
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                context.Warnings.Add($"Failed to parse '{propsPath}': {ex.Message}");
                return context;
            }

            // Detect unsupported <Import> directives
            if (doc.Descendants().Any(e => e.Name.LocalName.Equals("Import", StringComparison.OrdinalIgnoreCase)))
            {
                context.HasUnsupportedImports = true;
                context.Warnings.Add($"'{propsPath}' contains <Import> directives which are not evaluated.");
            }

            // Detect ManagePackageVersionsCentrally
            var manageProp = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("ManagePackageVersionsCentrally", StringComparison.OrdinalIgnoreCase));
            if (manageProp != null)
            {
                var hasCond = HasConditionAttribute(manageProp) || HasConditionInAncestors(manageProp);
                var rawVal = manageProp.Value.Trim();
                if (hasCond || ContainsMsBuildProperty(rawVal))
                {
                    context.Warnings.Add($"ManagePackageVersionsCentrally in '{propsPath}' uses conditions or MSBuild properties.");
                }
                else if (bool.TryParse(rawVal, out var parsedBool))
                {
                    context.ManagePackageVersionsCentrally = parsedBool;
                }
            }

            // Parse PackageVersion declarations
            foreach (var element in doc.Descendants().Where(e => e.Name.LocalName.Equals("PackageVersion", StringComparison.OrdinalIgnoreCase)))
            {
                var packageId = element.Attribute("Include")?.Value?.Trim()
                                ?? element.Attribute("Update")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(packageId))
                    continue;

                var versionAttr = element.Attribute("Version");
                var versionEl = element.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase));
                var rawVersion = (versionAttr?.Value ?? versionEl?.Value)?.Trim();

                var hasCondition = HasConditionAttribute(element) ||
                                   (versionEl != null && HasConditionAttribute(versionEl)) ||
                                   HasConditionInAncestors(element);
                var hasProperty = ContainsMsBuildProperty(rawVersion);

                var entry = new CentralPackageVersionEntry
                {
                    PackageId = packageId,
                    Version = string.IsNullOrWhiteSpace(rawVersion) ? null : rawVersion,
                    HasCondition = hasCondition,
                    HasUnsupportedProperty = hasProperty
                };

                if (hasCondition)
                {
                    entry.IsResolved = false;
                    entry.InvestigationReason = $"PackageVersion for '{packageId}' in '{propsPath}' has a Condition attribute.";
                }
                else if (hasProperty)
                {
                    entry.IsResolved = false;
                    entry.InvestigationReason = $"PackageVersion for '{packageId}' in '{propsPath}' uses an MSBuild property expression ('{rawVersion}').";
                }
                else if (string.IsNullOrWhiteSpace(rawVersion))
                {
                    entry.IsResolved = false;
                    entry.InvestigationReason = $"PackageVersion for '{packageId}' in '{propsPath}' is missing a Version value.";
                }
                else
                {
                    entry.IsResolved = true;
                }

                if (context.PackageVersions.TryGetValue(packageId, out var existing))
                {
                    context.HasConflictingDeclarations = true;
                    existing.HasConflict = true;
                    existing.IsResolved = false;
                    existing.Version = null;
                    existing.InvestigationReason = $"Conflicting duplicate PackageVersion declarations for '{packageId}' in '{propsPath}'.";
                    context.Warnings.Add(existing.InvestigationReason);
                }
                else
                {
                    context.PackageVersions[packageId] = entry;
                }
            }

            return context;
        }

        private static bool HasConditionAttribute(XElement element) =>
            element.Attributes().Any(a => a.Name.LocalName.Equals("Condition", StringComparison.OrdinalIgnoreCase));

        private static bool HasConditionInAncestors(XElement element) =>
            element.Ancestors().Any(HasConditionAttribute);

        private static bool ContainsMsBuildProperty(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value.Contains("$(", StringComparison.Ordinal);
    }
}
