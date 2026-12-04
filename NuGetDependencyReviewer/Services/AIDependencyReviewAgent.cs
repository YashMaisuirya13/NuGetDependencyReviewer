using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.GeminiApi;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// AI-powered dependency review agent using Google Gemini API.
    /// Analyzes dependency review results with AI assistance to provide
    /// intelligent insights and recommendations.
    /// </summary>
    public class AIDependencyReviewAgent : IAIDependencyReviewAgent
    {
        private readonly HttpClient _httpClient;
        private readonly DependencyReviewPromptBuilder _promptBuilder;
        private readonly GeminiOptions _options;
        private readonly JsonSerializerOptions _jsonOptions;

        public AIDependencyReviewAgent(
            HttpClient httpClient,
            DependencyReviewPromptBuilder promptBuilder,
            GeminiOptions options)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _promptBuilder = promptBuilder ?? throw new ArgumentNullException(nameof(promptBuilder));
            _options = options ?? throw new ArgumentNullException(nameof(options));

            _options.Validate();

            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };
        }

        /// <summary>
        /// Generates AI-powered analysis for a single dependency review result.
        /// </summary>
        public async Task<string> AnalyzeReviewResultAsync(
            DependencyReviewResult reviewResult,
            CancellationToken cancellationToken = default)
        {
            if (reviewResult == null)
                throw new ArgumentNullException(nameof(reviewResult));

            var prompt = _promptBuilder.BuildPrompt(reviewResult);
            return await GenerateReviewAsync(prompt, cancellationToken);
        }

        /// <summary>
        /// Generates AI-powered analysis using a custom prompt.
        /// </summary>
        public async Task<string> AnalyzeDependenciesAsync(
            string prompt,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(prompt))
                throw new ArgumentException("Prompt cannot be null or empty", nameof(prompt));

            return await GenerateReviewAsync(prompt, cancellationToken);
        }

        /// <summary>
        /// Internal method to make the actual Gemini API request.
        /// </summary>
        private async Task<string> GenerateReviewAsync(
            string prompt,
            CancellationToken cancellationToken)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

            try
            {
                var request = BuildGeminiRequest(prompt);
                var requestJson = JsonSerializer.Serialize(request, _jsonOptions);
                var url = $"{_options.BaseUrl.TrimEnd('/')}/models/{_options.Model}:generateContent";

                using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url);
                httpRequest.Headers.Add("x-goog-api-key", _options.ApiKey);
                httpRequest.Headers.UserAgent.ParseAdd("NuGetDependencyReviewer/1.0");
                httpRequest.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");

                using var response = await _httpClient.SendAsync(httpRequest, timeoutCts.Token);
                var responseJson = await response.Content.ReadAsStringAsync(timeoutCts.Token);

                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        BuildApiErrorMessage(response.StatusCode, responseJson));
                }

                var geminiResponse = JsonSerializer.Deserialize<GeminiGenerateContentResponse>(
                    responseJson, _jsonOptions);

                if (geminiResponse == null)
                    throw new InvalidOperationException("Failed to deserialize Gemini response.");

                var analysisText = geminiResponse.GetContent();
                if (string.IsNullOrEmpty(analysisText))
                {
                    var blockReason = geminiResponse.PromptFeedback?.BlockReason;
                    var finishReason = geminiResponse.Candidates?.FirstOrDefault()?.FinishReason;
                    var reasonDetail = !string.IsNullOrEmpty(blockReason)
                        ? $"Prompt blocked ({blockReason})."
                        : !string.IsNullOrEmpty(finishReason)
                            ? $"FinishReason: {finishReason}."
                            : "No candidates or text parts returned.";

                    throw new InvalidOperationException($"Gemini API returned empty content. {reasonDetail}");
                }

                return analysisText;
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    $"Failed to call Gemini API: {ex.Message}", ex);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(
                    $"Failed to parse Gemini API response: {ex.Message}", ex);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    $"Gemini API request timed out after {_options.TimeoutSeconds} seconds.");
            }
        }

        private string BuildApiErrorMessage(HttpStatusCode statusCode, string responseBody)
        {
            if (!string.IsNullOrWhiteSpace(responseBody))
            {
                try
                {
                    var errorResponse = JsonSerializer.Deserialize<GeminiErrorResponse>(responseBody, _jsonOptions);
                    if (errorResponse?.Error != null && !string.IsNullOrWhiteSpace(errorResponse.Error.Message))
                    {
                        var status = string.IsNullOrWhiteSpace(errorResponse.Error.Status)
                            ? statusCode.ToString()
                            : errorResponse.Error.Status;
                        return $"Gemini API returned {(int)statusCode} ({status}): {errorResponse.Error.Message}";
                    }
                }
                catch (JsonException)
                {
                    // Fall back to raw response summary if body is not valid Gemini error JSON.
                }
            }

            return $"Gemini API returned {(int)statusCode} ({statusCode}).";
        }

        /// <summary>
        /// Builds a Gemini API request from the prompt.
        /// </summary>
        private GeminiGenerateContentRequest BuildGeminiRequest(string prompt)
        {
            return new GeminiGenerateContentRequest
            {
                Contents = new()
                {
                    new GeminiContent
                    {
                        Role = "user",
                        Parts = new()
                        {
                            new GeminiPart { Text = prompt }
                        }
                    }
                },
                GenerationConfig = new GenerationConfig
                {
                    Temperature = _options.Temperature,
                    TopP = _options.TopP,
                    TopK = _options.TopK,
                    MaxOutputTokens = _options.MaxOutputTokens
                }
            };
        }
    }
}
