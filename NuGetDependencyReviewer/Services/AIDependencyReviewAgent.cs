using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Models.GeminiApi;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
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
    /// Analyzes dependency review results with AI assistance and deterministically
    /// verifies claims against scanner facts and retrieved documentation sources.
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
        /// Generates a formatted, evidence-aware AI analysis for a dependency review result.
        /// </summary>
        public async Task<string> AnalyzeReviewResultAsync(
            DependencyReviewResult reviewResult,
            CancellationToken cancellationToken = default)
        {
            var structured = await AnalyzeReviewWithEvidenceAsync(reviewResult, cancellationToken);
            return FormatEvidenceAwareReport(structured);
        }

        /// <summary>
        /// Generates an evidence-aware analysis with deterministically verified claims.
        /// </summary>
        public async Task<EvidenceAwareReviewResult> AnalyzeReviewWithEvidenceAsync(
            DependencyReviewResult reviewResult,
            CancellationToken cancellationToken = default)
        {
            if (reviewResult == null)
                throw new ArgumentNullException(nameof(reviewResult));

            var prompt = _promptBuilder.BuildEvidenceAwarePrompt(reviewResult);
            var rawJson = await GenerateReviewAsync(prompt, responseMimeType: "application/json", cancellationToken);

            var aiResponse = ParseAiEvidenceResponse(rawJson);
            var officialDocUrls = BuildOfficialDocAllowlist(reviewResult);

            var result = new EvidenceAwareReviewResult
            {
                UpgradeStrategy = aiResponse.UpgradeStrategy ?? new List<string>(),
                TestingActivities = aiResponse.TestingActivities ?? new List<string>()
            };

            // 1. Add deterministic facts verified by the scanner
            result.Claims.AddRange(BuildScannerFacts(reviewResult));

            // 2. Assign classification and verification deterministically in the application
            if (aiResponse.Claims != null)
            {
                foreach (var aiClaim in aiResponse.Claims)
                {
                    if (string.IsNullOrWhiteSpace(aiClaim.Claim))
                        continue;

                    result.Claims.Add(VerifyAiClaim(aiClaim, officialDocUrls));
                }
            }

            return result;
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

            return await GenerateReviewAsync(prompt, responseMimeType: null, cancellationToken);
        }

        private static List<ClassifiedClaim> BuildScannerFacts(DependencyReviewResult reviewResult)
        {
            var facts = new List<ClassifiedClaim>();

            foreach (var dep in reviewResult.Dependencies)
            {
                var claimText = dep.IsOutdated
                    ? $"{dep.PackageName} {dep.InstalledVersion} -> {dep.LatestVersion} is a {dep.UpdateType} update ({dep.Risk} risk)."
                    : $"{dep.PackageName} {dep.InstalledVersion} is up to date ({dep.Risk} risk).";

                facts.Add(new ClassifiedClaim
                {
                    PackageName = dep.PackageName,
                    Claim = claimText,
                    Classification = ClaimClassification.ConfirmedByScanner,
                    Reasoning = "Observed deterministically by NuGetDependencyScanner and DependencyRiskAnalyzer.",
                    Evidence = new ReviewEvidence
                    {
                        Claim = claimText,
                        SourceUrl = dep.NuGetPackageUrl ?? "",
                        SourceType = "Scanner",
                        Verified = true
                    }
                });
            }

            foreach (var vuln in reviewResult.Vulnerabilities)
            {
                var claimText = $"{vuln.PackageName} has a {vuln.Severity} vulnerability affecting {vuln.AffectedVersionRange}.";
                facts.Add(new ClassifiedClaim
                {
                    PackageName = vuln.PackageName,
                    Claim = claimText,
                    Classification = ClaimClassification.ConfirmedByScanner,
                    Reasoning = "Matched against NuGet VulnerabilityInfo/6.7.0 advisory data.",
                    Evidence = new ReviewEvidence
                    {
                        Claim = claimText,
                        SourceUrl = vuln.AdvisoryUrl,
                        SourceType = "NuGetAdvisory",
                        Verified = true
                    }
                });
            }

            return facts;
        }

        /// <summary>
        /// Collects only official documentation / advisory URLs backed by retrieved release notes or advisories.
        /// NuGetPackageUrl (nuget.org package page) is intentionally excluded because it is a registry link,
        /// not official release documentation.
        /// </summary>
        private static Dictionary<string, string> BuildOfficialDocAllowlist(DependencyReviewResult reviewResult)
        {
            var officialDocs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dep in reviewResult.Dependencies)
            {
                if (!string.IsNullOrWhiteSpace(dep.ReleaseNotes) && !string.IsNullOrWhiteSpace(dep.ProjectUrl))
                    officialDocs.TryAdd(dep.ProjectUrl, "ReleaseNotes");
            }

            foreach (var vuln in reviewResult.Vulnerabilities)
            {
                if (!string.IsNullOrWhiteSpace(vuln.AdvisoryUrl))
                    officialDocs.TryAdd(vuln.AdvisoryUrl, "NuGetAdvisory");
            }

            return officialDocs;
        }

        private static ClassifiedClaim VerifyAiClaim(AiClaimDto dto, Dictionary<string, string> officialDocUrls)
        {
            var candidateUrl = dto.SourceUrl?.Trim() ?? "";
            string? officialSourceType = null;
            var hasOfficialDoc = !string.IsNullOrWhiteSpace(candidateUrl)
                && officialDocUrls.TryGetValue(candidateUrl, out officialSourceType);

            ClaimClassification classification;
            bool verified;
            string sourceUrl;
            string sourceType;

            if (string.Equals(dto.ClaimType, "DocumentationClaim", StringComparison.OrdinalIgnoreCase))
            {
                if (hasOfficialDoc)
                {
                    classification = ClaimClassification.VerifiedByOfficialDocumentation;
                    verified = true;
                    sourceUrl = candidateUrl;
                    sourceType = officialSourceType!;
                }
                else
                {
                    // No retrieved official release notes or advisory URL backs this claim.
                    classification = ClaimClassification.UnknownRequiresInvestigation;
                    verified = false;
                    sourceUrl = "";
                    sourceType = "InsufficientEvidence";
                }
            }
            else if (string.Equals(dto.ClaimType, "AIInference", StringComparison.OrdinalIgnoreCase))
            {
                classification = ClaimClassification.AIInference;
                verified = false;
                sourceUrl = "";
                sourceType = "AIInference";
            }
            else
            {
                classification = ClaimClassification.UnknownRequiresInvestigation;
                verified = false;
                sourceUrl = "";
                sourceType = "InsufficientEvidence";
            }

            return new ClassifiedClaim
            {
                PackageName = dto.PackageName ?? "",
                Claim = dto.Claim ?? "",
                Classification = classification,
                Reasoning = dto.Reasoning ?? "",
                Evidence = new ReviewEvidence
                {
                    Claim = dto.Claim ?? "",
                    SourceUrl = sourceUrl,
                    SourceType = sourceType,
                    Verified = verified
                }
            };
        }

        private AiEvidenceResponseDto ParseAiEvidenceResponse(string rawJson)
        {
            var cleaned = rawJson.Trim();
            if (cleaned.StartsWith("```", StringComparison.Ordinal))
            {
                var firstNewline = cleaned.IndexOf('\n');
                var lastFence = cleaned.LastIndexOf("```", StringComparison.Ordinal);
                if (firstNewline >= 0 && lastFence > firstNewline)
                    cleaned = cleaned[(firstNewline + 1)..lastFence].Trim();
            }

            return JsonSerializer.Deserialize<AiEvidenceResponseDto>(cleaned, _jsonOptions)
                ?? throw new InvalidOperationException("Failed to deserialize structured AI review response.");
        }

        private static string FormatEvidenceAwareReport(EvidenceAwareReviewResult result)
        {
            var sb = new StringBuilder();
            sb.AppendLine("CLAIMS & EVIDENCE:");
            sb.AppendLine(new string('-', 80));

            foreach (var item in result.Claims)
            {
                var badge = item.Evidence.Verified ? "[VERIFIED]" : "[UNVERIFIED]";
                sb.AppendLine($"{badge} [{item.Classification}] ({item.PackageName}) {item.Claim}");
                if (!string.IsNullOrWhiteSpace(item.Reasoning))
                    sb.AppendLine($"   Reason: {item.Reasoning}");
                if (!string.IsNullOrWhiteSpace(item.Evidence.SourceUrl))
                    sb.AppendLine($"   Source ({item.Evidence.SourceType}): {item.Evidence.SourceUrl}");
                else
                    sb.AppendLine($"   SourceType: {item.Evidence.SourceType}");
            }

            if (result.UpgradeStrategy.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("RECOMMENDED UPGRADE STRATEGY:");
                sb.AppendLine(new string('-', 80));
                for (int i = 0; i < result.UpgradeStrategy.Count; i++)
                    sb.AppendLine($"{i + 1}. {result.UpgradeStrategy[i]}");
            }

            if (result.TestingActivities.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("SUGGESTED TESTING ACTIVITIES:");
                sb.AppendLine(new string('-', 80));
                foreach (var test in result.TestingActivities)
                    sb.AppendLine($"- {test}");
            }

            return sb.ToString();
        }

        /// <summary>
        /// Internal method to make the actual Gemini API request.
        /// </summary>
        private async Task<string> GenerateReviewAsync(
            string prompt,
            string? responseMimeType,
            CancellationToken cancellationToken)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

            try
            {
                var request = BuildGeminiRequest(prompt, responseMimeType);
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
        private GeminiGenerateContentRequest BuildGeminiRequest(string prompt, string? responseMimeType)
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
                    MaxOutputTokens = _options.MaxOutputTokens,
                    ResponseMimeType = responseMimeType
                }
            };
        }

        private sealed class AiEvidenceResponseDto
        {
            public List<AiClaimDto>? Claims { get; set; }
            public List<string>? UpgradeStrategy { get; set; }
            public List<string>? TestingActivities { get; set; }
        }

        private sealed class AiClaimDto
        {
            public string? PackageName { get; set; }
            public string? Claim { get; set; }
            public string? ClaimType { get; set; }
            public string? SourceUrl { get; set; }
            public string? Reasoning { get; set; }
        }
    }
}
