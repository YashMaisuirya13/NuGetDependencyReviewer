using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a changed file entry in a GitHub Pull Request.
    /// </summary>
    public class GitHubPullRequestFile
    {
        public string FilePath { get; set; } = string.Empty;

        public string? PreviousFileName { get; set; }

        public PullRequestFileChangeType ChangeType { get; set; } = PullRequestFileChangeType.Other;
    }

    /// <summary>
    /// Paginated result of changed files retrieved from a GitHub Pull Request.
    /// </summary>
    public class GitHubPullRequestFilesResult
    {
        public List<GitHubPullRequestFile> Files { get; set; } = new List<GitHubPullRequestFile>();

        public bool IsPaginationComplete { get; set; }
    }
}
