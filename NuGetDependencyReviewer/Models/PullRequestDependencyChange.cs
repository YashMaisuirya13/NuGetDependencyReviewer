using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a base-vs-head dependency comparison for a single NuGet package in a PR.
    /// </summary>
    public class PullRequestDependencyChange
    {
        public string ProjectFilePath { get; set; } = string.Empty;

        public string PackageId { get; set; } = string.Empty;

        public DependencyChangeType ChangeType { get; set; }

        public string? BaseVersion { get; set; }

        public string? HeadVersion { get; set; }

        public string BaseDeclarationSource { get; set; } = string.Empty;

        public string HeadDeclarationSource { get; set; } = string.Empty;

        public bool IsCentrallyManaged { get; set; }

        public bool IsVersionResolved { get; set; }

        public bool RequiresInvestigation { get; set; }

        public List<string> InvestigationReasons { get; set; } = new List<string>();

        public PackageReferenceDeclaration? BaseDeclaration { get; set; }

        public PackageReferenceDeclaration? HeadDeclaration { get; set; }
    }
}
