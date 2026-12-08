using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    public class CentralPackageVersionEntry
    {
        public string PackageId { get; set; } = string.Empty;

        public string? Version { get; set; }

        public bool IsResolved { get; set; }

        public bool HasCondition { get; set; }

        public bool HasUnsupportedProperty { get; set; }

        public bool HasConflict { get; set; }

        public string? InvestigationReason { get; set; }
    }

    /// <summary>
    /// Resolved Central Package Management context (from Directory.Packages.props) for a commit SHA.
    /// </summary>
    public class CentralPackageManagementContext
    {
        public string? PropsFilePath { get; set; }

        public bool IsFound { get; set; }

        public bool? ManagePackageVersionsCentrally { get; set; }

        public bool HasUnsupportedImports { get; set; }

        public bool HasConflictingDeclarations { get; set; }

        public Dictionary<string, CentralPackageVersionEntry> PackageVersions { get; set; } =
            new Dictionary<string, CentralPackageVersionEntry>(StringComparer.OrdinalIgnoreCase);

        public List<string> Warnings { get; set; } = new List<string>();
    }
}
