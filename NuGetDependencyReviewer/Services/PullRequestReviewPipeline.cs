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
    /// Orchestrates read-only GitHub PR dependency review by adapting PR base-vs-head changes
    /// into two independent assessments:
    /// 1) PR Change Assessment (BaseVersion -> PRVersion)
    /// 2) Upgrade Opportunity Assessment (PRVersion -> LatestAvailableVersion)
    /// </summary>
    public class PullRequestReviewPipeline : IPullRequestReviewPipeline
    {
        private readonly IGitHubPullRequestAnalyzer _prAnalyzer;
        private readonly INugetPackageService _nugetPackageService;
        private readonly IPackageEvidenceCollector _evidenceCollector;
        private readonly IReleaseHistoryService _releaseHistoryService;
        private readonly IReleaseChangeAnalyzer _releaseChangeAnalyzer;
        private readonly ITargetFrameworkDetector _targetFrameworkDetector;
        private readonly ICompatibilityAnalysisEngine _compatibilityEngine;
        private readonly IDependencyRiskAnalyzer _riskAnalyzer;
        private readonly IDependencyRiskAggregator _riskAggregator;
        private readonly IUpgradePlanningEngine _upgradePlanningEngine;
        private readonly IAIDependencyReviewAgent? _aiAgent;

        public PullRequestReviewPipeline(
            IGitHubPullRequestAnalyzer prAnalyzer,
            INugetPackageService nugetPackageService,
            IPackageEvidenceCollector evidenceCollector,
            IReleaseHistoryService releaseHistoryService,
            IReleaseChangeAnalyzer releaseChangeAnalyzer,
            ITargetFrameworkDetector targetFrameworkDetector,
            ICompatibilityAnalysisEngine compatibilityEngine,
            IDependencyRiskAnalyzer riskAnalyzer,
            IDependencyRiskAggregator riskAggregator,
            IUpgradePlanningEngine upgradePlanningEngine,
            IAIDependencyReviewAgent? aiAgent = null)
        {
            _prAnalyzer = prAnalyzer ?? throw new ArgumentNullException(nameof(prAnalyzer));
            _nugetPackageService = nugetPackageService ?? throw new ArgumentNullException(nameof(nugetPackageService));
            _evidenceCollector = evidenceCollector ?? throw new ArgumentNullException(nameof(evidenceCollector));
            _releaseHistoryService = releaseHistoryService ?? throw new ArgumentNullException(nameof(releaseHistoryService));
            _releaseChangeAnalyzer = releaseChangeAnalyzer ?? throw new ArgumentNullException(nameof(releaseChangeAnalyzer));
            _targetFrameworkDetector = targetFrameworkDetector ?? throw new ArgumentNullException(nameof(targetFrameworkDetector));
            _compatibilityEngine = compatibilityEngine ?? throw new ArgumentNullException(nameof(compatibilityEngine));
            _riskAnalyzer = riskAnalyzer ?? throw new ArgumentNullException(nameof(riskAnalyzer));
            _riskAggregator = riskAggregator ?? throw new ArgumentNullException(nameof(riskAggregator));
            _upgradePlanningEngine = upgradePlanningEngine ?? throw new ArgumentNullException(nameof(upgradePlanningEngine));
            _aiAgent = aiAgent;
        }

        public async Task<PullRequestAnalysisResult> ExecuteAsync(
            string owner,
            string repository,
            int pullRequestNumber,
            CancellationToken cancellationToken = default)
        {
            // 1. PR dependency extraction (Phase 1-3)
            var result = await _prAnalyzer.AnalyzeAsync(owner, repository, pullRequestNumber, cancellationToken);

            if (result.DependencyChanges.Count == 0)
            {
                result.IsAIReviewAvailable = false;
                return result;
            }

            // Detect target frameworks per project file from PR head (or base if deleted)
            var tfmsByProject = ExtractProjectTargetFrameworks(result.ChangedProjectFiles);

            // Adapter inputs kept strictly independent:
            // - prAdapterInput evaluates BaseVersion -> PRVersion
            // - opportunityInput evaluates PRVersion -> LatestAvailableVersion
            var prAdapterInput = new DependencyReviewResult();
            var opportunityInput = new DependencyReviewResult();
            var downgradePackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var change in result.DependencyChanges)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var review = new PullRequestDependencyReview
                {
                    DependencyChange = change,
                    PrChangeAssessment = new PullRequestChangeAssessment
                    {
                        PackageId = change.PackageId,
                        ChangeType = change.ChangeType,
                        BaseVersion = change.BaseVersion,
                        PrVersion = change.HeadVersion
                    }
                };

                // Removed packages: do not run upgrade or compatibility checks
                if (change.ChangeType == DependencyChangeType.Removed)
                {
                    review.PrChangeAssessment.DeterministicRisk = DependencyRisk.Low;
                    review.PrChangeAssessment.IsEvidenceComplete = change.IsVersionResolved;
                    review.PrChangeAssessment.Limitations.Add("Package was removed in this PR; no upgrade recommendations apply.");
                    result.DependencyReviews.Add(review);
                    continue;
                }

                // Unresolved packages: remain RequiresInvestigation; do not invent versions
                if (change.ChangeType == DependencyChangeType.Unresolved || !change.IsVersionResolved || string.IsNullOrWhiteSpace(change.HeadVersion))
                {
                    review.PrChangeAssessment.DeterministicRisk = DependencyRisk.Medium;
                    review.PrChangeAssessment.IsEvidenceComplete = false;
                    review.PrChangeAssessment.Limitations.AddRange(change.InvestigationReasons);
                    result.DependencyReviews.Add(review);
                    continue;
                }

                var prVersion = change.HeadVersion!;
                var projectTfms = tfmsByProject.TryGetValue(change.ProjectFilePath, out var tfms)
                    ? tfms
                    : new List<string>();

                // 2. NuGet package evidence retrieval
                PackageEvidence? evidence = null;
                try
                {
                    evidence = await _evidenceCollector.CollectEvidenceAsync(change.PackageId, prVersion, cancellationToken);
                    review.PrChangeAssessment.Evidence = evidence;

                    if (string.IsNullOrWhiteSpace(evidence.LatestVersion) ||
                        string.Equals(evidence.LatestVersion, "N/A", StringComparison.OrdinalIgnoreCase))
                    {
                        result.HasMissingNuGetMetadata = true;
                        review.PrChangeAssessment.Limitations.Add($"Latest NuGet version metadata is unavailable for '{change.PackageId}'.");
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.HasMissingNuGetMetadata = true;
                    review.PrChangeAssessment.Limitations.Add($"Failed to retrieve NuGet metadata for '{change.PackageId}': {ex.Message}");
                }

                // 3. Vulnerability detection against PRVersion
                var prVulns = new List<VulnerabilityFinding>();
                try
                {
                    prVulns = await _nugetPackageService.GetVulnerabilitiesAsync(change.PackageId, prVersion, cancellationToken);
                    review.PrChangeAssessment.Vulnerabilities = prVulns;
                    prAdapterInput.Vulnerabilities.AddRange(prVulns);
                    opportunityInput.Vulnerabilities.AddRange(prVulns);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.HasMissingVulnerabilityEvidence = true;
                    review.PrChangeAssessment.Limitations.Add($"Failed to retrieve vulnerability evidence for '{change.PackageId}': {ex.Message}");
                }

                // 4. Release history and release change analysis (Upgraded only: BaseVersion -> PRVersion)
                PackageChangeAnalysis? prChangeAnalysis = null;
                if (change.ChangeType == DependencyChangeType.Upgraded && !string.IsNullOrWhiteSpace(change.BaseVersion))
                {
                    var releaseHistory = await _releaseHistoryService.GetReleaseHistoryAsync(
                        change.PackageId,
                        evidence?.RepositoryUrl,
                        change.BaseVersion!,
                        prVersion,
                        cancellationToken);

                    review.PrChangeAssessment.ReleaseHistory = releaseHistory;
                    prAdapterInput.ReleaseHistories.Add(releaseHistory);

                    prChangeAnalysis = _releaseChangeAnalyzer.Analyze(
                        change.PackageId,
                        change.BaseVersion!,
                        prVersion,
                        releaseHistory);

                    review.PrChangeAssessment.ReleaseChangeAnalysis = prChangeAnalysis;
                    prAdapterInput.ChangeAnalyses.Add(prChangeAnalysis);

                    if (!prChangeAnalysis.Coverage.IsCoverageComplete)
                    {
                        result.HasIncompleteReleaseCoverage = true;
                        review.PrChangeAssessment.Limitations.Add(
                            $"Release coverage between {change.BaseVersion} and {prVersion} is {prChangeAnalysis.Coverage.CoverageStatus}.");
                    }
                }
                else if (change.ChangeType == DependencyChangeType.Downgraded)
                {
                    downgradePackages.Add(change.PackageId);
                    review.PrChangeAssessment.Limitations.Add(
                        $"Release change comparison is not performed for downgraded dependency '{change.PackageId}' ({change.BaseVersion} -> {prVersion}); verify behavioral/API impact manually.");
                }

                // 5. Compatibility analysis against PRVersion
                var prUpdateType = MapPrUpdateType(change);
                var prDep = new NugetDependency
                {
                    PackageName = change.PackageId,
                    InstalledVersion = change.BaseVersion ?? prVersion,
                    LatestVersion = prVersion,
                    UpdateType = prUpdateType,
                    ProjectUrl = evidence?.ProjectUrl,
                    RepositoryUrl = evidence?.RepositoryUrl,
                    ReleaseNotes = evidence?.ReleaseNotes,
                    NuGetPackageUrl = evidence?.NuGetPackageUrl,
                    SupportedFrameworks = evidence?.SupportedFrameworks ?? new List<string>(),
                    PackageDependencies = evidence?.PackageDependencies ?? new List<PackageDependencySpec>()
                };

                var compatResult = _compatibilityEngine.Analyze(
                    projectTfms,
                    new[] { prDep },
                    prChangeAnalysis != null ? new[] { prChangeAnalysis } : Array.Empty<PackageChangeAnalysis>());

                review.PrChangeAssessment.CompatibilityFindings = compatResult.Findings;
                prAdapterInput.CompatibilityAnalysis.TargetFrameworks = compatResult.TargetFrameworks;
                prAdapterInput.CompatibilityAnalysis.Findings.AddRange(compatResult.Findings);

                if (compatResult.Findings.Any(f => f.CompatibilityStatus == CompatibilityStatus.Unknown))
                {
                    result.HasUnknownCompatibility = true;
                    review.PrChangeAssessment.Limitations.Add($"Framework compatibility for '{change.PackageId}' {prVersion} is Unknown.");
                }

                // 6. Deterministic PR risk analysis (independent of LatestAvailableVersion)
                var deterministicPrRisk = _riskAnalyzer.AnalyzeRisk(prDep, prVulns);
                if (change.ChangeType == DependencyChangeType.Downgraded && deterministicPrRisk < DependencyRisk.Medium)
                {
                    deterministicPrRisk = DependencyRisk.Medium;
                }

                prDep.Risk = deterministicPrRisk;
                review.PrChangeAssessment.DeterministicRisk = deterministicPrRisk;
                prAdapterInput.Dependencies.Add(prDep);
                if (evidence != null)
                    prAdapterInput.PackageEvidences.Add(evidence);

                review.PrChangeAssessment.IsEvidenceComplete =
                    review.PrChangeAssessment.Limitations.Count == 0 &&
                    !result.HasMissingNuGetMetadata &&
                    !result.HasMissingVulnerabilityEvidence;

                // Build independent Assessment B input (PRVersion -> LatestAvailableVersion)
                var latestVersion = evidence?.LatestVersion;
                if (!string.IsNullOrWhiteSpace(latestVersion) &&
                    !string.Equals(latestVersion, "N/A", StringComparison.OrdinalIgnoreCase))
                {
                    var oppUpdateType = _nugetPackageService.GetUpdateType(prVersion, latestVersion);
                    var oppDep = new NugetDependency
                    {
                        PackageName = change.PackageId,
                        InstalledVersion = prVersion,
                        LatestVersion = latestVersion,
                        UpdateType = oppUpdateType,
                        ProjectUrl = evidence?.ProjectUrl,
                        RepositoryUrl = evidence?.RepositoryUrl,
                        ReleaseNotes = evidence?.ReleaseNotes,
                        NuGetPackageUrl = evidence?.NuGetPackageUrl,
                        SupportedFrameworks = evidence?.SupportedFrameworks ?? new List<string>(),
                        PackageDependencies = evidence?.PackageDependencies ?? new List<PackageDependencySpec>()
                    };
                    oppDep.Risk = _riskAnalyzer.AnalyzeRisk(oppDep, prVulns);
                    opportunityInput.Dependencies.Add(oppDep);

                    var oppCompat = _compatibilityEngine.Analyze(
                        projectTfms,
                        new[] { oppDep },
                        Array.Empty<PackageChangeAnalysis>());
                    opportunityInput.CompatibilityAnalysis.TargetFrameworks = oppCompat.TargetFrameworks;
                    opportunityInput.CompatibilityAnalysis.Findings.AddRange(oppCompat.Findings);

                    opportunityInput.ChangeAnalyses.Add(new PackageChangeAnalysis
                    {
                        PackageId = change.PackageId,
                        InstalledVersion = prVersion,
                        TargetVersion = latestVersion,
                        EvidenceStatus = oppDep.IsOutdated ? "Available" : "UpToDate",
                        Coverage = new ReleaseCoverageResult
                        {
                            InstalledVersion = prVersion,
                            TargetVersion = latestVersion,
                            IsCoverageComplete = true,
                            CoverageStatus = oppDep.IsOutdated ? "Complete" : "UpToDate"
                        }
                    });
                }

                result.DependencyReviews.Add(review);
            }

            // 7. Optional AI evidence-aware review (single call; never determines completeness or overrides deterministic risk)
            EvidenceAwareReviewResult? aiReview = null;
            if (_aiAgent != null && prAdapterInput.Dependencies.Count > 0)
            {
                try
                {
                    aiReview = await _aiAgent.AnalyzeReviewWithEvidenceAsync(prAdapterInput, cancellationToken);
                    result.AIReviewResult = aiReview;
                    result.IsAIReviewAvailable = true;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.IsAIReviewAvailable = false;
                    result.Limitations.Add($"Optional AI review unavailable: {ex.Message}");
                }
            }

            // 8a. PR Change Aggregation (Assessment A)
            var prAggregatedRisks = _riskAggregator.Aggregate(prAdapterInput, aiReview);
            foreach (var review in result.DependencyReviews)
            {
                var prAgg = prAggregatedRisks.FirstOrDefault(r =>
                    string.Equals(r.PackageId, review.DependencyChange.PackageId, StringComparison.OrdinalIgnoreCase));

                if (prAgg != null)
                {
                    if (downgradePackages.Contains(review.DependencyChange.PackageId) &&
                        !prAgg.RiskFactors.Any(f => f.FactorType == "Downgrade"))
                    {
                        prAgg.RiskFactors.Add(new RiskFactor
                        {
                            FactorType = "Downgrade",
                            Description = $"Package downgraded from {review.PrChangeAssessment.BaseVersion} to {review.PrChangeAssessment.PrVersion}.",
                            Severity = DependencyRisk.Medium,
                            IsDeterministic = true,
                            EvidenceSource = "PullRequestDiff",
                            ValidationStatus = "Verified",
                            ValidationReason = "Deterministic version comparison via NuGet.Versioning."
                        });
                        if (prAgg.OverallRisk < DependencyRisk.Medium)
                            prAgg.OverallRisk = DependencyRisk.Medium;
                    }

                    review.PrChangeAssessment.AggregatedRisk = prAgg;
                }

                if (aiReview != null)
                {
                    review.PrChangeAssessment.AiClaims = aiReview.AiClaims
                        .Where(c => string.Equals(c.PackageName, review.DependencyChange.PackageId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }
            }

            // 8b. Independent Upgrade Opportunity Aggregation & Planning (Assessment B: PRVersion -> LatestAvailableVersion)
            if (opportunityInput.Dependencies.Count > 0)
            {
                var oppAggregatedRisks = _riskAggregator.Aggregate(opportunityInput, aiReviewResult: null);
                opportunityInput.AggregatedRisks = oppAggregatedRisks;

                var oppPlan = _upgradePlanningEngine.CreatePlan(
                    result.ChangedProjectFiles.FirstOrDefault()?.FilePath ?? string.Empty,
                    opportunityInput,
                    aiReviewResult: null);
                result.UpgradeOpportunityPlan = oppPlan;

                foreach (var review in result.DependencyReviews)
                {
                    var pkgId = review.DependencyChange.PackageId;
                    var oppDep = opportunityInput.Dependencies.FirstOrDefault(d =>
                        string.Equals(d.PackageName, pkgId, StringComparison.OrdinalIgnoreCase));
                    if (oppDep == null)
                        continue;

                    var oppAgg = oppAggregatedRisks.FirstOrDefault(r =>
                        string.Equals(r.PackageId, pkgId, StringComparison.OrdinalIgnoreCase));
                    var oppStep = oppPlan.Steps.FirstOrDefault(s =>
                        string.Equals(s.PackageId, pkgId, StringComparison.OrdinalIgnoreCase))
                        ?? oppPlan.BlockedPackages.FirstOrDefault(s =>
                            string.Equals(s.PackageId, pkgId, StringComparison.OrdinalIgnoreCase));

                    review.UpgradeOpportunity = new UpgradeOpportunityAssessment
                    {
                        PackageId = pkgId,
                        PrVersion = oppDep.InstalledVersion,
                        LatestAvailableVersion = oppDep.LatestVersion,
                        IsOutdatedFromLatest = oppDep.IsOutdated,
                        OpportunityUpdateType = oppDep.UpdateType,
                        AggregatedRisk = oppAgg,
                        RecommendedUpgradeStep = oppStep,
                        IsAvailable = true
                    };
                }
            }

            // 9. Update deterministic completeness (AI unavailability alone does NOT mark deterministic analysis incomplete)
            if (result.HasMissingNuGetMetadata)
                result.Limitations.Add("One or more packages had missing NuGet metadata.");
            if (result.HasMissingVulnerabilityEvidence)
                result.Limitations.Add("One or more packages had missing vulnerability evidence.");
            if (result.HasIncompleteReleaseCoverage)
                result.Limitations.Add("One or more upgraded packages had incomplete release history coverage.");
            if (result.HasUnknownCompatibility)
                result.Limitations.Add("One or more packages had Unknown framework compatibility.");

            result.IsDependencyAnalysisComplete =
                result.IsFilePaginationComplete &&
                result.IsAllRelevantContentRetrieved &&
                result.IsCentralConfigurationResolved &&
                !result.HasMissingNuGetMetadata &&
                !result.HasMissingVulnerabilityEvidence &&
                !result.HasIncompleteReleaseCoverage &&
                !result.HasUnknownCompatibility &&
                !result.DependencyChanges.Any(c => c.RequiresInvestigation);

            result.OverallStatus = result.IsDependencyAnalysisComplete ? "Completed" : "Incomplete";
            return result;
        }

        private Dictionary<string, List<string>> ExtractProjectTargetFrameworks(List<PullRequestProjectFileChange> projectFiles)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var proj in projectFiles)
            {
                var xml = proj.HeadContent ?? proj.BaseContent;
                if (string.IsNullOrWhiteSpace(xml))
                    continue;

                try
                {
                    var settings = new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null
                    };
                    using var reader = XmlReader.Create(new StringReader(xml), settings);
                    var doc = XDocument.Load(reader);
                    map[proj.FilePath] = _targetFrameworkDetector.DetectTargetFrameworks(doc).ToList();
                }
                catch
                {
                    map[proj.FilePath] = new List<string>();
                }
            }

            return map;
        }

        private static UpdateType MapPrUpdateType(PullRequestDependencyChange change)
        {
            if (change.ChangeType == DependencyChangeType.Upgraded &&
                !string.IsNullOrWhiteSpace(change.BaseVersion) &&
                !string.IsNullOrWhiteSpace(change.HeadVersion) &&
                NuGetVersion.TryParse(change.BaseVersion, out var bVer) &&
                NuGetVersion.TryParse(change.HeadVersion, out var hVer))
            {
                if (hVer.Major > bVer.Major) return UpdateType.Major;
                if (hVer.Minor > bVer.Minor) return UpdateType.Minor;
                if (hVer > bVer) return UpdateType.Patch;
            }

            return UpdateType.UpToDate;
        }
    }
}
