using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class PullRequestReviewPipelineTests
    {
        [Fact]
        public async Task ExecuteAsync_AddedDependency_AssessesWithoutInventingBaseVersion()
        {
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "Serilog",
                    ChangeType = DependencyChangeType.Added,
                    BaseVersion = null,
                    HeadVersion = "4.4.2",
                    IsVersionResolved = true
                },
                headXml: "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            var pipeline = CreatePipeline(analyzer);
            var result = await pipeline.ExecuteAsync("org", "repo", 1);

            var review = Assert.Single(result.DependencyReviews);
            Assert.Equal(DependencyChangeType.Added, review.PrChangeAssessment.ChangeType);
            Assert.Null(review.PrChangeAssessment.BaseVersion);
            Assert.Equal("4.4.2", review.PrChangeAssessment.PrVersion);
            Assert.Equal(DependencyRisk.Low, review.PrChangeAssessment.DeterministicRisk);
            Assert.NotNull(review.UpgradeOpportunity);
        }

        [Fact]
        public async Task ExecuteAsync_RemovedDependency_ReceivesNoUpgradeRecommendations()
        {
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "OldPkg",
                    ChangeType = DependencyChangeType.Removed,
                    BaseVersion = "1.0.0",
                    HeadVersion = null,
                    IsVersionResolved = true
                });

            var pipeline = CreatePipeline(analyzer);
            var result = await pipeline.ExecuteAsync("org", "repo", 2);

            var review = Assert.Single(result.DependencyReviews);
            Assert.Equal(DependencyChangeType.Removed, review.PrChangeAssessment.ChangeType);
            Assert.Null(review.UpgradeOpportunity);
            Assert.Null(result.UpgradeOpportunityPlan);
        }

        [Fact]
        public async Task ExecuteAsync_UpgradedDependency_AnalyzesReleasesFromBaseToPrVersionAndCompatibility()
        {
            var releaseUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0";
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "Serilog",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "2.12.0",
                    HeadVersion = "4.0.0",
                    IsVersionResolved = true
                },
                headXml: "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            var releaseService = new StubReleaseHistoryService
            {
                History = new PackageReleaseHistory
                {
                    PackageId = "Serilog",
                    IsAvailable = true,
                    IsPaginationExhausted = true,
                    SourceType = "GitHubRelease",
                    Releases = new List<ReleaseEntry>
                    {
                        new()
                        {
                            Tag = "v3.0.0",
                            Title = "3.0.0",
                            Description = "* New feature - Updated core.",
                            SourceUrl = "https://github.com/serilog/serilog/releases/tag/v3.0.0"
                        },
                        new()
                        {
                            Tag = "v4.0.0",
                            Title = "4.0.0",
                            Description = "* Breaking change: Dropped legacy target.",
                            SourceUrl = releaseUrl
                        }
                    }
                }
            };

            var pipeline = CreatePipeline(analyzer, releaseService: releaseService);
            var result = await pipeline.ExecuteAsync("org", "repo", 3);

            var review = Assert.Single(result.DependencyReviews);
            Assert.NotNull(review.PrChangeAssessment.ReleaseChangeAnalysis);
            Assert.Equal("2.12.0", review.PrChangeAssessment.ReleaseChangeAnalysis!.InstalledVersion);
            Assert.Equal("4.0.0", review.PrChangeAssessment.ReleaseChangeAnalysis.TargetVersion);
            Assert.Contains(review.PrChangeAssessment.CompatibilityFindings, f => f.FindingType == "DocumentedBreakingChange");
            Assert.Equal(DependencyRisk.High, review.PrChangeAssessment.AggregatedRisk!.OverallRisk);
            Assert.True(result.IsDependencyAnalysisComplete);
        }

        [Fact]
        public async Task ExecuteAsync_DowngradedDependency_PreservesDowngradeFactorWithoutInventingReleaseNotes()
        {
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "Newtonsoft.Json",
                    ChangeType = DependencyChangeType.Downgraded,
                    BaseVersion = "13.0.4",
                    HeadVersion = "13.0.1",
                    IsVersionResolved = true
                },
                headXml: "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            var releaseService = new StubReleaseHistoryService();
            var pipeline = CreatePipeline(analyzer, releaseService: releaseService);
            var result = await pipeline.ExecuteAsync("org", "repo", 4);

            var review = Assert.Single(result.DependencyReviews);
            Assert.Null(review.PrChangeAssessment.ReleaseChangeAnalysis);
            Assert.Equal(0, releaseService.CallCount);
            Assert.Equal(DependencyRisk.Medium, review.PrChangeAssessment.DeterministicRisk);
            Assert.Contains(review.PrChangeAssessment.AggregatedRisk!.RiskFactors, f => f.FactorType == "Downgrade" && f.IsDeterministic);
            Assert.Contains(review.PrChangeAssessment.Limitations, l => l.Contains("downgraded", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task ExecuteAsync_UnchangedAndUnresolvedDependencies_HandledCorrectly()
        {
            var analyzer = new StubPrAnalyzer
            {
                Result = new PullRequestAnalysisResult
                {
                    IsFilePaginationComplete = true,
                    IsAllRelevantContentRetrieved = true,
                    IsCentralConfigurationResolved = true,
                    ChangedProjectFiles = new List<PullRequestProjectFileChange>
                    {
                        new()
                        {
                            FilePath = "App.csproj",
                            HeadContent = "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>",
                            IsContentRetrieved = true
                        }
                    },
                    DependencyChanges = new List<PullRequestDependencyChange>
                    {
                        new()
                        {
                            ProjectFilePath = "App.csproj",
                            PackageId = "UnchangedPkg",
                            ChangeType = DependencyChangeType.Unchanged,
                            BaseVersion = "1.0.0",
                            HeadVersion = "1.0.0",
                            IsVersionResolved = true
                        },
                        new()
                        {
                            ProjectFilePath = "App.csproj",
                            PackageId = "UnresolvedPkg",
                            ChangeType = DependencyChangeType.Unresolved,
                            IsVersionResolved = false,
                            RequiresInvestigation = true,
                            InvestigationReasons = new List<string> { "Uses $(MyVersion) property." }
                        }
                    }
                }
            };

            var pipeline = CreatePipeline(analyzer);
            var result = await pipeline.ExecuteAsync("org", "repo", 5);

            var unchanged = Assert.Single(result.DependencyReviews, r => r.DependencyChange.PackageId == "UnchangedPkg");
            Assert.Equal(DependencyRisk.Low, unchanged.PrChangeAssessment.DeterministicRisk);

            var unresolved = Assert.Single(result.DependencyReviews, r => r.DependencyChange.PackageId == "UnresolvedPkg");
            Assert.False(unresolved.PrChangeAssessment.IsEvidenceComplete);
            Assert.Null(unresolved.UpgradeOpportunity);
            Assert.False(result.IsDependencyAnalysisComplete);
        }

        [Fact]
        public async Task ExecuteAsync_DetectsVulnerabilitiesAgainstPrVersion_AndKeepsPrRiskIndependentOfUpgradeOpportunity()
        {
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "PatchPkg",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "1.0.0",
                    HeadVersion = "1.0.1",
                    IsVersionResolved = true
                },
                headXml: "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            var nugetService = new StubNugetPackageService
            {
                LatestVersion = "3.0.0", // Major upgrade opportunity exists beyond PRVersion 1.0.1
                Vulnerabilities = new List<VulnerabilityFinding>
                {
                    new()
                    {
                        PackageName = "PatchPkg",
                        Severity = "High",
                        AffectedVersionRange = "[1.0.1]",
                        AdvisoryUrl = "https://github.com/advisories/GHSA-1111-2222-3333"
                    }
                }
            };

            var pipeline = CreatePipeline(analyzer, nugetService: nugetService);
            var result = await pipeline.ExecuteAsync("org", "repo", 6);

            var review = Assert.Single(result.DependencyReviews);
            Assert.Equal("1.0.1", nugetService.LastVulnerabilityCheckedVersion);
            Assert.Equal(DependencyRisk.High, review.PrChangeAssessment.DeterministicRisk);

            // Upgrade Opportunity Assessment is separate (1.0.1 -> 3.0.0 is Major)
            Assert.NotNull(review.UpgradeOpportunity);
            Assert.True(review.UpgradeOpportunity!.IsOutdatedFromLatest);
            Assert.Equal("3.0.0", review.UpgradeOpportunity.LatestAvailableVersion);
            Assert.Equal(UpdateType.Major, review.UpgradeOpportunity.OpportunityUpdateType);
            Assert.NotNull(result.UpgradeOpportunityPlan);
        }

        [Fact]
        public async Task ExecuteAsync_AiUnavailable_DoesNotMakeDeterministicAnalysisIncomplete()
        {
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "Newtonsoft.Json",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "13.0.1",
                    HeadVersion = "13.0.4",
                    IsVersionResolved = true
                },
                headXml: "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            var pipeline = CreatePipeline(analyzer, aiAgent: null);
            var result = await pipeline.ExecuteAsync("org", "repo", 7);

            Assert.False(result.IsAIReviewAvailable);
            Assert.True(result.IsDependencyAnalysisComplete);
            Assert.Equal("Completed", result.OverallStatus);
        }

        [Fact]
        public async Task ExecuteAsync_AiClaimsCannotOverrideDeterministicRisk_AndInvalidClaimsPreservedAsUnverified()
        {
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "VulnPkg",
                    ChangeType = DependencyChangeType.Added,
                    HeadVersion = "1.0.0",
                    IsVersionResolved = true
                },
                headXml: "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            var nugetService = new StubNugetPackageService
            {
                LatestVersion = "1.0.0",
                Vulnerabilities = new List<VulnerabilityFinding>
                {
                    new()
                    {
                        PackageName = "VulnPkg",
                        Severity = "Critical",
                        AffectedVersionRange = "[1.0.0]",
                        AdvisoryUrl = "https://github.com/advisories/GHSA-crit-0000-1111"
                    }
                }
            };

            var aiAgent = new StubAiAgent
            {
                ReviewResult = new EvidenceAwareReviewResult
                {
                    AiClaims = new List<ClassifiedClaim>
                    {
                        new()
                        {
                            PackageName = "VulnPkg",
                            Claim = "Unsupported claim",
                            Classification = ClaimClassification.UnknownRequiresInvestigation,
                            ValidationReason = "Rejected: Unsupported.",
                            Evidence = new ReviewEvidence { Verified = false, SourceType = "UnsupportedDocumentationClaim" }
                        }
                    }
                }
            };

            var pipeline = CreatePipeline(analyzer, nugetService: nugetService, aiAgent: aiAgent);
            var result = await pipeline.ExecuteAsync("org", "repo", 8);

            var review = Assert.Single(result.DependencyReviews);
            Assert.True(result.IsAIReviewAvailable);
            Assert.Equal(DependencyRisk.Critical, review.PrChangeAssessment.DeterministicRisk);
            Assert.Equal(DependencyRisk.Critical, review.PrChangeAssessment.AggregatedRisk!.OverallRisk);
            var aiClaim = Assert.Single(review.PrChangeAssessment.AiClaims);
            Assert.False(aiClaim.Evidence.Verified);
        }

        [Fact]
        public async Task ExecuteAsync_TracksMissingNuGetMetadataMissingVulnsIncompleteReleaseAndUnknownCompatibility()
        {
            var analyzer = CreateAnalyzerWithSingleChange(
                new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "MysteryPkg",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "1.0.0",
                    HeadVersion = "2.0.0",
                    IsVersionResolved = true
                },
                headXml: "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            var nugetService = new StubNugetPackageService
            {
                ThrowOnVulnerabilityCheck = true,
                LatestVersion = "N/A",
                SupportedFrameworks = new List<string>() // Missing framework metadata -> Unknown compatibility
            };

            var releaseService = new StubReleaseHistoryService
            {
                History = new PackageReleaseHistory
                {
                    PackageId = "MysteryPkg",
                    IsAvailable = false,
                    UnavailableReason = "Repository URL is missing."
                }
            };

            var pipeline = CreatePipeline(analyzer, nugetService: nugetService, releaseService: releaseService);
            var result = await pipeline.ExecuteAsync("org", "repo", 9);

            Assert.True(result.HasMissingNuGetMetadata);
            Assert.True(result.HasMissingVulnerabilityEvidence);
            Assert.True(result.HasIncompleteReleaseCoverage);
            Assert.True(result.HasUnknownCompatibility);
            Assert.False(result.IsDependencyAnalysisComplete);
            Assert.Equal("Incomplete", result.OverallStatus);
        }

        [Fact]
        public async Task ExecuteAsync_RespectsCancellationToken()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var pipeline = CreatePipeline(new StubPrAnalyzer());

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                pipeline.ExecuteAsync("org", "repo", 10, cts.Token));
        }

        private static StubPrAnalyzer CreateAnalyzerWithSingleChange(
            PullRequestDependencyChange change,
            string headXml = "<Project />")
        {
            return new StubPrAnalyzer
            {
                Result = new PullRequestAnalysisResult
                {
                    IsFilePaginationComplete = true,
                    IsAllRelevantContentRetrieved = true,
                    IsCentralConfigurationResolved = true,
                    ChangedProjectFiles = new List<PullRequestProjectFileChange>
                    {
                        new()
                        {
                            FilePath = change.ProjectFilePath,
                            HeadContent = headXml,
                            IsContentRetrieved = true
                        }
                    },
                    DependencyChanges = new List<PullRequestDependencyChange> { change }
                }
            };
        }

        private static PullRequestReviewPipeline CreatePipeline(
            IGitHubPullRequestAnalyzer analyzer,
            StubNugetPackageService? nugetService = null,
            StubReleaseHistoryService? releaseService = null,
            IAIDependencyReviewAgent? aiAgent = null)
        {
            nugetService ??= new StubNugetPackageService();
            releaseService ??= new StubReleaseHistoryService();

            return new PullRequestReviewPipeline(
                analyzer,
                nugetService,
                new PackageEvidenceCollector(nugetService),
                releaseService,
                new ReleaseChangeAnalyzer(),
                new TargetFrameworkDetector(),
                new CompatibilityAnalysisEngine(),
                new DependencyRiskAnalyzer(),
                new DependencyRiskAggregator(),
                new UpgradePlanningEngine(),
                aiAgent);
        }

        private sealed class StubPrAnalyzer : IGitHubPullRequestAnalyzer
        {
            public PullRequestAnalysisResult Result { get; set; } = new();

            public Task<PullRequestAnalysisResult> AnalyzeAsync(
                string owner, string repository, int pullRequestNumber, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(Result);
            }
        }

        private sealed class StubNugetPackageService : INugetPackageService
        {
            public string? LatestVersion { get; set; } = "4.4.2";
            public List<string> SupportedFrameworks { get; set; } = new() { "net8.0" };
            public List<VulnerabilityFinding> Vulnerabilities { get; set; } = new();
            public bool ThrowOnVulnerabilityCheck { get; set; }
            public string? LastVulnerabilityCheckedVersion { get; private set; }

            public Task<string?> GetLatestVersionAsync(string packageId, CancellationToken ct = default)
                => Task.FromResult(LatestVersion);

            public Task<NugetPackageMetadata?> GetPackageMetadataAsync(string packageId, CancellationToken ct = default)
            {
                return Task.FromResult<NugetPackageMetadata?>(new NugetPackageMetadata(
                    packageId,
                    LatestVersion,
                    "https://example.org",
                    "https://github.com/example/repo",
                    "Release notes",
                    $"https://www.nuget.org/packages/{packageId}/{LatestVersion}",
                    SupportedFrameworks));
            }

            public UpdateType GetUpdateType(string installedVersion, string latestVersion)
                => new NugetPackageService(new System.Net.Http.HttpClient()).GetUpdateType(installedVersion, latestVersion);

            public Task<List<VulnerabilityFinding>> GetVulnerabilitiesAsync(
                string packageName, string installedVersion, CancellationToken ct = default)
            {
                if (ThrowOnVulnerabilityCheck)
                    throw new InvalidOperationException("Simulated vulnerability feed failure.");

                LastVulnerabilityCheckedVersion = installedVersion;
                return Task.FromResult(Vulnerabilities);
            }
        }

        private sealed class StubReleaseHistoryService : IReleaseHistoryService
        {
            public int CallCount { get; private set; }
            public PackageReleaseHistory History { get; set; } = new()
            {
                IsAvailable = true,
                IsPaginationExhausted = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v13.0.4",
                        Title = "13.0.4",
                        Description = "* Fix - Patch fix.",
                        SourceUrl = "https://github.com/example/repo/releases/tag/v13.0.4"
                    }
                }
            };

            public Task<PackageReleaseHistory> GetReleaseHistoryAsync(
                string packageId, string? repositoryUrl, string installedVersion, string latestVersion, CancellationToken ct = default)
            {
                CallCount++;
                History.PackageId = packageId;
                return Task.FromResult(History);
            }
        }

        private sealed class StubAiAgent : IAIDependencyReviewAgent
        {
            public EvidenceAwareReviewResult ReviewResult { get; set; } = new();

            public Task<string> AnalyzeReviewResultAsync(DependencyReviewResult reviewResult, CancellationToken ct = default)
                => Task.FromResult(string.Empty);

            public Task<EvidenceAwareReviewResult> AnalyzeReviewWithEvidenceAsync(DependencyReviewResult reviewResult, CancellationToken ct = default)
                => Task.FromResult(ReviewResult);

            public Task<string> AnalyzeDependenciesAsync(string prompt, CancellationToken ct = default)
                => Task.FromResult(string.Empty);
        }
    }
}
