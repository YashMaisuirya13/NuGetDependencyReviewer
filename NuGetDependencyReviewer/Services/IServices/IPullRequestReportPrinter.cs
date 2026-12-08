using NuGetDependencyReviewer.Models;
using System.IO;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Formats and writes a structured read-only GitHub Pull Request dependency review report.
    /// </summary>
    public interface IPullRequestReportPrinter
    {
        void PrintReport(
            PullRequestAnalysisResult result,
            string? repositoryFullName = null,
            TextWriter? output = null);
    }
}
