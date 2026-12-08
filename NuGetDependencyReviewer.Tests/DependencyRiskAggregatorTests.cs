using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using System.Collections.Generic;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class DependencyRiskAggregatorTests
    {
        private readonly DependencyRiskAggregator _aggregator = new();

        [Fact]
        public void Aggregate_CriticalVulnerability_ProducesCriticalOverallRisk()
        {
            var review = CreateBaseReview("Vuln.Pkg", "1.0.0", "1.0.1", UpdateType.Patch, DependencyRisk.Critical);
            review.Vulnerabilities.Add(new VulnerabilityFinding
            {
                PackageName = "Vuln.Pkg",
                Severity = "Critical",
                AffectedVersionRange = "[1.0.0]",
                AdvisoryUrl = "https://github.com/advisories/GHSA-1111-2222-3333"
            });

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Equal(DependencyRisk.Critical, result.OverallRisk);
            Assert.Contains(result.RiskFactors, f => f.FactorType == "Vulnerability" && f.Severity == DependencyRisk.Critical);
        }

        [Fact]
        public void Aggregate_HighVulnerability_CannotBeDowngradedByCompatibleFramework()
        {
            var review = CreateBaseReview("HighVuln.Pkg", "1.0.0", "1.1.0", UpdateType.Minor, DependencyRisk.High);
            review.Vulnerabilities.Add(new VulnerabilityFinding
            {
                PackageName = "HighVuln.Pkg",
                Severity = "High",
                AffectedVersionRange = "[1.0.0]",
                AdvisoryUrl = "https://github.com/advisories/GHSA-4444-5555-6666"
            });

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Equal(DependencyRisk.High, result.OverallRisk);
            Assert.Contains(result.RiskFactors, f => f.FactorType == "FrameworkCompatibility" && f.Severity == DependencyRisk.Low);
            Assert.Contains(result.RiskFactors, f => f.FactorType == "Vulnerability" && f.Severity == DependencyRisk.High);
        }

        [Fact]
        public void Aggregate_IncompatibleFramework_ProducesCriticalRiskAndDeferUpgrade()
        {
            var review = CreateBaseReview("Legacy.Pkg", "1.0.0", "2.0.0", UpdateType.Patch, DependencyRisk.Low,
                CompatibilityStatus.Incompatible);

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Equal(DependencyRisk.Critical, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.DeferUpgrade, result.Recommendation);
        }

        [Fact]
        public void Aggregate_MajorUpdateWithoutHigherRiskFindings_ProducesMediumRisk()
        {
            var review = CreateBaseReview("Major.Pkg", "1.0.0", "2.0.0", UpdateType.Major, DependencyRisk.Medium);

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Equal(DependencyRisk.Medium, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.UpgradeWithMigrationPlan, result.Recommendation);
        }

        [Fact]
        public void Aggregate_DocumentedBreakingChanges_ElevateRiskAndRecommendMigrationPlan()
        {
            var review = CreateBaseReview("Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);
            review.CompatibilityAnalysis.Findings.Add(new CompatibilityFinding
            {
                PackageId = "Serilog",
                InstalledVersion = "2.12.0",
                TargetVersion = "4.4.2",
                TargetFramework = "net10.0",
                CompatibilityStatus = CompatibilityStatus.PotentiallyIncompatible,
                FindingType = "DocumentedBreakingChange",
                Description = "[v4.0.0] Breaking change: Dropped legacy .NET Framework 4.5 target.",
                EvidenceSource = "https://github.com/serilog/serilog/releases/tag/v4.0.0",
                Confidence = "High"
            });

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Equal(DependencyRisk.High, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.UpgradeWithMigrationPlan, result.Recommendation);
        }

        [Fact]
        public void Aggregate_FrameworkCompatibility_DoesNotEraseBreakingChangeFindings()
        {
            var review = CreateBaseReview("Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);
            review.ChangeAnalyses[0].Changes.Add(new DocumentedChange
            {
                ReleaseTag = "v4.0.0",
                Description = "Breaking change: Removed legacy sink overload.",
                Category = ChangeCategory.BreakingChange,
                SourceUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0"
            });

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Contains(result.RiskFactors, f => f.FactorType == "FrameworkCompatibility");
            Assert.Contains(result.RiskFactors, f => f.FactorType == "DocumentedBreakingChange");
            Assert.Equal(DependencyRisk.High, result.OverallRisk);
        }

        [Fact]
        public void Aggregate_MissingAnalysisResults_ProducesIncompleteAssessment()
        {
            var review = new DependencyReviewResult
            {
                Dependencies = new List<NugetDependency>
                {
                    new()
                    {
                        PackageName = "Incomplete.Pkg",
                        InstalledVersion = "1.0.0",
                        LatestVersion = "1.1.0",
                        UpdateType = UpdateType.Minor,
                        Risk = DependencyRisk.Low
                    }
                }
            };

            var result = Assert.Single(_aggregator.Aggregate(review, aiReviewResult: null));

            Assert.False(result.IsAssessmentComplete);
            Assert.False(result.IsAIReviewAvailable);
            Assert.Contains(result.MissingAnalysisAreas, m => m.Contains("Compatibility analysis"));
            Assert.Contains(result.MissingAnalysisAreas, m => m.Contains("release analysis"));
            Assert.Equal(UpgradeRecommendation.UpgradeAfterInvestigation, result.Recommendation);
        }

        [Fact]
        public void Aggregate_AiInference_CannotOverrideDeterministicFindings()
        {
            var review = CreateBaseReview("Strict.Pkg", "1.0.0", "2.0.0", UpdateType.Patch, DependencyRisk.Low,
                CompatibilityStatus.Incompatible);

            var aiReview = new EvidenceAwareReviewResult
            {
                AiClaims = new List<ClassifiedClaim>
                {
                    new()
                    {
                        PackageName = "Strict.Pkg",
                        Claim = "Upgrade looks completely safe and low risk.",
                        Classification = ClaimClassification.AIInference,
                        Evidence = new ReviewEvidence
                        {
                            Claim = "Upgrade looks completely safe and low risk.",
                            SourceType = "AIInference",
                            Verified = false
                        }
                    }
                }
            };

            var result = Assert.Single(_aggregator.Aggregate(review, aiReview));

            Assert.Equal(DependencyRisk.Critical, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.DeferUpgrade, result.Recommendation);
            Assert.Contains(result.RiskFactors, f => !f.IsDeterministic && f.FactorType == "AIInference");
        }

        [Fact]
        public void Aggregate_PreservesMultipleRiskFactors()
        {
            var review = CreateBaseReview("Multi.Pkg", "1.0.0", "2.0.0", UpdateType.Major, DependencyRisk.High);
            review.Vulnerabilities.Add(new VulnerabilityFinding
            {
                PackageName = "Multi.Pkg",
                Severity = "High",
                AffectedVersionRange = "[1.0.0]",
                AdvisoryUrl = "https://github.com/advisories/GHSA-aaaa-bbbb-cccc"
            });
            review.ChangeAnalyses[0].Changes.Add(new DocumentedChange
            {
                ReleaseTag = "v2.0.0",
                Description = "Breaking change: Renamed primary API.",
                Category = ChangeCategory.BreakingChange,
                SourceUrl = "https://github.com/example/multi/releases/tag/v2.0.0"
            });

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Contains(result.RiskFactors, f => f.FactorType == "UpdateType");
            Assert.Contains(result.RiskFactors, f => f.FactorType == "Vulnerability");
            Assert.Contains(result.RiskFactors, f => f.FactorType == "FrameworkCompatibility");
            Assert.Contains(result.RiskFactors, f => f.FactorType == "DocumentedBreakingChange");
            Assert.True(result.RiskFactors.Count >= 4);
        }

        [Fact]
        public void Aggregate_RecommendationFollowsDeterministicPolicy_ForCleanPatchUpdate()
        {
            var review = CreateBaseReview("Newtonsoft.Json", "13.0.1", "13.0.4", UpdateType.Patch, DependencyRisk.Low);

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.True(result.IsAssessmentComplete);
            Assert.Equal(DependencyRisk.Low, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.UpgradeImmediately, result.Recommendation);
        }

        [Fact]
        public void Aggregate_UpToDatePackage_ProducesNoUpgradeRequired()
        {
            var review = CreateBaseReview("Current.Pkg", "1.0.0", "1.0.0", UpdateType.UpToDate, DependencyRisk.Low);

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.True(result.IsAssessmentComplete);
            Assert.Equal(DependencyRisk.Low, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.NoUpgradeRequired, result.Recommendation);
        }

        [Fact]
        public void Aggregate_CompleteDeterministicAssessmentWithoutAI_IsCompleteAndRecommendsUpgrade()
        {
            var review = CreateBaseReview("Newtonsoft.Json", "13.0.1", "13.0.4", UpdateType.Patch, DependencyRisk.Low);

            var result = Assert.Single(_aggregator.Aggregate(review, aiReviewResult: null));

            Assert.True(result.IsAssessmentComplete);
            Assert.False(result.IsAIReviewAvailable);
            Assert.Empty(result.MissingAnalysisAreas);
            Assert.Equal(UpgradeRecommendation.UpgradeImmediately, result.Recommendation);
        }

        [Fact]
        public void Aggregate_AiUnavailableWithCompleteDeterministicEvidence_RemainsComplete()
        {
            var review = CreateBaseReview("Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);

            var result = Assert.Single(_aggregator.Aggregate(review, aiReviewResult: null));

            Assert.True(result.IsAssessmentComplete);
            Assert.False(result.IsAIReviewAvailable);
            Assert.Empty(result.MissingAnalysisAreas);
            Assert.Equal(DependencyRisk.Medium, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.UpgradeWithMigrationPlan, result.Recommendation);
        }

        [Fact]
        public void Aggregate_AiAvailableWithIncompleteDeterministicEvidence_RemainsIncomplete()
        {
            var review = CreateBaseReview("Partial.Pkg", "1.0.0", "2.0.0", UpdateType.Major, DependencyRisk.Medium);
            review.ChangeAnalyses[0].Coverage.IsCoverageComplete = false;
            review.ChangeAnalyses[0].Coverage.CoverageStatus = "Partial";
            review.ChangeAnalyses[0].Coverage.MissingVersionInformation.Add("Target version 2.0.0 missing.");

            var aiReview = new EvidenceAwareReviewResult
            {
                AiClaims = new List<ClassifiedClaim>
                {
                    new()
                    {
                        PackageName = "Partial.Pkg",
                        Claim = "Upgrade looks straightforward.",
                        Classification = ClaimClassification.AIInference,
                        ValidationReason = "AI-inferred.",
                        Evidence = new ReviewEvidence { SourceType = "AIInference", Verified = false }
                    }
                }
            };

            var result = Assert.Single(_aggregator.Aggregate(review, aiReview));

            Assert.True(result.IsAIReviewAvailable);
            Assert.False(result.IsAssessmentComplete);
            Assert.Equal(UpgradeRecommendation.UpgradeAfterInvestigation, result.Recommendation);
        }

        [Fact]
        public void Aggregate_BreakingChangesWithIncompleteReleaseCoverage_RecommendsUpgradeAfterInvestigation()
        {
            var review = CreateBaseReview("Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);
            review.ChangeAnalyses[0].Coverage.IsCoverageComplete = false;
            review.ChangeAnalyses[0].Coverage.CoverageStatus = "Partial";
            review.ChangeAnalyses[0].Coverage.MissingVersionInformation.Add("No releases retrieved for major version 3.x.");
            review.ChangeAnalyses[0].Changes.Add(new DocumentedChange
            {
                ReleaseTag = "v4.0.0",
                Description = "Breaking change: Dropped .NET Framework 4.5.",
                Category = ChangeCategory.BreakingChange,
                SourceUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0"
            });

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Equal(DependencyRisk.High, result.OverallRisk);
            Assert.False(result.IsAssessmentComplete);
            Assert.Equal(UpgradeRecommendation.UpgradeAfterInvestigation, result.Recommendation);
        }

        [Fact]
        public void Aggregate_IncompatibleFrameworkCombinedWithOtherFindings_AlwaysDefersUpgrade()
        {
            var review = CreateBaseReview("Legacy.Pkg", "1.0.0", "2.0.0", UpdateType.Major, DependencyRisk.Medium,
                CompatibilityStatus.Incompatible);
            review.ChangeAnalyses[0].Coverage.IsCoverageComplete = false;
            review.ChangeAnalyses[0].Coverage.CoverageStatus = "Partial";
            review.ChangeAnalyses[0].Changes.Add(new DocumentedChange
            {
                ReleaseTag = "v2.0.0",
                Description = "Breaking change: Removed net8.0 support.",
                Category = ChangeCategory.BreakingChange,
                SourceUrl = "https://github.com/example/legacy/releases/tag/v2.0.0"
            });

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            Assert.Equal(DependencyRisk.Critical, result.OverallRisk);
            Assert.Equal(UpgradeRecommendation.DeferUpgrade, result.Recommendation);
        }

        [Fact]
        public void Aggregate_MissingFrameworkMetadata_IsMarkedUnverifiedAndIncomplete()
        {
            var review = CreateBaseReview("UnknownMeta.Pkg", "1.0.0", "1.1.0", UpdateType.Minor, DependencyRisk.Low,
                CompatibilityStatus.Unknown);

            var result = Assert.Single(_aggregator.Aggregate(review, CreateCleanAiReview()));

            var compatFactor = Assert.Single(result.RiskFactors, f => f.FactorType == "FrameworkCompatibility");
            Assert.Equal("Unverified", compatFactor.ValidationStatus);
            Assert.False(result.IsAssessmentComplete);
            Assert.Equal(UpgradeRecommendation.UpgradeAfterInvestigation, result.Recommendation);
        }

        [Fact]
        public void Aggregate_AiInference_CannotChangeRecommendation()
        {
            var review = CreateBaseReview("Patch.Pkg", "1.0.0", "1.0.1", UpdateType.Patch, DependencyRisk.Low);
            var aiReview = new EvidenceAwareReviewResult
            {
                AiClaims = new List<ClassifiedClaim>
                {
                    new()
                    {
                        PackageName = "Patch.Pkg",
                        Claim = "Potential major breaking compatibility risk requiring deferral.",
                        Classification = ClaimClassification.AIInference,
                        ValidationReason = "AI-inferred.",
                        Evidence = new ReviewEvidence { SourceType = "AIInference", Verified = false }
                    }
                }
            };

            var withoutAi = Assert.Single(_aggregator.Aggregate(review, aiReviewResult: null));
            var withAi = Assert.Single(_aggregator.Aggregate(review, aiReview));

            Assert.Equal(withoutAi.OverallRisk, withAi.OverallRisk);
            Assert.Equal(withoutAi.Recommendation, withAi.Recommendation);
            Assert.Equal(UpgradeRecommendation.UpgradeImmediately, withAi.Recommendation);
        }

        private static DependencyReviewResult CreateBaseReview(
            string packageId,
            string installedVersion,
            string targetVersion,
            UpdateType updateType,
            DependencyRisk risk,
            CompatibilityStatus compatStatus = CompatibilityStatus.Compatible)
        {
            return new DependencyReviewResult
            {
                Dependencies = new List<NugetDependency>
                {
                    new()
                    {
                        PackageName = packageId,
                        InstalledVersion = installedVersion,
                        LatestVersion = targetVersion,
                        UpdateType = updateType,
                        Risk = risk,
                        NuGetPackageUrl = $"https://www.nuget.org/packages/{packageId}/{targetVersion}"
                    }
                },
                ChangeAnalyses = new List<PackageChangeAnalysis>
                {
                    new()
                    {
                        PackageId = packageId,
                        InstalledVersion = installedVersion,
                        TargetVersion = targetVersion,
                        EvidenceStatus = updateType == UpdateType.UpToDate ? "UpToDate" : "Available",
                        Coverage = new ReleaseCoverageResult
                        {
                            InstalledVersion = installedVersion,
                            TargetVersion = targetVersion,
                            IsCoverageComplete = true,
                            CoverageStatus = updateType == UpdateType.UpToDate ? "UpToDate" : "Complete"
                        }
                    }
                },
                CompatibilityAnalysis = new CompatibilityAnalysisResult
                {
                    TargetFrameworks = new List<string> { "net10.0" },
                    Findings = new List<CompatibilityFinding>
                    {
                        new()
                        {
                            PackageId = packageId,
                            InstalledVersion = installedVersion,
                            TargetVersion = targetVersion,
                            TargetFramework = "net10.0",
                            CompatibilityStatus = compatStatus,
                            FindingType = "FrameworkCompatibility",
                            Description = $"{packageId} {targetVersion} framework check: {compatStatus}",
                            EvidenceSource = $"https://www.nuget.org/packages/{packageId}/{targetVersion}",
                            Confidence = "High"
                        }
                    }
                }
            };
        }

        private static EvidenceAwareReviewResult CreateCleanAiReview() => new();
    }
}
