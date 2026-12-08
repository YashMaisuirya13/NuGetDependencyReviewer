using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a deterministic, validated NuGet package upgrade plan.
    /// </summary>
    public class UpgradePlan
    {
        public string PlanId { get; set; } = Guid.NewGuid().ToString("N");

        public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;

        public string ProjectPath { get; set; } = string.Empty;

        public List<PackageUpgradeStep> Steps { get; set; } = new List<PackageUpgradeStep>();

        public List<PackageUpgradeStep> BlockedPackages { get; set; } = new List<PackageUpgradeStep>();

        public List<string> Warnings { get; set; } = new List<string>();

        public bool IsExecutable { get; set; }

        public UpgradePlanValidationResult ValidationResult { get; set; } = new UpgradePlanValidationResult();
    }
}
