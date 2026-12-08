namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Metadata for a GitHub Pull Request.
    /// </summary>
    public class GitHubPullRequest
    {
        public int Number { get; set; }

        public string Title { get; set; } = string.Empty;

        public string SourceBranch { get; set; } = string.Empty;

        public string TargetBranch { get; set; } = string.Empty;

        public string HeadCommitSha { get; set; } = string.Empty;

        public string BaseCommitSha { get; set; } = string.Empty;

        public string HtmlUrl { get; set; } = string.Empty;
    }
}
