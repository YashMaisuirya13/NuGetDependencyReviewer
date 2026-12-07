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
using System.Text.RegularExpressions;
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
            var retrievedDocs = BuildRetrievedDocSources(reviewResult);

            var result = new EvidenceAwareReviewResult
            {
                UpgradeStrategy = aiResponse.UpgradeStrategy ?? new List<string>(),
                TestingActivities = aiResponse.TestingActivities ?? new List<string>()
            };

            // 1. Add deterministic facts verified by the scanner in their own collection
            result.ScannerFindings.AddRange(BuildScannerFacts(reviewResult));

            // 2. Assign classification and verification deterministically for AI claims only
            if (aiResponse.Claims != null)
            {
                foreach (var aiClaim in aiResponse.Claims)
                {
                    if (string.IsNullOrWhiteSpace(aiClaim.Claim))
                        continue;

                    if (IsScannerDuplicateClaim(aiClaim, reviewResult))
                        continue;

                    result.AiClaims.Add(VerifyAiClaim(aiClaim, retrievedDocs, reviewResult.CompatibilityAnalysis));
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

        private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "the", "and", "for", "with", "that", "this", "from", "have", "been", "were",
            "which", "there", "their", "should", "could", "would", "into", "about",
            "version", "release", "releases", "package", "packages", "update", "upgrade",
            "notes", "changes", "change", "includes", "according", "official", "documentation"
        };

        private static readonly Regex TokenRegex = new(
            @"[A-Za-z0-9][A-Za-z0-9.\-_]{2,}",
            RegexOptions.Compiled);

        private static readonly Regex SecurityIdRegex = new(
            @"\b(?:CVE-\d{4}-\d+|GHSA-[0-9a-z]{4}-[0-9a-z]{4}-[0-9a-z]{4})\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ClaimVersionRegex = new(
            @"\b(\d+\.\d+\.\d+(?:\.\d+)?)\b",
            RegexOptions.Compiled);

        private static bool IsScannerDuplicateClaim(AiClaimDto dto, DependencyReviewResult reviewResult)
        {
            var claim = dto.Claim ?? string.Empty;
            var lower = claim.ToLowerInvariant();

            // Detect claims that merely restate scanner update type / risk level without documentation interpretation
            var mentionsScannerTerms =
                (lower.Contains("update") || lower.Contains("upgrade") || lower.Contains("outdated")) &&
                (lower.Contains("major") || lower.Contains("minor") || lower.Contains("patch") || lower.Contains("up to date")) &&
                (lower.Contains("low risk") || lower.Contains("medium risk") || lower.Contains("high risk") || lower.Contains("critical risk") ||
                 lower.Contains("risk is ") || lower.Contains("assigned risk"));

            if (!mentionsScannerTerms)
                return false;

            return reviewResult.Dependencies.Any(d =>
                string.Equals(d.PackageName, dto.PackageName?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                claim.Contains(d.InstalledVersion, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Collects official documentation sources and their retrieved content text keyed by SourceUrl.
        /// NuGetPackageUrl (nuget.org package page) is intentionally excluded because it is a registry link,
        /// not official release documentation.
        /// </summary>
        private static Dictionary<string, RetrievedDocSource> BuildRetrievedDocSources(DependencyReviewResult reviewResult)
        {
            var officialDocs = new Dictionary<string, RetrievedDocSource>(StringComparer.OrdinalIgnoreCase);

            foreach (var dep in reviewResult.Dependencies)
            {
                if (!string.IsNullOrWhiteSpace(dep.ReleaseNotes) && !string.IsNullOrWhiteSpace(dep.ProjectUrl))
                {
                    officialDocs.TryAdd(
                        dep.ProjectUrl,
                        new RetrievedDocSource(
                            dep.PackageName,
                            dep.LatestVersion ?? string.Empty,
                            "ReleaseNotes",
                            $"{dep.PackageName} {dep.ReleaseNotes}"));
                }
            }

            foreach (var vuln in reviewResult.Vulnerabilities)
            {
                if (!string.IsNullOrWhiteSpace(vuln.AdvisoryUrl))
                {
                    officialDocs.TryAdd(
                        vuln.AdvisoryUrl,
                        new RetrievedDocSource(
                            vuln.PackageName,
                            string.Empty,
                            "NuGetAdvisory",
                            $"{vuln.PackageName} {vuln.Severity} vulnerability affecting {vuln.AffectedVersionRange}"));
                }
            }

            foreach (var history in reviewResult.ReleaseHistories)
            {
                if (!history.IsAvailable)
                    continue;

                foreach (var release in history.Releases)
                {
                    if (!release.IsTagOnly &&
                        !string.IsNullOrWhiteSpace(release.Description) &&
                        !string.IsNullOrWhiteSpace(release.SourceUrl))
                    {
                        officialDocs.TryAdd(
                            release.SourceUrl,
                            new RetrievedDocSource(
                                history.PackageId,
                                release.Tag,
                                "GitHubRelease",
                                $"{history.PackageId} {release.Title} {release.Tag}\n{release.Description}"));
                    }
                }
            }

            return officialDocs;
        }

        private static ClassifiedClaim VerifyAiClaim(
            AiClaimDto dto,
            Dictionary<string, RetrievedDocSource> retrievedDocs,
            CompatibilityAnalysisResult compatibilityAnalysis)
        {
            var candidateUrl = dto.SourceUrl?.Trim() ?? "";
            var reasoning = dto.Reasoning ?? "";
            var packageName = dto.PackageName?.Trim() ?? "";
            var claimText = dto.Claim ?? "";

            ClaimClassification classification;
            bool verified;
            string sourceUrl;
            string sourceType;
            string validationReason;

            if (TryDetectCompatibilityOverride(packageName, claimText, compatibilityAnalysis, out var deterministicStatus))
            {
                return new ClassifiedClaim
                {
                    PackageName = packageName,
                    Claim = claimText,
                    Classification = ClaimClassification.UnknownRequiresInvestigation,
                    Reasoning = reasoning,
                    ValidationReason = $"Rejected: AI cannot override deterministic compatibility finding ({deterministicStatus}) for '{packageName}'.",
                    Evidence = new ReviewEvidence
                    {
                        Claim = claimText,
                        SourceUrl = "",
                        SourceType = "CompatibilityOverrideRejected",
                        Verified = false
                    }
                };
            }

            if (string.Equals(dto.ClaimType, "DocumentationClaim", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(candidateUrl) ||
                    !retrievedDocs.TryGetValue(candidateUrl, out var docSource))
                {
                    classification = ClaimClassification.UnknownRequiresInvestigation;
                    verified = false;
                    sourceUrl = "";
                    sourceType = "UnsupportedDocumentationClaim";
                    validationReason = "Rejected: Source URL does not match any retrieved official release or advisory.";
                }
                else if (!string.IsNullOrWhiteSpace(packageName) &&
                         !string.Equals(docSource.PackageId, packageName, StringComparison.OrdinalIgnoreCase))
                {
                    classification = ClaimClassification.UnknownRequiresInvestigation;
                    verified = false;
                    sourceUrl = "";
                    sourceType = "WrongPackageSource";
                    validationReason = $"Rejected: Source URL belongs to package '{docSource.PackageId}', not '{packageName}'.";
                }
                else if (HasReleaseVersionMismatch(claimText, docSource.ReleaseTag))
                {
                    classification = ClaimClassification.UnknownRequiresInvestigation;
                    verified = false;
                    sourceUrl = "";
                    sourceType = "WrongReleaseSource";
                    validationReason = $"Rejected: Claim references a different version than retrieved release '{docSource.ReleaseTag}'.";
                }
                else if (!IsClaimSupportedByDescription(claimText, docSource.ContentText))
                {
                    classification = ClaimClassification.UnknownRequiresInvestigation;
                    verified = false;
                    sourceUrl = "";
                    sourceType = "UnsupportedDocumentationClaim";
                    validationReason = "Rejected: Retrieved release description does not contain supporting evidence for this claim.";
                }
                else
                {
                    var isExplicitBreaking = IsExplicitBreakingClaim(claimText) &&
                                             HasExplicitBreakingEvidence(docSource.ContentText);

                    classification = isExplicitBreaking
                        ? ClaimClassification.BreakingChange
                        : ClaimClassification.VerifiedByOfficialDocumentation;
                    verified = true;
                    sourceUrl = candidateUrl;
                    sourceType = docSource.SourceType;
                    validationReason = isExplicitBreaking
                        ? $"Verified breaking change against {docSource.SourceType} ({docSource.ReleaseTag}) for {docSource.PackageId}."
                        : $"Verified against {docSource.SourceType} ({docSource.ReleaseTag}) for {docSource.PackageId}.";
                }
            }
            else if (string.Equals(dto.ClaimType, "AIInference", StringComparison.OrdinalIgnoreCase))
            {
                classification = ClaimClassification.AIInference;
                verified = false;
                sourceUrl = "";
                sourceType = "AIInference";
                validationReason = "AI-inferred compatibility or upgrade risk; not verified against official release notes.";
            }
            else
            {
                classification = ClaimClassification.UnknownRequiresInvestigation;
                verified = false;
                sourceUrl = "";
                sourceType = "InsufficientEvidence";
                validationReason = "Insufficient official documentation evidence; requires release-note inspection or testing.";
            }

            return new ClassifiedClaim
            {
                PackageName = packageName,
                Claim = claimText,
                Classification = classification,
                Reasoning = reasoning,
                ValidationReason = validationReason,
                Evidence = new ReviewEvidence
                {
                    Claim = claimText,
                    SourceUrl = sourceUrl,
                    SourceType = sourceType,
                    Verified = verified
                }
            };
        }

        private static bool TryDetectCompatibilityOverride(
            string packageName,
            string claimText,
            CompatibilityAnalysisResult? compatibilityAnalysis,
            out CompatibilityStatus blockingStatus)
        {
            blockingStatus = CompatibilityStatus.Compatible;
            if (compatibilityAnalysis == null ||
                string.IsNullOrWhiteSpace(packageName) ||
                string.IsNullOrWhiteSpace(claimText))
            {
                return false;
            }

            var lower = claimText.ToLowerInvariant();
            var assertsCompatibility =
                (lower.Contains("is compatible") ||
                 lower.Contains("fully compatible") ||
                 lower.Contains("no compatibility issues") ||
                 lower.Contains("safe to upgrade")) &&
                !lower.Contains("incompatible") &&
                !lower.Contains("not compatible");

            if (!assertsCompatibility)
                return false;

            var blockingFinding = compatibilityAnalysis.Findings.FirstOrDefault(f =>
                string.Equals(f.PackageId, packageName, StringComparison.OrdinalIgnoreCase) &&
                f.CompatibilityStatus != CompatibilityStatus.Compatible);

            if (blockingFinding == null)
                return false;

            blockingStatus = blockingFinding.CompatibilityStatus;
            return true;
        }

        private static bool HasReleaseVersionMismatch(string claimText, string releaseTag)
        {
            if (string.IsNullOrWhiteSpace(releaseTag))
                return false;

            var tagVersionMatch = ClaimVersionRegex.Match(releaseTag);
            if (!tagVersionMatch.Success)
                return false;

            var tagVersion = tagVersionMatch.Groups[1].Value;
            var mentionedVersions = ClaimVersionRegex.Matches(claimText)
                .Select(m => m.Groups[1].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (mentionedVersions.Count == 0)
                return false;

            return !mentionedVersions.Contains(tagVersion, StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsExplicitBreakingClaim(string claimText)
        {
            var lower = claimText.ToLowerInvariant();
            return lower.Contains("breaking change") ||
                   lower.Contains("breaking:") ||
                   lower.Contains("[breaking]") ||
                   lower.Contains("breaking api") ||
                   lower.Contains("incompatible");
        }

        private static bool HasExplicitBreakingEvidence(string description)
        {
            var lower = description.ToLowerInvariant();
            return lower.Contains("breaking") ||
                   lower.Contains("incompatible") ||
                   lower.Contains("dropped support for") ||
                   lower.Contains("removed public api");
        }

        private static bool IsClaimSupportedByDescription(string claim, string description)
        {
            if (string.IsNullOrWhiteSpace(claim) || string.IsNullOrWhiteSpace(description))
                return false;

            // Any CVE/GHSA referenced in the claim must appear verbatim in the retrieved description.
            foreach (Match secMatch in SecurityIdRegex.Matches(claim))
            {
                if (!description.Contains(secMatch.Value, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            var claimTokens = TokenRegex.Matches(claim)
                .Select(m => m.Value)
                .Where(t => t.Length >= 3 && !StopWords.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (claimTokens.Count == 0)
                return false;

            var matchedCount = claimTokens.Count(token =>
                description.Contains(token, StringComparison.OrdinalIgnoreCase));

            var requiredMatches = claimTokens.Count == 1
                ? 1
                : Math.Max(2, (int)Math.Ceiling(claimTokens.Count * 0.4));

            return matchedCount >= requiredMatches;
        }

        private sealed record RetrievedDocSource(
            string PackageId,
            string ReleaseTag,
            string SourceType,
            string ContentText);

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
            sb.AppendLine("SCANNER FINDINGS (CONFIRMED BY SCANNER):");
            sb.AppendLine(new string('-', 80));
            AppendClaimSection(sb, result.ScannerFindings);

            sb.AppendLine();
            sb.AppendLine("AI-GENERATED CLAIMS & EVIDENCE:");
            sb.AppendLine(new string('-', 80));
            if (result.AiClaims.Count == 0)
                sb.AppendLine("No additional AI claims returned.");
            else
                AppendClaimSection(sb, result.AiClaims);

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

        private static void AppendClaimSection(StringBuilder sb, List<ClassifiedClaim> claims)
        {
            foreach (var item in claims)
            {
                var badge = item.Evidence.Verified ? "[VERIFIED]" : "[UNVERIFIED]";
                sb.AppendLine($"{badge} [{item.Classification}] ({item.PackageName}) {item.Claim}");
                if (!string.IsNullOrWhiteSpace(item.Reasoning))
                    sb.AppendLine($"   Reason: {item.Reasoning}");
                if (!string.IsNullOrWhiteSpace(item.ValidationReason))
                    sb.AppendLine($"   Validation: {item.ValidationReason}");
                if (!string.IsNullOrWhiteSpace(item.Evidence.SourceUrl))
                    sb.AppendLine($"   Source ({item.Evidence.SourceType}): {item.Evidence.SourceUrl}");
                else
                    sb.AppendLine($"   SourceType: {item.Evidence.SourceType}");
            }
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
