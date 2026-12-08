namespace NuGetDependencyReviewer.Models.Enums
{
    /// <summary>
    /// Represents the file change type reported by the GitHub Pull Request Files API.
    /// </summary>
    public enum PullRequestFileChangeType
    {
        Added,
        Modified,
        Deleted,
        Renamed,
        Other
    }
}
