using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class PullRequestReportPrinterTests
    {
        [Fact]
        public void PrintReport_DisplaysAllDependencyChangeStatusesAndSections()
        {
            var result = CreateSampleResult(isComplete: true);
            result.DependencyChanges.AddRange(new[]
            {
                new PullRequestDependencyChange { ProjectFilePath = "App.csproj", PackageId = "AddedPkg", ChangeType = DependencyChangeType.Added, HeadVersion = "1.0.0", IsVersionResolved = true },
                new PullRequestDependencyChange { ProjectFilePath = "App.csproj", PackageId = "RemovedPkg", ChangeType = DependencyChangeType.Removed, BaseVersion = "1.0.0", IsVersionResolved = true },
                new PullRequestDependencyChange { ProjectFilePath = "App.csproj", PackageId = "UpgradedPkg", ChangeType = DependencyChangeType.Upgraded, BaseVersion = "2.0.0", HeadVersion = "3.0.0", IsVersionResolved = true },
                new PullRequestDependencyChange { ProjectFilePath = "App.csproj", PackageId = "DowngradedPkg", ChangeType = DependencyChangeType.Downgraded, BaseVersion = "2.0.0", HeadVersion = "1.5.0", IsVersionResolved = true },
                new PullRequestDependencyChange { ProjectFilePath = "App.csproj", PackageId = "UnchangedPkg", ChangeType = DependencyChangeType.Unchanged, BaseVersion = "1.0.0", HeadVersion = "1.0.0", IsVersionResolved = true },
                new PullRequestDependencyChange { ProjectFilePath = "App.csproj", PackageId = "UnresolvedPkg", ChangeType = DependencyChangeType.Unresolved, IsVersionResolved = false, RequiresInvestigation = true }
            });

            var output = RenderReport(result);

            Assert.Contains("GITHUB PULL REQUEST DEPENDENCY REVIEW REPORT (READ-ONLY)", output);
            Assert.Contains("PR Number:     #42", output);
            Assert.Contains("Added (1):", output);
            Assert.Contains("Removed (1):", output);
            Assert.Contains("Upgraded (1):", output);
            Assert.Contains("Downgraded (1):", output);
            Assert.Contains("Unchanged (1):", output);
            Assert.Contains("Unresolved (1):", output);
        }

        [Fact]
        public void PrintReport_SurfacesMetadataVersionMismatchAndMissingEvidenceWarnings()
        {
            var result = CreateSampleResult(isComplete: false);
            result.HasMissingNuGetMetadata = true;
            result.HasMissingVulnerabilityEvidence = true;
            result.HasIncompleteReleaseCoverage = true;
            result.HasUnknownCompatibility = true;
            result.Limitations.Add("Missing vulnerability feed.");

            result.DependencyReviews.Add(new PullRequestDependencyReview
            {
                DependencyChange = new PullRequestDependencyChange
                {
                    ProjectFilePath = "App.csproj",
                    PackageId = "Serilog",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "2.12.0",
                    HeadVersion = "4.0.0",
                    IsVersionResolved = true
                },
                PrChangeAssessment = new PullRequestChangeAssessment
                {
                    PackageId = "Serilog",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "2.12.0",
                    PrVersion = "4.0.0",
                    DeterministicRisk = DependencyRisk.Medium,
                    IsEvidenceComplete = false,
                    Evidence = new PackageEvidence
                    {
                        PackageId = "Serilog",
                        InstalledVersion = "4.0.0",
                        LatestVersion = "4.4.2" // Different from PRVersion 4.0.0
                    },
                    CompatibilityFindings = new List<CompatibilityFinding>
                    {
                        new()
                        {
                            PackageId = "Serilog",
                            TargetFramework = "net10.0",
                            CompatibilityStatus = CompatibilityStatus.Compatible,
                            FindingType = "FrameworkCompatibility",
                            Description = "Serilog 4.0.0 supports net10.0"
                        }
                    }
                }
            });

            var output = RenderReport(result);

            Assert.Contains("[UNVERIFIED - METADATA VERSION MISMATCH]", output);
            Assert.Contains("Framework metadata was retrieved for package version 4.4.2, not PR version 4.0.0", output);
            Assert.Contains("Missing NuGet Metadata:         True", output);
            Assert.Contains("Missing Vulnerability Evidence: True", output);
            Assert.Contains("Incomplete Release Coverage:    True", output);
            Assert.Contains("Unknown Compatibility:          True", output);
            Assert.Contains("! Missing vulnerability feed.", output);
        }

        [Fact]
        public void PrintReport_SeparatesVerifiedAiClaimsFromUnverifiedAndHandlesAiUnavailable()
        {
            var unavailableResult = CreateSampleResult(isComplete: true);
            unavailableResult.IsAIReviewAvailable = false;
            var unavailableOutput = RenderReport(unavailableResult);
            Assert.Contains("AI Review Available: False", unavailableOutput);

            var withAiResult = CreateSampleResult(isComplete: true);
            withAiResult.IsAIReviewAvailable = true;
            withAiResult.AIReviewResult = new EvidenceAwareReviewResult
            {
                AiClaims = new List<ClassifiedClaim>
                {
                    new()
                    {
                        PackageName = "Serilog",
                        Claim = "Dropped .NET Framework 4.5 support.",
                        Classification = ClaimClassification.BreakingChange,
                        ValidationReason = "Verified against GitHubRelease v4.0.0.",
                        Evidence = new ReviewEvidence
                        {
                            Verified = true,
                            SourceUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0"
                        }
                    },
                    new()
                    {
                        PackageName = "Serilog",
                        Claim = "Unsupported claim.",
                        Classification = ClaimClassification.UnknownRequiresInvestigation,
                        ValidationReason = "Rejected: Unsupported.",
                        Evidence = new ReviewEvidence { Verified = false }
                    }
                }
            };

            var withAiOutput = RenderReport(withAiResult);
            Assert.Contains("Verified Documentation Claims (1):", withAiOutput);
            Assert.Contains("[VERIFIED] [BreakingChange]", withAiOutput);
            Assert.Contains("AI Inferences & Unverified Claims (1):", withAiOutput);
            Assert.Contains("[UNVERIFIED] [UnknownRequiresInvestigation]", withAiOutput);
        }

        [Fact]
        public void PrintReport_DisplaysIndependentUpgradeOpportunityAndPlan()
        {
            var result = CreateSampleResult(isComplete: true);
            result.DependencyReviews.Add(new PullRequestDependencyReview
            {
                DependencyChange = new PullRequestDependencyChange
                {
                    PackageId = "PatchPkg",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "1.0.0",
                    HeadVersion = "1.0.1"
                },
                PrChangeAssessment = new PullRequestChangeAssessment
                {
                    PackageId = "PatchPkg",
                    ChangeType = DependencyChangeType.Upgraded,
                    BaseVersion = "1.0.0",
                    PrVersion = "1.0.1",
                    DeterministicRisk = DependencyRisk.Low,
                    IsEvidenceComplete = true
                },
                UpgradeOpportunity = new UpgradeOpportunityAssessment
                {
                    PackageId = "PatchPkg",
                    PrVersion = "1.0.1",
                    LatestAvailableVersion = "2.0.0",
                    IsOutdatedFromLatest = true,
                    OpportunityUpdateType = UpdateType.Major,
                    AggregatedRisk = new AggregatedDependencyRisk
                    {
                        OverallRisk = DependencyRisk.Medium,
                        Recommendation = UpgradeRecommendation.UpgradeWithMigrationPlan
                    }
                }
            });
            result.UpgradeOpportunityPlan = new UpgradePlan
            {
                IsExecutable = true,
                ValidationResult = new UpgradePlanValidationResult { Status = PlanValidationStatus.ValidWithWarnings },
                Steps = new List<PackageUpgradeStep>
                {
                    new()
                    {
                        StepNumber = 1,
                        PackageId = "PatchPkg",
                        InstalledVersion = "1.0.1",
                        TargetVersion = "2.0.0",
                        Priority = UpgradePriority.RequiresMigration,
                        Recommendation = UpgradeRecommendation.UpgradeWithMigrationPlan
                    }
                }
            };

            var output = RenderReport(result);

            Assert.Contains("INDEPENDENT UPGRADE OPPORTUNITY (PRVersion -> LatestAvailableVersion)", output);
            Assert.Contains("PatchPkg: 1.0.1 -> 2.0.0 | UpdateType: Major | Risk: Medium | Recommendation: UpgradeWithMigrationPlan", output);
            Assert.Contains("Advisory Upgrade Plan Validation: ValidWithWarnings (Executable: True)", output);
            Assert.Contains("Step 1: PatchPkg (1.0.1 -> 2.0.0)", output);
        }

        [Fact]
        public void PrintReport_RedactsGitHubTokenInOutput()
        {
            const string secret = "ghp_secret_token_999";
            var options = new GitHubPullRequestOptions { PersonalAccessToken = secret };
            var result = CreateSampleResult(isComplete: false);
            result.Limitations.Add($"Error accessing repo with token {secret}");

            var writer = new StringWriter();
            var printer = new PullRequestReportPrinter(options);
            printer.PrintReport(result, "org/repo", writer);

            var output = writer.ToString();
            Assert.DoesNotContain(secret, output);
            Assert.Contains("[REDACTED]", output);
        }

        [Fact]
        public async Task CliRunner_RoutesAnalyzePrCommand_AndPreservesLocalWorkflowWhenAbsent()
        {
            Assert.False(PullRequestCliRunner.IsAnalyzePrCommand(Array.Empty<string>()));
            Assert.True(PullRequestCliRunner.IsAnalyzePrCommand(new[] { "--analyze-pr", "--owner", "org", "--repo", "repo", "--pr", "5" }));

            var options = new GitHubPullRequestOptions();
            var pipeline = new StubPipeline { Result = CreateSampleResult(isComplete: true) };
            var printer = new PullRequestReportPrinter(options);
            var outWriter = new StringWriter();
            var errWriter = new StringWriter();

            var exitCode = await PullRequestCliRunner.RunAsync(
                new[] { "--analyze-pr", "--owner", "org", "--repo", "repo", "--pr", "42" },
                options,
                pipeline,
                printer,
                outWriter,
                errWriter);

            Assert.Equal(0, exitCode);
            Assert.Equal("org", pipeline.LastOwner);
            Assert.Equal("repo", pipeline.LastRepo);
            Assert.Equal(42, pipeline.LastPr);
            Assert.Contains("GITHUB PULL REQUEST DEPENDENCY REVIEW REPORT", outWriter.ToString());
        }

        [Fact]
        public async Task CliRunner_ReturnsErrorForInvalidConfig_AndRedactsTokenOnFailure()
        {
            const string secret = "ghp_cli_secret_123";
            var invalidOptions = new GitHubPullRequestOptions { Owner = "org" }; // Missing Repo & PR
            var errWriter = new StringWriter();

            var invalidExit = await PullRequestCliRunner.RunAsync(
                new[] { "--analyze-pr" },
                invalidOptions,
                new StubPipeline(),
                new PullRequestReportPrinter(invalidOptions),
                new StringWriter(),
                errWriter);

            Assert.Equal(1, invalidExit);
            Assert.Contains("Invalid PR configuration", errWriter.ToString());

            var failingOptions = new GitHubPullRequestOptions
            {
                Owner = "org",
                Repository = "repo",
                PullRequestNumber = 1,
                PersonalAccessToken = secret
            };
            var failingPipeline = new StubPipeline
            {
                ExceptionToThrow = new GitHubPermissionException($"Forbidden for {secret}")
            };
            var failErr = new StringWriter();

            var failExit = await PullRequestCliRunner.RunAsync(
                new[] { "--analyze-pr" },
                failingOptions,
                failingPipeline,
                new PullRequestReportPrinter(failingOptions),
                new StringWriter(),
                failErr);

            Assert.Equal(1, failExit);
            Assert.DoesNotContain(secret, failErr.ToString());
            Assert.Contains("[REDACTED]", failErr.ToString());
        }

        [Fact]
        public async Task CliRunner_HandlesCancellationGracefully()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var options = new GitHubPullRequestOptions { Owner = "org", Repository = "repo", PullRequestNumber = 1 };
            var errWriter = new StringWriter();

            var exitCode = await PullRequestCliRunner.RunAsync(
                new[] { "--analyze-pr" },
                options,
                new StubPipeline(),
                new PullRequestReportPrinter(options),
                new StringWriter(),
                errWriter,
                cts.Token);

            Assert.Equal(2, exitCode);
            Assert.Contains("cancelled", errWriter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        private static string RenderReport(PullRequestAnalysisResult result)
        {
            var writer = new StringWriter();
            var printer = new PullRequestReportPrinter(new GitHubPullRequestOptions { Owner = "org", Repository = "repo" });
            printer.PrintReport(result, "org/repo", writer);
            return writer.ToString();
        }

        private static PullRequestAnalysisResult CreateSampleResult(bool isComplete)
        {
            return new PullRequestAnalysisResult
            {
                PullRequest = new GitHubPullRequest
                {
                    Number = 42,
                    Title = "Update dependencies",
                    SourceBranch = "deps/update",
                    TargetBranch = "main",
                    BaseCommitSha = "base123",
                    HeadCommitSha = "head456"
                },
                IsFilePaginationComplete = true,
                IsAllRelevantContentRetrieved = true,
                IsCentralConfigurationResolved = true,
                IsDependencyAnalysisComplete = isComplete,
                OverallStatus = isComplete ? "Completed" : "Incomplete"
            };
        }

        private sealed class StubPipeline : IPullRequestReviewPipeline
        {
            public PullRequestAnalysisResult Result { get; set; } = new();
            public Exception? ExceptionToThrow { get; set; }
            public string? LastOwner { get; private set; }
            public string? LastRepo { get; private set; }
            public int LastPr { get; private set; }

            public Task<PullRequestAnalysisResult> ExecuteAsync(
                string owner, string repository, int pullRequestNumber, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LastOwner = owner;
                LastRepo = repository;
                LastPr = pullRequestNumber;
                if (ExceptionToThrow != null) throw ExceptionToThrow;
                return Task.FromResult(Result);
            }
        }
    }
}
