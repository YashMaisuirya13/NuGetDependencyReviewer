using NuGet.Versioning;
using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Deterministic Automated NuGet Upgrade Planning Engine.
    /// Produces an ordered, validated upgrade plan without modifying project files or executing upgrades.
    /// </summary>
    public class UpgradePlanningEngine : IUpgradePlanningEngine
    {
        public UpgradePlan CreatePlan(
            string projectPath,
            DependencyReviewResult reviewResult,
            EvidenceAwareReviewResult? aiReviewResult = null)
        {
            if (reviewResult == null)
                throw new ArgumentNullException(nameof(reviewResult));

            var plan = new UpgradePlan
            {
                ProjectPath = projectPath ?? string.Empty,
                GeneratedAt = DateTimeOffset.UtcNow
            };

            if (reviewResult.Dependencies == null || reviewResult.Dependencies.Count == 0)
            {
                plan.ValidationResult = new UpgradePlanValidationResult
                {
                    Status = PlanValidationStatus.Valid,
                    Summary = "No package dependencies found; no upgrades required."
                };
                plan.IsExecutable = true;
                return plan;
            }

            var riskByPackage = reviewResult.AggregatedRisks
                .ToDictionary(r => r.PackageId, StringComparer.OrdinalIgnoreCase);

            var depsByPackage = reviewResult.Dependencies
                .ToDictionary(d => d.PackageName, StringComparer.OrdinalIgnoreCase);

            var candidateSteps = new List<PackageUpgradeStep>();

            foreach (var dep in reviewResult.Dependencies)
            {
                riskByPackage.TryGetValue(dep.PackageName, out var aggRisk);

                // Up-to-date packages with NoUpgradeRequired do not produce unnecessary upgrade steps
                if (!dep.IsOutdated && (aggRisk == null || aggRisk.Recommendation == UpgradeRecommendation.NoUpgradeRequired))
                {
                    continue;
                }

                var targetVersion = dep.LatestVersion ?? string.Empty;
                var hasMissingTarget = string.IsNullOrWhiteSpace(targetVersion) ||
                                       string.Equals(targetVersion, "N/A", StringComparison.OrdinalIgnoreCase);

                var step = BuildStep(dep, aggRisk, targetVersion, hasMissingTarget, reviewResult, aiReviewResult);
                if (step.IsBlocked)
                {
                    plan.BlockedPackages.Add(step);
                }
                else
                {
                    candidateSteps.Add(step);
                }
            }

            // Analyze direct dependency relationships, version constraints, and conflicts
            AnalyzeDependencyRelationships(candidateSteps, plan.BlockedPackages, depsByPackage);

            // Order steps respecting confirmed prerequisites and deterministic priority
            var (orderedSteps, hasCycle, cycleDescription) = SequenceSteps(candidateSteps);
            plan.Steps = orderedSteps;

            // Validate the complete plan
            plan.ValidationResult = ValidatePlan(
                plan,
                riskByPackage,
                hasCycle,
                cycleDescription);

            plan.Warnings.AddRange(plan.ValidationResult.Warnings);
            plan.IsExecutable = plan.ValidationResult.Status is PlanValidationStatus.Valid or PlanValidationStatus.ValidWithWarnings;

            return plan;
        }

        private static PackageUpgradeStep BuildStep(
            NugetDependency dep,
            AggregatedDependencyRisk? aggRisk,
            string targetVersion,
            bool hasMissingTarget,
            DependencyReviewResult reviewResult,
            EvidenceAwareReviewResult? aiReviewResult)
        {
            var recommendation = aggRisk?.Recommendation ?? UpgradeRecommendation.UpgradeAfterInvestigation;
            var overallRisk = aggRisk?.OverallRisk ?? dep.Risk;
            var isIncomplete = aggRisk != null && !aggRisk.IsAssessmentComplete;

            var hasIncompatibleFramework = aggRisk?.RiskFactors.Any(f =>
                f.IsDeterministic &&
                f.FactorType == "FrameworkCompatibility" &&
                f.Severity == DependencyRisk.Critical) ?? false;

            var hasVulnCritical = aggRisk?.RiskFactors.Any(f =>
                f.IsDeterministic &&
                f.FactorType == "Vulnerability" &&
                f.Severity == DependencyRisk.Critical) ?? false;

            var hasVulnHigh = aggRisk?.RiskFactors.Any(f =>
                f.IsDeterministic &&
                f.FactorType == "Vulnerability" &&
                f.Severity == DependencyRisk.High) ?? false;

            var hasBreakingChanges = aggRisk?.RiskFactors.Any(f =>
                f.IsDeterministic &&
                f.FactorType == "DocumentedBreakingChange") ?? false;

            var isBlocked = recommendation == UpgradeRecommendation.DeferUpgrade || hasIncompatibleFramework;
            string? blockReason = null;
            if (isBlocked)
            {
                blockReason = hasIncompatibleFramework
                    ? "Target version is incompatible with the project's target framework(s)."
                    : "Upgrade deferred by deterministic risk policy.";
            }

            UpgradePriority priority;
            if (isBlocked)
            {
                priority = UpgradePriority.Blocked;
            }
            else if (hasVulnCritical)
            {
                priority = UpgradePriority.Critical;
            }
            else if (hasVulnHigh)
            {
                priority = UpgradePriority.High;
            }
            else if (isIncomplete || recommendation == UpgradeRecommendation.UpgradeAfterInvestigation || hasMissingTarget)
            {
                priority = UpgradePriority.RequiresInvestigation;
            }
            else if (hasBreakingChanges || dep.UpdateType == UpdateType.Major || recommendation == UpgradeRecommendation.UpgradeWithMigrationPlan)
            {
                priority = UpgradePriority.RequiresMigration;
            }
            else
            {
                priority = UpgradePriority.Normal;
            }

            var groupKey = !isBlocked &&
                           priority == UpgradePriority.Normal &&
                           dep.UpdateType == UpdateType.Patch &&
                           !hasBreakingChanges
                ? "SafePatchGroup"
                : null;

            var migrationActions = BuildMigrationActions(dep, aggRisk, hasMissingTarget, hasBreakingChanges, isIncomplete, aiReviewResult);
            var testingRecommendations = BuildTestingRecommendations(dep, aggRisk, reviewResult, hasBreakingChanges);

            return new PackageUpgradeStep
            {
                PackageId = dep.PackageName,
                InstalledVersion = dep.InstalledVersion,
                TargetVersion = targetVersion,
                Priority = priority,
                Recommendation = recommendation,
                OverallRisk = overallRisk,
                GroupKey = groupKey,
                MigrationActions = migrationActions,
                TestingRecommendations = testingRecommendations,
                IsBlocked = isBlocked,
                BlockReason = blockReason
            };
        }

        private static void AnalyzeDependencyRelationships(
            List<PackageUpgradeStep> candidateSteps,
            List<PackageUpgradeStep> blockedPackages,
            Dictionary<string, NugetDependency> depsByPackage)
        {
            var allSteps = candidateSteps.Concat(blockedPackages).ToList();
            var stepById = allSteps.ToDictionary(s => s.PackageId, StringComparer.OrdinalIgnoreCase);
            var candidateIds = candidateSteps.Select(s => s.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var step in allSteps)
            {
                if (!depsByPackage.TryGetValue(step.PackageId, out var dep))
                    continue;

                // 1. Confirmed NuGet dependency metadata relationships
                foreach (var spec in dep.PackageDependencies)
                {
                    if (string.Equals(spec.DependencyId, step.PackageId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!depsByPackage.TryGetValue(spec.DependencyId, out var targetDep))
                        continue;

                    var upgradeDep = new UpgradeDependency
                    {
                        PackageId = step.PackageId,
                        DependsOnPackageId = spec.DependencyId,
                        VersionRange = spec.VersionRange,
                        RelationshipType = "Confirmed",
                        IsConfirmed = true
                    };

                    // Check version constraint satisfaction against the target (or installed) version
                    var effectiveTargetVersion = targetDep.LatestVersion ?? targetDep.InstalledVersion;
                    if (!string.IsNullOrWhiteSpace(spec.VersionRange) &&
                        VersionRange.TryParse(spec.VersionRange, out var range) &&
                        NuGetVersion.TryParse(effectiveTargetVersion, out var parsedTargetVer))
                    {
                        if (!range.Satisfies(parsedTargetVer))
                        {
                            upgradeDep.HasConflict = true;
                            upgradeDep.ConflictReason =
                                $"{step.PackageId} {step.TargetVersion} requires {spec.DependencyId} {spec.VersionRange}, which conflicts with {effectiveTargetVersion}.";
                        }
                    }

                    if (stepById.TryGetValue(spec.DependencyId, out var prerequisiteStep) && prerequisiteStep.IsBlocked)
                    {
                        upgradeDep.HasConflict = true;
                        upgradeDep.ConflictReason =
                            $"Prerequisite package '{spec.DependencyId}' is blocked ({prerequisiteStep.BlockReason}).";
                    }

                    if (!step.Dependencies.Any(d =>
                        string.Equals(d.DependsOnPackageId, upgradeDep.DependsOnPackageId, StringComparison.OrdinalIgnoreCase) &&
                        d.IsConfirmed))
                    {
                        step.Dependencies.Add(upgradeDep);
                    }

                    if (candidateIds.Contains(spec.DependencyId) &&
                        !step.Prerequisites.Contains(spec.DependencyId, StringComparer.OrdinalIgnoreCase))
                    {
                        step.Prerequisites.Add(spec.DependencyId);
                    }
                }

                // 2. Potential ecosystem relationship (e.g. "Serilog.Sinks.Console" -> "Serilog")
                // Only inferred from dotted package-prefix convention, never from shared publisher/repository alone.
                foreach (var otherId in depsByPackage.Keys)
                {
                    if (string.Equals(otherId, step.PackageId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (step.PackageId.StartsWith(otherId + ".", StringComparison.OrdinalIgnoreCase) &&
                        !step.Dependencies.Any(d => string.Equals(d.DependsOnPackageId, otherId, StringComparison.OrdinalIgnoreCase)))
                    {
                        step.Dependencies.Add(new UpgradeDependency
                        {
                            PackageId = step.PackageId,
                            DependsOnPackageId = otherId,
                            VersionRange = string.Empty,
                            RelationshipType = "Potential",
                            IsConfirmed = false,
                            HasConflict = false
                        });
                    }
                }
            }
        }

        private static (List<PackageUpgradeStep> Ordered, bool HasCycle, string? CycleDescription) SequenceSteps(
            List<PackageUpgradeStep> candidateSteps)
        {
            if (candidateSteps.Count == 0)
                return (new List<PackageUpgradeStep>(), false, null);

            var stepMap = candidateSteps.ToDictionary(s => s.PackageId, StringComparer.OrdinalIgnoreCase);
            var inDegree = candidateSteps.ToDictionary(s => s.PackageId, _ => 0, StringComparer.OrdinalIgnoreCase);
            var dependents = candidateSteps.ToDictionary(s => s.PackageId, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);

            foreach (var step in candidateSteps)
            {
                foreach (var prereq in step.Prerequisites)
                {
                    if (!stepMap.ContainsKey(prereq))
                        continue;

                    dependents[prereq].Add(step.PackageId);
                    inDegree[step.PackageId]++;
                }
            }

            var ready = candidateSteps
                .Where(s => inDegree[s.PackageId] == 0)
                .OrderBy(s => (int)s.Priority)
                .ThenBy(s => s.PackageId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var ordered = new List<PackageUpgradeStep>();

            while (ready.Count > 0)
            {
                var current = ready[0];
                ready.RemoveAt(0);
                ordered.Add(current);

                foreach (var dependentId in dependents[current.PackageId])
                {
                    inDegree[dependentId]--;
                    if (inDegree[dependentId] == 0)
                    {
                        ready.Add(stepMap[dependentId]);
                    }
                }

                ready = ready
                    .OrderBy(s => (int)s.Priority)
                    .ThenBy(s => s.PackageId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            var hasCycle = ordered.Count < candidateSteps.Count;
            string? cycleDescription = null;

            if (hasCycle)
            {
                var remaining = candidateSteps
                    .Where(s => !ordered.Contains(s))
                    .OrderBy(s => (int)s.Priority)
                    .ThenBy(s => s.PackageId, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var cycleIds = string.Join(" <-> ", remaining.Select(r => r.PackageId));
                cycleDescription = $"Unresolved dependency cycle detected involving: {cycleIds}.";

                foreach (var step in remaining)
                {
                    step.PositionReason = $"Unresolved dependency cycle detected ({cycleIds}); requires manual investigation before sequencing.";
                    ordered.Add(step);
                }
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].StepNumber = i + 1;
                if (string.IsNullOrWhiteSpace(ordered[i].PositionReason))
                {
                    ordered[i].PositionReason = BuildPositionReason(ordered[i]);
                }
            }

            return (ordered, hasCycle, cycleDescription);
        }

        private static string BuildPositionReason(PackageUpgradeStep step)
        {
            var reasons = new List<string> { $"Priority={step.Priority}" };

            if (step.Prerequisites.Count > 0)
                reasons.Add($"ordered after confirmed prerequisite(s): {string.Join(", ", step.Prerequisites)}");

            if (!string.IsNullOrWhiteSpace(step.GroupKey))
                reasons.Add($"grouped under {step.GroupKey} (safe conflict-free patch update)");
            else if (step.Priority == UpgradePriority.RequiresMigration)
                reasons.Add("isolated for migration planning");

            return string.Join("; ", reasons) + ".";
        }

        private static List<MigrationAction> BuildMigrationActions(
            NugetDependency dep,
            AggregatedDependencyRisk? aggRisk,
            bool hasMissingTarget,
            bool hasBreakingChanges,
            bool isIncomplete,
            EvidenceAwareReviewResult? aiReviewResult)
        {
            var actions = new List<MigrationAction>();

            if (hasMissingTarget)
            {
                actions.Add(new MigrationAction
                {
                    Title = "Resolve target package version",
                    Description = $"Target version for {dep.PackageName} could not be resolved from NuGet.",
                    EvidenceSource = "Scanner",
                    IsAIGenerated = false,
                    IsRequired = true
                });
            }

            if (aggRisk != null)
            {
                foreach (var factor in aggRisk.RiskFactors.Where(f => f.IsDeterministic))
                {
                    if (factor.FactorType == "DocumentedBreakingChange")
                    {
                        actions.Add(new MigrationAction
                        {
                            Title = "Review documented breaking change",
                            Description = factor.Description,
                            EvidenceSource = factor.EvidenceSource,
                            SourceUrl = factor.SourceReference,
                            IsAIGenerated = false,
                            IsRequired = true
                        });
                    }
                    else if (factor.FactorType == "Vulnerability")
                    {
                        actions.Add(new MigrationAction
                        {
                            Title = "Verify security vulnerability remediation",
                            Description = $"Confirm upgrade resolves advisory: {factor.Description}",
                            EvidenceSource = factor.EvidenceSource,
                            SourceUrl = factor.SourceReference,
                            IsAIGenerated = false,
                            IsRequired = true
                        });
                    }
                }

                if (isIncomplete)
                {
                    actions.Add(new MigrationAction
                    {
                        Title = "Investigate incomplete release/compatibility evidence",
                        Description = string.Join(" ", aggRisk.MissingAnalysisAreas),
                        EvidenceSource = "DependencyRiskAggregator",
                        SourceUrl = dep.RepositoryUrl ?? dep.NuGetPackageUrl ?? string.Empty,
                        IsAIGenerated = false,
                        IsRequired = true
                    });
                }
            }

            // Package-specific deterministic migration checks when performing a Major upgrade
            if (dep.UpdateType == UpdateType.Major)
            {
                if (dep.PackageName.StartsWith("Serilog", StringComparison.OrdinalIgnoreCase))
                {
                    actions.Add(new MigrationAction
                    {
                        Title = "Verify Serilog sink and formatter compatibility",
                        Description = "Check Serilog.Sinks.* package compatibility and inspect custom JsonFormatter / ITextFormatter implementations.",
                        EvidenceSource = "ReleaseChangeAnalyzer",
                        SourceUrl = dep.RepositoryUrl ?? dep.NuGetPackageUrl ?? string.Empty,
                        IsAIGenerated = false,
                        IsRequired = true
                    });
                }
                else if (!hasBreakingChanges)
                {
                    actions.Add(new MigrationAction
                    {
                        Title = "Review major upgrade API compatibility",
                        Description = $"Review {dep.PackageName} release notes for API removals or behavioral changes between {dep.InstalledVersion} and {dep.LatestVersion}.",
                        EvidenceSource = "Scanner",
                        SourceUrl = dep.RepositoryUrl ?? dep.NuGetPackageUrl ?? string.Empty,
                        IsAIGenerated = false,
                        IsRequired = true
                    });
                }
            }
            else if (!isIncomplete && !hasMissingTarget && actions.Count == 0)
            {
                actions.Add(new MigrationAction
                {
                    Title = "Upgrade package",
                    Description = $"Update {dep.PackageName} from {dep.InstalledVersion} to {dep.LatestVersion}.",
                    EvidenceSource = "Scanner",
                    SourceUrl = dep.NuGetPackageUrl ?? string.Empty,
                    IsAIGenerated = false,
                    IsRequired = true
                });
            }

            // Append optional AI-suggested strategies explicitly marked as AI-generated
            if (aiReviewResult?.UpgradeStrategy != null)
            {
                foreach (var strategy in aiReviewResult.UpgradeStrategy
                    .Where(s => !string.IsNullOrWhiteSpace(s) &&
                                s.Contains(dep.PackageName, StringComparison.OrdinalIgnoreCase)))
                {
                    actions.Add(new MigrationAction
                    {
                        Title = "[AI-Generated] Additional investigation suggestion",
                        Description = strategy,
                        EvidenceSource = "AIRecommendation",
                        IsAIGenerated = true,
                        IsRequired = false
                    });
                }
            }

            return actions;
        }

        private static List<UpgradeTestRecommendation> BuildTestingRecommendations(
            NugetDependency dep,
            AggregatedDependencyRisk? aggRisk,
            DependencyReviewResult reviewResult,
            bool hasBreakingChanges)
        {
            var tests = new List<UpgradeTestRecommendation>();

            var hasVulnerability = aggRisk?.RiskFactors.Any(f =>
                f.IsDeterministic && f.FactorType == "Vulnerability") ?? false;

            if (hasVulnerability)
            {
                var vulnFactor = aggRisk!.RiskFactors.First(f => f.IsDeterministic && f.FactorType == "Vulnerability");
                tests.Add(new UpgradeTestRecommendation
                {
                    TestCategory = "SecurityRegressionTests",
                    Description = $"Run security regression tests covering {dep.PackageName} vulnerability fix.",
                    RelatedPackage = dep.PackageName,
                    Reason = vulnFactor.Description,
                    EvidenceSource = vulnFactor.SourceReference,
                    IsRequired = true
                });
            }

            if (string.Equals(dep.PackageName, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase))
            {
                tests.Add(new UpgradeTestRecommendation
                {
                    TestCategory = "SerializationTests",
                    Description = "Run JSON serialization/deserialization regression tests and verify custom JsonConverter behavior.",
                    RelatedPackage = dep.PackageName,
                    Reason = $"Upgrading {dep.PackageName} ({dep.InstalledVersion} -> {dep.LatestVersion}).",
                    EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                    IsRequired = true
                });
            }
            else if (dep.PackageName.StartsWith("Serilog", StringComparison.OrdinalIgnoreCase))
            {
                tests.Add(new UpgradeTestRecommendation
                {
                    TestCategory = "LoggingPipelineTests",
                    Description = "Run logging integration tests verifying configured sinks, enrichers, and log flush on shutdown.",
                    RelatedPackage = dep.PackageName,
                    Reason = $"Upgrading {dep.PackageName} ({dep.InstalledVersion} -> {dep.LatestVersion}).",
                    EvidenceSource = dep.RepositoryUrl ?? dep.NuGetPackageUrl ?? string.Empty,
                    IsRequired = true
                });
            }
            else if (hasBreakingChanges || dep.UpdateType == UpdateType.Major)
            {
                tests.Add(new UpgradeTestRecommendation
                {
                    TestCategory = "IntegrationTests",
                    Description = $"Run unit and integration tests exercising {dep.PackageName} APIs.",
                    RelatedPackage = dep.PackageName,
                    Reason = hasBreakingChanges
                        ? "Documented breaking changes detected."
                        : "Major version upgrade.",
                    EvidenceSource = dep.RepositoryUrl ?? dep.NuGetPackageUrl ?? string.Empty,
                    IsRequired = true
                });
            }
            else
            {
                tests.Add(new UpgradeTestRecommendation
                {
                    TestCategory = "RegressionTests",
                    Description = $"Run automated unit/regression tests covering {dep.PackageName}.",
                    RelatedPackage = dep.PackageName,
                    Reason = $"{dep.UpdateType} version upgrade.",
                    EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                    IsRequired = true
                });
            }

            var hasCompatCheck = reviewResult.CompatibilityAnalysis?.Findings.Any(f =>
                string.Equals(f.PackageId, dep.PackageName, StringComparison.OrdinalIgnoreCase) &&
                f.CompatibilityStatus != CompatibilityStatus.Compatible) ?? false;

            if (hasCompatCheck)
            {
                tests.Add(new UpgradeTestRecommendation
                {
                    TestCategory = "FrameworkCompatibilityChecks",
                    Description = $"Verify build and runtime behavior across all target frameworks for {dep.PackageName}.",
                    RelatedPackage = dep.PackageName,
                    Reason = "Framework compatibility is non-Compatible or Unknown.",
                    EvidenceSource = dep.NuGetPackageUrl ?? string.Empty,
                    IsRequired = true
                });
            }

            return tests;
        }

        private static UpgradePlanValidationResult ValidatePlan(
            UpgradePlan plan,
            Dictionary<string, AggregatedDependencyRisk> riskByPackage,
            bool hasCycle,
            string? cycleDescription)
        {
            var validation = new UpgradePlanValidationResult();

            // 1. Missing target versions -> Invalid
            foreach (var step in plan.Steps)
            {
                if (string.IsNullOrWhiteSpace(step.TargetVersion) ||
                    string.Equals(step.TargetVersion, "N/A", StringComparison.OrdinalIgnoreCase))
                {
                    validation.Errors.Add($"Step {step.StepNumber} ({step.PackageId}) is missing a valid target version.");
                }

                // Documented breaking changes require migration actions
                if (riskByPackage.TryGetValue(step.PackageId, out var risk) &&
                    risk.RiskFactors.Any(f => f.IsDeterministic && f.FactorType == "DocumentedBreakingChange") &&
                    !step.MigrationActions.Any(a => a.IsRequired))
                {
                    validation.Errors.Add($"Step {step.StepNumber} ({step.PackageId}) has documented breaking changes but no required migration actions.");
                }
            }

            if (validation.Errors.Count > 0)
            {
                validation.Status = PlanValidationStatus.Invalid;
                validation.Summary = $"Plan is invalid ({validation.Errors.Count} error(s)).";
                return validation;
            }

            // 2. Blocked packages or dependency conflicts -> Blocked
            foreach (var blocked in plan.BlockedPackages)
            {
                validation.BlockingIssues.Add($"{blocked.PackageId}: {blocked.BlockReason}");
            }

            foreach (var step in plan.Steps)
            {
                foreach (var conflict in step.Dependencies.Where(d => d.HasConflict))
                {
                    validation.BlockingIssues.Add(conflict.ConflictReason ?? $"Dependency conflict on {step.PackageId} -> {conflict.DependsOnPackageId}.");
                }
            }

            if (validation.BlockingIssues.Count > 0)
            {
                validation.Status = PlanValidationStatus.Blocked;
                validation.Summary = $"Plan is blocked ({validation.BlockingIssues.Count} blocking issue(s)).";
                return validation;
            }

            // 3. Cycles or incomplete required evidence -> RequiresInvestigation
            if (hasCycle && !string.IsNullOrWhiteSpace(cycleDescription))
            {
                validation.InvestigationReasons.Add(cycleDescription);
            }

            foreach (var step in plan.Steps)
            {
                if (step.Priority == UpgradePriority.RequiresInvestigation ||
                    step.Recommendation == UpgradeRecommendation.UpgradeAfterInvestigation)
                {
                    var detail = riskByPackage.TryGetValue(step.PackageId, out var r) && r.MissingAnalysisAreas.Count > 0
                        ? string.Join(" ", r.MissingAnalysisAreas)
                        : "Incomplete deterministic evidence.";
                    validation.InvestigationReasons.Add($"{step.PackageId}: {detail}");
                }
            }

            if (validation.InvestigationReasons.Count > 0)
            {
                validation.Status = PlanValidationStatus.RequiresInvestigation;
                validation.Summary = $"Plan requires investigation ({validation.InvestigationReasons.Count} item(s)) before execution.";
                return validation;
            }

            // 4. Migration warnings -> ValidWithWarnings (executable with migration plan)
            foreach (var step in plan.Steps.Where(s => s.Priority == UpgradePriority.RequiresMigration))
            {
                validation.Warnings.Add($"{step.PackageId} ({step.InstalledVersion} -> {step.TargetVersion}) requires migration actions.");
            }

            if (validation.Warnings.Count > 0)
            {
                validation.Status = PlanValidationStatus.ValidWithWarnings;
                validation.Summary = $"Plan is valid with {validation.Warnings.Count} migration warning(s).";
                return validation;
            }

            validation.Status = PlanValidationStatus.Valid;
            validation.Summary = plan.Steps.Count == 0
                ? "All packages are up to date; no upgrades needed."
                : $"Plan is valid ({plan.Steps.Count} executable upgrade step(s)).";
            return validation;
        }
    }
}
