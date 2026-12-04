using NuGetDependencyReviewer.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Interface for AI-driven dependency review analysis.
    /// Allows integration with LLMs (Google Gemini, OpenAI, Azure OpenAI, etc.) to provide
    /// intelligent insights on NuGet dependencies, vulnerabilities, and upgrade strategies.
    /// </summary>
    public interface IAIDependencyReviewAgent
    {
        /// <summary>
        /// Analyzes a dependency review result using an AI model.
        /// </summary>
        /// <param name="reviewResult">The dependency review results to analyze</param>
        /// <param name="cancellationToken">Cancellation token for async operations</param>
        /// <returns>AI-generated analysis and recommendations</returns>
        Task<string> AnalyzeReviewResultAsync(
            DependencyReviewResult reviewResult,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Analyzes dependencies using a custom prompt.
        /// </summary>
        /// <param name="prompt">The prompt containing dependency review data and analysis instructions</param>
        /// <param name="cancellationToken">Cancellation token for async operations</param>
        /// <returns>AI-generated analysis and recommendations</returns>
        Task<string> AnalyzeDependenciesAsync(
            string prompt,
            CancellationToken cancellationToken = default);
    }
}

