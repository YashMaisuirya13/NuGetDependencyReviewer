using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Handles --analyze-pr CLI argument parsing, validation, execution, and safe error reporting.
    /// </summary>
    public static class PullRequestCliRunner
    {
        public static bool IsAnalyzePrCommand(string[] args)
        {
            return args != null && args.Any(a => string.Equals(a, "--analyze-pr", StringComparison.OrdinalIgnoreCase));
        }

        public static void ApplyCliOverrides(string[] args, GitHubPullRequestOptions options)
        {
            if (args == null || options == null)
                return;

            for (var i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--owner", StringComparison.OrdinalIgnoreCase))
                {
                    options.Owner = args[i + 1];
                }
                else if (string.Equals(args[i], "--repo", StringComparison.OrdinalIgnoreCase))
                {
                    options.Repository = args[i + 1];
                }
                else if (string.Equals(args[i], "--pr", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(args[i + 1], out var prNum))
                {
                    options.PullRequestNumber = prNum;
                }
            }
        }

        public static async Task<int> RunAsync(
            string[] args,
            GitHubPullRequestOptions options,
            IPullRequestReviewPipeline pipeline,
            IPullRequestReportPrinter printer,
            TextWriter? output = null,
            TextWriter? error = null,
            CancellationToken cancellationToken = default)
        {
            var outWriter = output ?? Console.Out;
            var errWriter = error ?? Console.Error;

            ApplyCliOverrides(args, options);

            try
            {
                options.ValidateForAnalysis();
            }
            catch (InvalidOperationException ex)
            {
                errWriter.WriteLine($"Invalid PR configuration: {options.RedactSecret(ex.Message)}");
                errWriter.WriteLine("Usage: dotnet run --project NuGetDependencyReviewer -- --analyze-pr --owner <owner> --repo <repo> --pr <number>");
                errWriter.WriteLine("Or configure GitHubPullRequest:Owner, GitHubPullRequest:Repository, GitHubPullRequest:PullRequestNumber, and GitHubPullRequest:PersonalAccessToken via user-secrets or environment variables.");
                return 1;
            }

            try
            {
                outWriter.WriteLine($"🔍 Analyzing GitHub PR #{options.PullRequestNumber} on {options.Owner}/{options.Repository}...");
                var result = await pipeline.ExecuteAsync(
                    options.Owner,
                    options.Repository,
                    options.PullRequestNumber,
                    cancellationToken);

                printer.PrintReport(result, $"{options.Owner}/{options.Repository}", outWriter);
                return 0;
            }
            catch (OperationCanceledException)
            {
                errWriter.WriteLine("PR analysis was cancelled.");
                return 2;
            }
            catch (Exception ex)
            {
                errWriter.WriteLine($"❌ PR analysis failed: {options.RedactSecret(ex.Message)}");
                return 1;
            }
        }
    }
}
