using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.IServices;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class UpgradePlanningEngineTests
    {
        private readonly DependencyRiskAggregator _aggregator = new();
        private readonly UpgradePlanningEngine _engine = new();

        [Fact]
        public void CreatePlan_EmptyDependencyReview_ProducesEmptyValidPlan()
        {
            var review = new DependencyReviewResult();
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Empty(plan.Steps);
            Assert.Empty(plan.BlockedPackages);
            Assert.Equal(PlanValidationStatus.Valid, plan.ValidationResult.Status);
            Assert.True(plan.IsExecutable);
        }

        [Fact]
        public void CreatePlan_UpToDatePackages_ProduceNoUpgradeSteps()
        {
            var review = CreateReviewWithPackage("Current.Pkg", "1.0.0", "1.0.0", UpdateType.UpToDate, DependencyRisk.Low);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Empty(plan.Steps);
            Assert.Equal(PlanValidationStatus.Valid, plan.ValidationResult.Status);
            Assert.True(plan.IsExecutable);
        }

        [Fact]
        public void CreatePlan_SafePatchUpgrades_ReceiveNormalPriorityAndSafePatchGrouping()
        {
            var review = CreateReviewWithPackage("Newtonsoft.Json", "13.0.1", "13.0.4", UpdateType.Patch, DependencyRisk.Low);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            var step = Assert.Single(plan.Steps);
            Assert.Equal(UpgradePriority.Normal, step.Priority);
            Assert.Equal("SafePatchGroup", step.GroupKey);
            Assert.Equal(UpgradeRecommendation.UpgradeImmediately, step.Recommendation);
        }

        [Fact]
        public void CreatePlan_CriticalVulnerability_ReceivesHighestPriority()
        {
            var review = CreateReviewWithPackage("Safe.Pkg", "1.0.0", "1.0.1", UpdateType.Patch, DependencyRisk.Low);
            AddPackageToReview(review, "CritVuln.Pkg", "1.0.0", "1.0.2", UpdateType.Patch, DependencyRisk.Critical);
            review.Vulnerabilities.Add(new VulnerabilityFinding
            {
                PackageName = "CritVuln.Pkg",
                Severity = "Critical",
                AffectedVersionRange = "[1.0.0]",
                AdvisoryUrl = "https://github.com/advisories/GHSA-1111-2222-3333"
            });
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Equal(2, plan.Steps.Count);
            Assert.Equal("CritVuln.Pkg", plan.Steps[0].PackageId);
            Assert.Equal(UpgradePriority.Critical, plan.Steps[0].Priority);
            Assert.Equal("Safe.Pkg", plan.Steps[1].PackageId);
        }

        [Fact]
        public void CreatePlan_IncompatibleFrameworkPackages_AreBlockedAndExcludedFromSteps()
        {
            var review = CreateReviewWithPackage("Legacy.Pkg", "1.0.0", "2.0.0", UpdateType.Major, DependencyRisk.Low,
                CompatibilityStatus.Incompatible);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Empty(plan.Steps);
            var blocked = Assert.Single(plan.BlockedPackages);
            Assert.Equal("Legacy.Pkg", blocked.PackageId);
            Assert.True(blocked.IsBlocked);
            Assert.Equal(UpgradePriority.Blocked, blocked.Priority);
            Assert.Equal(PlanValidationStatus.Blocked, plan.ValidationResult.Status);
            Assert.False(plan.IsExecutable);
        }

        [Fact]
        public void CreatePlan_IncompleteEvidence_RequiresInvestigationAndBlocksExecution()
        {
            var review = CreateReviewWithPackage("Partial.Pkg", "1.0.0", "2.0.0", UpdateType.Major, DependencyRisk.Medium);
            review.ChangeAnalyses[0].Coverage.IsCoverageComplete = false;
            review.ChangeAnalyses[0].Coverage.CoverageStatus = "Partial";
            review.ChangeAnalyses[0].Coverage.MissingVersionInformation.Add("Missing 2.0.0 release notes.");
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            var step = Assert.Single(plan.Steps);
            Assert.Equal(UpgradePriority.RequiresInvestigation, step.Priority);
            Assert.Equal(PlanValidationStatus.RequiresInvestigation, plan.ValidationResult.Status);
            Assert.False(plan.IsExecutable);
        }

        [Fact]
        public void CreatePlan_MajorUpgrades_RequireMigrationPlanningAndStayIsolated()
        {
            var review = CreateReviewWithPackage("Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            var step = Assert.Single(plan.Steps);
            Assert.Equal(UpgradePriority.RequiresMigration, step.Priority);
            Assert.Null(step.GroupKey);
            Assert.Equal(PlanValidationStatus.ValidWithWarnings, plan.ValidationResult.Status);
            Assert.True(plan.IsExecutable);
        }

        [Fact]
        public void CreatePlan_DocumentedBreakingChanges_GenerateEvidenceBackedMigrationActions()
        {
            var releaseUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0";
            var review = CreateReviewWithPackage("Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);
            review.ChangeAnalyses[0].Changes.Add(new DocumentedChange
            {
                ReleaseTag = "v4.0.0",
                Description = "Breaking change: Dropped .NET Framework 4.5 support.",
                Category = ChangeCategory.BreakingChange,
                SourceUrl = releaseUrl
            });
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            var step = Assert.Single(plan.Steps);
            var breakingAction = Assert.Single(step.MigrationActions, a => a.Title.Contains("breaking change"));
            Assert.Equal(releaseUrl, breakingAction.SourceUrl);
            Assert.False(breakingAction.IsAIGenerated);
            Assert.True(breakingAction.IsRequired);
        }

        [Fact]
        public void CreatePlan_ConfirmedDependencyRelationships_PlacePrerequisiteBeforeDependent()
        {
            var review = CreateReviewWithPackage("Dependent.Pkg", "1.0.0", "1.0.1", UpdateType.Patch, DependencyRisk.Critical);
            review.Dependencies[0].PackageDependencies.Add(new PackageDependencySpec("net10.0", "Core.Pkg", "[2.0.0, )"));
            review.Vulnerabilities.Add(new VulnerabilityFinding
            {
                PackageName = "Dependent.Pkg",
                Severity = "Critical",
                AffectedVersionRange = "[1.0.0]",
                AdvisoryUrl = "https://github.com/advisories/GHSA-9999-8888-7777"
            });

            AddPackageToReview(review, "Core.Pkg", "1.0.0", "2.0.0", UpdateType.Patch, DependencyRisk.Low);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Equal(2, plan.Steps.Count);
            // Even though Dependent.Pkg has Critical priority, Core.Pkg is a confirmed prerequisite and must appear first
            Assert.Equal("Core.Pkg", plan.Steps[0].PackageId);
            Assert.Equal("Dependent.Pkg", plan.Steps[1].PackageId);
            Assert.Contains("Core.Pkg", plan.Steps[1].Prerequisites);
            Assert.Contains(plan.Steps[1].Dependencies, d => d.IsConfirmed && d.DependsOnPackageId == "Core.Pkg");
        }

        [Fact]
        public void CreatePlan_UnrelatedPackages_AreNotIncorrectlyLinkedAsDependencies()
        {
            var review = CreateReviewWithPackage("Newtonsoft.Json", "13.0.1", "13.0.4", UpdateType.Patch, DependencyRisk.Low);
            AddPackageToReview(review, "Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);
            review.Dependencies[0].RepositoryUrl = "https://github.com/shared/org";
            review.Dependencies[1].RepositoryUrl = "https://github.com/shared/org";
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Equal(2, plan.Steps.Count);
            Assert.All(plan.Steps, s => Assert.Empty(s.Prerequisites));
            Assert.All(plan.Steps, s => Assert.Empty(s.Dependencies));
        }

        [Fact]
        public void CreatePlan_DependencyCycles_AreDetectedAndRequireInvestigation()
        {
            var review = CreateReviewWithPackage("Pkg.A", "1.0.0", "1.1.0", UpdateType.Minor, DependencyRisk.Low);
            AddPackageToReview(review, "Pkg.B", "1.0.0", "1.1.0", UpdateType.Minor, DependencyRisk.Low);

            review.Dependencies[0].PackageDependencies.Add(new PackageDependencySpec("net10.0", "Pkg.B", "[1.0.0, )"));
            review.Dependencies[1].PackageDependencies.Add(new PackageDependencySpec("net10.0", "Pkg.A", "[1.0.0, )"));
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Equal(PlanValidationStatus.RequiresInvestigation, plan.ValidationResult.Status);
            Assert.False(plan.IsExecutable);
            Assert.Contains(plan.ValidationResult.InvestigationReasons, r => r.Contains("cycle", System.StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void CreatePlan_MissingTargetVersion_InvalidatesUpgradeStep()
        {
            var review = CreateReviewWithPackage("MissingVer.Pkg", "1.0.0", "N/A", UpdateType.Patch, DependencyRisk.Low);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Equal(PlanValidationStatus.Invalid, plan.ValidationResult.Status);
            Assert.False(plan.IsExecutable);
            Assert.Contains(plan.ValidationResult.Errors, e => e.Contains("missing a valid target version"));
        }

        [Fact]
        public void CreatePlan_PackageSpecificTestingRecommendations_AreGenerated()
        {
            var review = CreateReviewWithPackage("Newtonsoft.Json", "13.0.1", "13.0.4", UpdateType.Patch, DependencyRisk.Low);
            AddPackageToReview(review, "Serilog", "2.12.0", "4.4.2", UpdateType.Major, DependencyRisk.Medium);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            var jsonStep = Assert.Single(plan.Steps, s => s.PackageId == "Newtonsoft.Json");
            Assert.Contains(jsonStep.TestingRecommendations, t => t.TestCategory == "SerializationTests");
            Assert.DoesNotContain(jsonStep.TestingRecommendations, t => t.TestCategory == "LoggingPipelineTests");

            var serilogStep = Assert.Single(plan.Steps, s => s.PackageId == "Serilog");
            Assert.Contains(serilogStep.TestingRecommendations, t => t.TestCategory == "LoggingPipelineTests");
            Assert.DoesNotContain(serilogStep.TestingRecommendations, t => t.TestCategory == "SerializationTests");
        }

        [Fact]
        public void CreatePlan_AiSuggestions_CannotOverrideDeterministicPlanningRules()
        {
            var review = CreateReviewWithPackage("Legacy.Pkg", "1.0.0", "2.0.0", UpdateType.Major, DependencyRisk.Low,
                CompatibilityStatus.Incompatible);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var aiReview = new EvidenceAwareReviewResult
            {
                UpgradeStrategy = new List<string> { "Safe to upgrade Legacy.Pkg immediately." }
            };

            var plan = _engine.CreatePlan("MyApp.csproj", review, aiReview);

            Assert.Empty(plan.Steps);
            var blocked = Assert.Single(plan.BlockedPackages);
            Assert.Equal(UpgradePriority.Blocked, blocked.Priority);
            Assert.False(plan.IsExecutable);
            Assert.Contains(blocked.MigrationActions, a => a.IsAIGenerated && !a.IsRequired);
        }

        [Fact]
        public void CreatePlan_FullyValidatedPlan_BecomesExecutable()
        {
            var review = CreateReviewWithPackage("Newtonsoft.Json", "13.0.1", "13.0.4", UpdateType.Patch, DependencyRisk.Low);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("SampleProject.csproj", review);

            Assert.Single(plan.Steps);
            Assert.Empty(plan.BlockedPackages);
            Assert.Equal(PlanValidationStatus.Valid, plan.ValidationResult.Status);
            Assert.True(plan.IsExecutable);
        }

        [Fact]
        public void CreatePlan_DependencyVersionConflict_MarksPlanBlocked()
        {
            var review = CreateReviewWithPackage("Consumer.Pkg", "1.0.0", "2.0.0", UpdateType.Minor, DependencyRisk.Low);
            review.Dependencies[0].PackageDependencies.Add(new PackageDependencySpec("net10.0", "Lib.Pkg", "[2.0.0, 3.0.0)"));

            AddPackageToReview(review, "Lib.Pkg", "1.0.0", "1.5.0", UpdateType.Minor, DependencyRisk.Low);
            review.AggregatedRisks = _aggregator.Aggregate(review);

            var plan = _engine.CreatePlan("MyApp.csproj", review);

            Assert.Equal(PlanValidationStatus.Blocked, plan.ValidationResult.Status);
            Assert.False(plan.IsExecutable);
            Assert.Contains(plan.ValidationResult.BlockingIssues, b => b.Contains("conflicts with 1.5.0"));
        }

        private static DependencyReviewResult CreateReviewWithPackage(
            string packageId,
            string installedVersion,
            string targetVersion,
            UpdateType updateType,
            DependencyRisk risk,
            CompatibilityStatus compatStatus = CompatibilityStatus.Compatible)
        {
            var review = new DependencyReviewResult();
            AddPackageToReview(review, packageId, installedVersion, targetVersion, updateType, risk, compatStatus);
            return review;
        }

        private static void AddPackageToReview(
            DependencyReviewResult review,
            string packageId,
            string installedVersion,
            string targetVersion,
            UpdateType updateType,
            DependencyRisk risk,
            CompatibilityStatus compatStatus = CompatibilityStatus.Compatible)
        {
            review.Dependencies.Add(new NugetDependency
            {
                PackageName = packageId,
                InstalledVersion = installedVersion,
                LatestVersion = targetVersion,
                UpdateType = updateType,
                Risk = risk,
                NuGetPackageUrl = $"https://www.nuget.org/packages/{packageId}/{targetVersion}"
            });

            review.ChangeAnalyses.Add(new PackageChangeAnalysis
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
            });

            review.CompatibilityAnalysis.TargetFrameworks = new List<string> { "net10.0" };
            review.CompatibilityAnalysis.Findings.Add(new CompatibilityFinding
            {
                PackageId = packageId,
                InstalledVersion = installedVersion,
                TargetVersion = targetVersion,
                TargetFramework = "net10.0",
                CompatibilityStatus = compatStatus,
                FindingType = "FrameworkCompatibility",
                Description = $"{packageId} {targetVersion} compatibility: {compatStatus}",
                EvidenceSource = $"https://www.nuget.org/packages/{packageId}/{targetVersion}",
                Confidence = "High",
                ValidationReason = "Verified via NuGet.Frameworks."
            });
        }
    }
}
