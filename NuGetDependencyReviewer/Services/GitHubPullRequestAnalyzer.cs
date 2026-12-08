using NuGet.Versioning;
using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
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
    /// Pull Request Analyzer: retrieves PR metadata, detects changed .csproj files,
    /// resolves Central Package Management (Directory.Packages.props), extracts PackageReference
    /// declarations, and compares base vs. head dependencies.
    /// </summary>
    public class GitHubPullRequestAnalyzer : IGitHubPullRequestAnalyzer
    {
        private readonly IGitHubPullRequestClient _client;
        private readonly ICentralPackageManagementResolver _cpmResolver;

        public GitHubPullRequestAnalyzer(
            IGitHubPullRequestClient client,
            ICentralPackageManagementResolver? cpmResolver = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _cpmResolver = cpmResolver ?? new CentralPackageManagementResolver(client);
        }

        public async Task<PullRequestAnalysisResult> AnalyzeAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("Owner cannot be null or empty.", nameof(owner));
            if (string.IsNullOrWhiteSpace(repository))
                throw new ArgumentException("Repository cannot be null or empty.", nameof(repository));
            if (pullRequestNumber <= 0)
                throw new ArgumentOutOfRangeException(nameof(pullRequestNumber), "Pull request number must be greater than 0.");

            var pr = await _client.GetPullRequestAsync(owner, repository, pullRequestNumber, cancellationToken);
            var filesResult = await _client.GetPullRequestFilesAsync(owner, repository, pullRequestNumber, cancellationToken);

            var result = new PullRequestAnalysisResult
            {
                PullRequest = pr,
                IsFilePaginationComplete = filesResult.IsPaginationComplete,
                IsCentralConfigurationResolved = true
            };

            if (!filesResult.IsPaginationComplete)
            {
                result.Limitations.Add("GitHub PR changed-files pagination was not exhausted; some changed files may be missing.");
            }

            var projectFiles = filesResult.Files
                .Where(IsProjectFile)
                .ToList();

            if (projectFiles.Count == 0)
            {
                result.IsAllRelevantContentRetrieved = true;
                result.IsDependencyAnalysisComplete = result.IsFilePaginationComplete;
                result.Limitations.Add("No .csproj files were changed in this pull request.");
                result.OverallStatus = result.IsFilePaginationComplete ? "NoProjectChanges" : "Incomplete";
                return result;
            }

            var extractionHadErrors = false;

            foreach (var file in projectFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var projectChange = await RetrieveProjectFileChangeAsync(owner, repository, pr, file, cancellationToken);
                result.ChangedProjectFiles.Add(projectChange);

                if (!projectChange.IsContentRetrieved && !string.IsNullOrWhiteSpace(projectChange.RetrievalError))
                {
                    result.Limitations.Add(projectChange.RetrievalError);
                    extractionHadErrors = true;
                }

                // Resolve Central Package Management (Directory.Packages.props) even if not in PR changed files
                CentralPackageManagementContext? baseCpm = null;
                CentralPackageManagementContext? headCpm = null;

                if (projectChange.BaseContent != null)
                {
                    var basePath = string.IsNullOrWhiteSpace(projectChange.PreviousFileName)
                        ? projectChange.FilePath
                        : projectChange.PreviousFileName;
                    baseCpm = await _cpmResolver.ResolveAsync(owner, repository, basePath, pr.BaseCommitSha, cancellationToken);
                    RecordCpmIssues(baseCpm, result);
                }

                if (projectChange.HeadContent != null)
                {
                    headCpm = await _cpmResolver.ResolveAsync(owner, repository, projectChange.FilePath, pr.HeadCommitSha, cancellationToken);
                    RecordCpmIssues(headCpm, result);
                }

                var baseDecls = projectChange.BaseContent != null
                    ? ExtractPackageReferences(projectChange.BaseContent, projectChange.FilePath, baseCpm, result, ref extractionHadErrors)
                    : new Dictionary<string, PackageReferenceDeclaration>(StringComparer.OrdinalIgnoreCase);

                var headDecls = projectChange.HeadContent != null
                    ? ExtractPackageReferences(projectChange.HeadContent, projectChange.FilePath, headCpm, result, ref extractionHadErrors)
                    : new Dictionary<string, PackageReferenceDeclaration>(StringComparer.OrdinalIgnoreCase);

                var changes = CompareDependencies(projectChange, baseDecls, headDecls);
                result.DependencyChanges.AddRange(changes);
            }

            result.IsAllRelevantContentRetrieved = result.ChangedProjectFiles.All(f => f.IsContentRetrieved);

            var hasUnresolvedOrInvestigation = result.DependencyChanges.Any(c => c.RequiresInvestigation || !c.IsVersionResolved);
            if (hasUnresolvedOrInvestigation)
            {
                result.Limitations.Add("One or more package dependency versions are unresolved or require investigation.");
            }

            result.IsDependencyAnalysisComplete =
                result.IsFilePaginationComplete &&
                result.IsAllRelevantContentRetrieved &&
                result.IsCentralConfigurationResolved &&
                !extractionHadErrors &&
                !hasUnresolvedOrInvestigation;

            result.OverallStatus = result.IsDependencyAnalysisComplete ? "Completed" : "Incomplete";
            return result;
        }

        private static void RecordCpmIssues(CentralPackageManagementContext cpm, PullRequestAnalysisResult result)
        {
            if (cpm.HasUnsupportedImports || cpm.HasConflictingDeclarations || cpm.Warnings.Count > 0)
            {
                result.IsCentralConfigurationResolved = false;
                foreach (var warning in cpm.Warnings)
                {
                    if (!result.Limitations.Contains(warning))
                        result.Limitations.Add(warning);
                }
            }
        }

        private static Dictionary<string, PackageReferenceDeclaration> ExtractPackageReferences(
            string xmlContent,
            string projectPath,
            CentralPackageManagementContext? cpm,
            PullRequestAnalysisResult result,
            ref bool extractionHadErrors)
        {
            var declarations = new Dictionary<string, PackageReferenceDeclaration>(StringComparer.OrdinalIgnoreCase);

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
                extractionHadErrors = true;
                result.Limitations.Add($"Failed to parse '{projectPath}' XML: {ex.Message}");
                return declarations;
            }

            if (doc.Descendants().Any(e => e.Name.LocalName.Equals("Import", StringComparison.OrdinalIgnoreCase)))
            {
                result.IsCentralConfigurationResolved = false;
                result.Limitations.Add($"'{projectPath}' contains <Import> directives which are not evaluated.");
            }

            // Check project-level ManagePackageVersionsCentrally override if present
            bool? projectManageCentrally = null;
            var manageProp = doc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("ManagePackageVersionsCentrally", StringComparison.OrdinalIgnoreCase));
            if (manageProp != null)
            {
                if (HasCondition(manageProp) || ContainsMsBuildProperty(manageProp.Value))
                {
                    result.IsCentralConfigurationResolved = false;
                    result.Limitations.Add($"ManagePackageVersionsCentrally in '{projectPath}' uses conditions or MSBuild properties.");
                }
                else if (bool.TryParse(manageProp.Value.Trim(), out var parsedManage))
                {
                    projectManageCentrally = parsedManage;
                }
            }

            foreach (var el in doc.Descendants().Where(e => e.Name.LocalName.Equals("PackageReference", StringComparison.OrdinalIgnoreCase)))
            {
                var includeAttr = el.Attribute("Include")?.Value?.Trim();
                var updateAttr = el.Attribute("Update")?.Value?.Trim();
                var packageId = !string.IsNullOrWhiteSpace(includeAttr) ? includeAttr : updateAttr;
                if (string.IsNullOrWhiteSpace(packageId))
                    continue;

                var versionAttr = el.Attribute("Version")?.Value?.Trim();
                var versionEl = el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase));
                var explicitVersion = !string.IsNullOrWhiteSpace(versionAttr) ? versionAttr : versionEl?.Value?.Trim();
                var isVersionElement = string.IsNullOrWhiteSpace(versionAttr) && versionEl != null;

                var overrideAttr = el.Attribute("VersionOverride")?.Value?.Trim();
                var overrideEl = el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("VersionOverride", StringComparison.OrdinalIgnoreCase));
                var versionOverride = !string.IsNullOrWhiteSpace(overrideAttr) ? overrideAttr : overrideEl?.Value?.Trim();

                var hasCondition = HasCondition(el) ||
                                   (versionEl != null && HasCondition(versionEl)) ||
                                   (overrideEl != null && HasCondition(overrideEl)) ||
                                   el.Ancestors().Any(HasCondition);

                var decl = new PackageReferenceDeclaration
                {
                    PackageId = packageId,
                    IsUpdate = string.IsNullOrWhiteSpace(includeAttr) && !string.IsNullOrWhiteSpace(updateAttr),
                    ExplicitVersion = string.IsNullOrWhiteSpace(explicitVersion) ? null : explicitVersion,
                    VersionOverride = string.IsNullOrWhiteSpace(versionOverride) ? null : versionOverride,
                    PrivateAssets = el.Attribute("PrivateAssets")?.Value?.Trim()
                                    ?? el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("PrivateAssets", StringComparison.OrdinalIgnoreCase))?.Value?.Trim(),
                    IncludeAssets = el.Attribute("IncludeAssets")?.Value?.Trim()
                                    ?? el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("IncludeAssets", StringComparison.OrdinalIgnoreCase))?.Value?.Trim(),
                    ExcludeAssets = el.Attribute("ExcludeAssets")?.Value?.Trim()
                                    ?? el.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("ExcludeAssets", StringComparison.OrdinalIgnoreCase))?.Value?.Trim(),
                    HasCondition = hasCondition
                };

                ResolveDeclarationVersion(decl, isVersionElement, projectManageCentrally, cpm);

                if (declarations.TryGetValue(packageId, out var existing))
                {
                    existing.HasDuplicateConflict = true;
                    existing.IsResolved = false;
                    existing.ResolvedVersion = null;
                    existing.DeclarationSource = "DuplicateConflict";
                    existing.InvestigationReason = $"Duplicate/conflicting PackageReference declarations for '{packageId}' in '{projectPath}'.";
                    result.Limitations.Add(existing.InvestigationReason);
                }
                else
                {
                    declarations[packageId] = decl;
                }
            }

            return declarations;
        }

        private static void ResolveDeclarationVersion(
            PackageReferenceDeclaration decl,
            bool isVersionElement,
            bool? projectManageCentrally,
            CentralPackageManagementContext? cpm)
        {
            if (decl.HasCondition)
            {
                decl.IsResolved = false;
                decl.DeclarationSource = "Conditional";
                decl.InvestigationReason = $"PackageReference for '{decl.PackageId}' is conditional and cannot be deterministically evaluated.";
                return;
            }

            if (!string.IsNullOrWhiteSpace(decl.VersionOverride))
            {
                if (ContainsMsBuildProperty(decl.VersionOverride))
                {
                    decl.HasUnsupportedProperty = true;
                    decl.IsResolved = false;
                    decl.DeclarationSource = "UnresolvedProperty";
                    decl.InvestigationReason = $"VersionOverride for '{decl.PackageId}' uses an MSBuild property ('{decl.VersionOverride}').";
                    return;
                }

                decl.ResolvedVersion = decl.VersionOverride;
                decl.IsResolved = true;
                decl.IsCentrallyManaged = cpm?.IsFound == true;
                decl.DeclarationSource = "VersionOverride";
                return;
            }

            if (!string.IsNullOrWhiteSpace(decl.ExplicitVersion))
            {
                if (ContainsMsBuildProperty(decl.ExplicitVersion))
                {
                    decl.HasUnsupportedProperty = true;
                    decl.IsResolved = false;
                    decl.DeclarationSource = "UnresolvedProperty";
                    decl.InvestigationReason = $"Version for '{decl.PackageId}' uses an MSBuild property ('{decl.ExplicitVersion}').";
                    return;
                }

                decl.ResolvedVersion = decl.ExplicitVersion;
                decl.IsResolved = true;
                decl.IsCentrallyManaged = false;
                decl.DeclarationSource = isVersionElement ? "ExplicitElement" : "ExplicitAttribute";
                return;
            }

            // No explicit version: attempt Central Package Management resolution
            if (projectManageCentrally == false || cpm?.ManagePackageVersionsCentrally == false)
            {
                decl.IsResolved = false;
                decl.DeclarationSource = "MissingVersion";
                decl.InvestigationReason = $"PackageReference for '{decl.PackageId}' has no Version and central package management is disabled.";
                return;
            }

            if (cpm == null || !cpm.IsFound)
            {
                decl.IsResolved = false;
                decl.DeclarationSource = "MissingCentralPackageFile";
                decl.InvestigationReason = $"PackageReference for '{decl.PackageId}' has no Version and no Directory.Packages.props was found.";
                return;
            }

            decl.IsCentrallyManaged = true;
            if (cpm.PackageVersions.TryGetValue(decl.PackageId, out var cpmEntry))
            {
                if (cpmEntry.IsResolved && !string.IsNullOrWhiteSpace(cpmEntry.Version))
                {
                    decl.ResolvedVersion = cpmEntry.Version;
                    decl.IsResolved = true;
                    decl.DeclarationSource = "CentralPackageManagement";
                }
                else
                {
                    decl.IsResolved = false;
                    decl.HasCondition = cpmEntry.HasCondition;
                    decl.HasUnsupportedProperty = cpmEntry.HasUnsupportedProperty;
                    decl.DeclarationSource = "UnresolvedCentralPackageVersion";
                    decl.InvestigationReason = cpmEntry.InvestigationReason ?? $"Central PackageVersion for '{decl.PackageId}' could not be resolved.";
                }
            }
            else
            {
                decl.IsResolved = false;
                decl.DeclarationSource = "MissingCentralPackageVersion";
                decl.InvestigationReason = $"No PackageVersion for '{decl.PackageId}' found in '{cpm.PropsFilePath}'.";
            }
        }

        private static List<PullRequestDependencyChange> CompareDependencies(
            PullRequestProjectFileChange projectChange,
            Dictionary<string, PackageReferenceDeclaration> baseDecls,
            Dictionary<string, PackageReferenceDeclaration> headDecls)
        {
            var changes = new List<PullRequestDependencyChange>();

            if (projectChange.ChangeType == PullRequestFileChangeType.Deleted)
            {
                foreach (var baseDecl in baseDecls.Values.OrderBy(d => d.PackageId, StringComparer.OrdinalIgnoreCase))
                {
                    var reasons = new List<string> { "Project file was deleted in this PR." };
                    if (!baseDecl.IsResolved && !string.IsNullOrWhiteSpace(baseDecl.InvestigationReason))
                        reasons.Add(baseDecl.InvestigationReason);

                    changes.Add(new PullRequestDependencyChange
                    {
                        ProjectFilePath = projectChange.FilePath,
                        PackageId = baseDecl.PackageId,
                        ChangeType = DependencyChangeType.Removed,
                        BaseVersion = baseDecl.ResolvedVersion,
                        HeadVersion = null,
                        BaseDeclarationSource = baseDecl.DeclarationSource,
                        HeadDeclarationSource = "ProjectDeleted",
                        IsCentrallyManaged = baseDecl.IsCentrallyManaged,
                        IsVersionResolved = baseDecl.IsResolved,
                        RequiresInvestigation = !baseDecl.IsResolved,
                        InvestigationReasons = reasons,
                        BaseDeclaration = baseDecl
                    });
                }

                return changes;
            }

            if (projectChange.ChangeType == PullRequestFileChangeType.Added)
            {
                foreach (var headDecl in headDecls.Values.OrderBy(d => d.PackageId, StringComparer.OrdinalIgnoreCase))
                {
                    var reasons = new List<string>();
                    if (!headDecl.IsResolved && !string.IsNullOrWhiteSpace(headDecl.InvestigationReason))
                        reasons.Add(headDecl.InvestigationReason);

                    changes.Add(new PullRequestDependencyChange
                    {
                        ProjectFilePath = projectChange.FilePath,
                        PackageId = headDecl.PackageId,
                        ChangeType = DependencyChangeType.Added,
                        BaseVersion = null,
                        HeadVersion = headDecl.ResolvedVersion,
                        BaseDeclarationSource = "ProjectAdded",
                        HeadDeclarationSource = headDecl.DeclarationSource,
                        IsCentrallyManaged = headDecl.IsCentrallyManaged,
                        IsVersionResolved = headDecl.IsResolved,
                        RequiresInvestigation = !headDecl.IsResolved,
                        InvestigationReasons = reasons,
                        HeadDeclaration = headDecl
                    });
                }

                return changes;
            }

            var allIds = baseDecls.Keys
                .Union(headDecls.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase);

            foreach (var pkgId in allIds)
            {
                baseDecls.TryGetValue(pkgId, out var baseDecl);
                headDecls.TryGetValue(pkgId, out var headDecl);

                if (baseDecl == null && headDecl != null)
                {
                    var reasons = new List<string>();
                    if (!headDecl.IsResolved && !string.IsNullOrWhiteSpace(headDecl.InvestigationReason))
                        reasons.Add(headDecl.InvestigationReason);

                    changes.Add(new PullRequestDependencyChange
                    {
                        ProjectFilePath = projectChange.FilePath,
                        PackageId = pkgId,
                        ChangeType = DependencyChangeType.Added,
                        BaseVersion = null,
                        HeadVersion = headDecl.ResolvedVersion,
                        BaseDeclarationSource = "NotPresent",
                        HeadDeclarationSource = headDecl.DeclarationSource,
                        IsCentrallyManaged = headDecl.IsCentrallyManaged,
                        IsVersionResolved = headDecl.IsResolved,
                        RequiresInvestigation = !headDecl.IsResolved,
                        InvestigationReasons = reasons,
                        HeadDeclaration = headDecl
                    });
                    continue;
                }

                if (baseDecl != null && headDecl == null)
                {
                    var reasons = new List<string>();
                    if (!baseDecl.IsResolved && !string.IsNullOrWhiteSpace(baseDecl.InvestigationReason))
                        reasons.Add(baseDecl.InvestigationReason);

                    changes.Add(new PullRequestDependencyChange
                    {
                        ProjectFilePath = projectChange.FilePath,
                        PackageId = pkgId,
                        ChangeType = DependencyChangeType.Removed,
                        BaseVersion = baseDecl.ResolvedVersion,
                        HeadVersion = null,
                        BaseDeclarationSource = baseDecl.DeclarationSource,
                        HeadDeclarationSource = "NotPresent",
                        IsCentrallyManaged = baseDecl.IsCentrallyManaged,
                        IsVersionResolved = baseDecl.IsResolved,
                        RequiresInvestigation = !baseDecl.IsResolved,
                        InvestigationReasons = reasons,
                        BaseDeclaration = baseDecl
                    });
                    continue;
                }

                // Both base and head declarations exist
                var b = baseDecl!;
                var h = headDecl!;
                var invReasons = new List<string>();
                if (!b.IsResolved && !string.IsNullOrWhiteSpace(b.InvestigationReason))
                    invReasons.Add($"Base: {b.InvestigationReason}");
                if (!h.IsResolved && !string.IsNullOrWhiteSpace(h.InvestigationReason))
                    invReasons.Add($"Head: {h.InvestigationReason}");

                DependencyChangeType changeType;
                bool isResolved;

                if (!b.IsResolved || !h.IsResolved)
                {
                    changeType = DependencyChangeType.Unresolved;
                    isResolved = false;
                }
                else if (NuGetVersion.TryParse(b.ResolvedVersion, out var baseVer) &&
                         NuGetVersion.TryParse(h.ResolvedVersion, out var headVer))
                {
                    isResolved = true;
                    if (headVer > baseVer)
                        changeType = DependencyChangeType.Upgraded;
                    else if (headVer < baseVer)
                        changeType = DependencyChangeType.Downgraded;
                    else
                        changeType = DependencyChangeType.Unchanged;
                }
                else
                {
                    changeType = DependencyChangeType.Unresolved;
                    isResolved = false;
                    invReasons.Add($"Unable to parse semantic versions ('{b.ResolvedVersion}' vs '{h.ResolvedVersion}') via NuGet.Versioning.");
                }

                changes.Add(new PullRequestDependencyChange
                {
                    ProjectFilePath = projectChange.FilePath,
                    PackageId = pkgId,
                    ChangeType = changeType,
                    BaseVersion = b.ResolvedVersion,
                    HeadVersion = h.ResolvedVersion,
                    BaseDeclarationSource = b.DeclarationSource,
                    HeadDeclarationSource = h.DeclarationSource,
                    IsCentrallyManaged = b.IsCentrallyManaged || h.IsCentrallyManaged,
                    IsVersionResolved = isResolved,
                    RequiresInvestigation = !isResolved,
                    InvestigationReasons = invReasons,
                    BaseDeclaration = b,
                    HeadDeclaration = h
                });
            }

            return changes;
        }

        private async Task<PullRequestProjectFileChange> RetrieveProjectFileChangeAsync(
            string owner,
            string repository,
            GitHubPullRequest pr,
            GitHubPullRequestFile file,
            CancellationToken cancellationToken)
        {
            var change = new PullRequestProjectFileChange
            {
                FilePath = file.FilePath,
                PreviousFileName = file.PreviousFileName,
                ChangeType = file.ChangeType
            };

            var missingErrors = new List<string>();

            switch (file.ChangeType)
            {
                case PullRequestFileChangeType.Added:
                    change.HeadContent = await _client.GetFileContentAsync(
                        owner, repository, file.FilePath, pr.HeadCommitSha, cancellationToken);
                    if (change.HeadContent == null)
                        missingErrors.Add($"Missing head content for added project '{file.FilePath}' at {pr.HeadCommitSha}.");
                    break;

                case PullRequestFileChangeType.Deleted:
                    change.BaseContent = await _client.GetFileContentAsync(
                        owner, repository, file.FilePath, pr.BaseCommitSha, cancellationToken);
                    if (change.BaseContent == null)
                        missingErrors.Add($"Missing base content for deleted project '{file.FilePath}' at {pr.BaseCommitSha}.");
                    break;

                case PullRequestFileChangeType.Renamed:
                    var basePath = string.IsNullOrWhiteSpace(file.PreviousFileName)
                        ? file.FilePath
                        : file.PreviousFileName;

                    change.BaseContent = await _client.GetFileContentAsync(
                        owner, repository, basePath, pr.BaseCommitSha, cancellationToken);
                    if (change.BaseContent == null)
                        missingErrors.Add($"Missing base content for renamed project '{basePath}' at {pr.BaseCommitSha}.");

                    change.HeadContent = await _client.GetFileContentAsync(
                        owner, repository, file.FilePath, pr.HeadCommitSha, cancellationToken);
                    if (change.HeadContent == null)
                        missingErrors.Add($"Missing head content for renamed project '{file.FilePath}' at {pr.HeadCommitSha}.");
                    break;

                default: // Modified or Other
                    change.BaseContent = await _client.GetFileContentAsync(
                        owner, repository, file.FilePath, pr.BaseCommitSha, cancellationToken);
                    if (change.BaseContent == null)
                        missingErrors.Add($"Missing base content for project '{file.FilePath}' at {pr.BaseCommitSha}.");

                    change.HeadContent = await _client.GetFileContentAsync(
                        owner, repository, file.FilePath, pr.HeadCommitSha, cancellationToken);
                    if (change.HeadContent == null)
                        missingErrors.Add($"Missing head content for project '{file.FilePath}' at {pr.HeadCommitSha}.");
                    break;
            }

            change.IsContentRetrieved = missingErrors.Count == 0;
            if (missingErrors.Count > 0)
                change.RetrievalError = string.Join(" ", missingErrors);

            return change;
        }

        private static bool IsProjectFile(GitHubPullRequestFile file)
        {
            return file.FilePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                   (!string.IsNullOrWhiteSpace(file.PreviousFileName) &&
                    file.PreviousFileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasCondition(XElement element) =>
            element.Attributes().Any(a => a.Name.LocalName.Equals("Condition", StringComparison.OrdinalIgnoreCase));

        private static bool ContainsMsBuildProperty(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value.Contains("$(", StringComparison.Ordinal);
    }
}
