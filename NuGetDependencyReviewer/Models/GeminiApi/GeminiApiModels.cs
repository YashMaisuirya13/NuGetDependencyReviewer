using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace NuGetDependencyReviewer.Models.GeminiApi
{
    /// <summary>
    /// Represents the response from Google Gemini API.
    /// </summary>
    public class GeminiGenerateContentResponse
    {
        [JsonPropertyName("candidates")]
        public List<Candidate>? Candidates { get; set; }

        [JsonPropertyName("promptFeedback")]
        public PromptFeedback? PromptFeedback { get; set; }

        [JsonPropertyName("usageMetadata")]
        public UsageMetadata? UsageMetadata { get; set; }

        public string GetContent()
        {
            if (Candidates == null || Candidates.Count == 0)
                return string.Empty;

            var firstCandidate = Candidates[0];
            if (firstCandidate.Content?.Parts == null || firstCandidate.Content.Parts.Count == 0)
                return string.Empty;

            var textParts = firstCandidate.Content.Parts
                .Where(p => p.Thought != true && !string.IsNullOrEmpty(p.Text))
                .Select(p => p.Text!);

            return string.Concat(textParts);
        }
    }

    /// <summary>
    /// Represents prompt feedback such as safety block reasons.
    /// </summary>
    public class PromptFeedback
    {
        [JsonPropertyName("blockReason")]
        public string? BlockReason { get; set; }

        [JsonPropertyName("safetyRatings")]
        public List<SafetyRating>? SafetyRatings { get; set; }
    }

    /// <summary>
    /// Represents an error response from the Google Gemini API.
    /// </summary>
    public class GeminiErrorResponse
    {
        [JsonPropertyName("error")]
        public GeminiErrorDetail? Error { get; set; }
    }

    /// <summary>
    /// Represents the error details returned by the Google Gemini API.
    /// </summary>
    public class GeminiErrorDetail
    {
        [JsonPropertyName("code")]
        public int Code { get; set; }

        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }
    }

    /// <summary>
    /// Represents a response candidate from Gemini.
    /// </summary>
    public class Candidate
    {
        [JsonPropertyName("content")]
        public Content? Content { get; set; }

        [JsonPropertyName("finishReason")]
        public string? FinishReason { get; set; }

        [JsonPropertyName("safetyRatings")]
        public List<SafetyRating>? SafetyRatings { get; set; }
    }

    /// <summary>
    /// Represents the content of a Gemini response.
    /// </summary>
    public class Content
    {
        [JsonPropertyName("parts")]
        public List<Part>? Parts { get; set; }

        [JsonPropertyName("role")]
        public string? Role { get; set; }
    }

    /// <summary>
    /// Represents a part of the response content.
    /// </summary>
    public class Part
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }

        [JsonPropertyName("thought")]
        public bool? Thought { get; set; }
    }

    /// <summary>
    /// Represents usage metadata from the API response.
    /// </summary>
    public class UsageMetadata
    {
        [JsonPropertyName("promptTokenCount")]
        public int PromptTokenCount { get; set; }

        [JsonPropertyName("candidatesTokenCount")]
        public int CandidatesTokenCount { get; set; }

        [JsonPropertyName("totalTokenCount")]
        public int TotalTokenCount { get; set; }
    }

    /// <summary>
    /// Represents safety ratings for the response.
    /// </summary>
    public class SafetyRating
    {
        [JsonPropertyName("category")]
        public string? Category { get; set; }

        [JsonPropertyName("probability")]
        public string? Probability { get; set; }
    }

    /// <summary>
    /// Represents a request to Gemini API.
    /// </summary>
    public class GeminiGenerateContentRequest
    {
        [JsonPropertyName("contents")]
        public List<GeminiContent> Contents { get; set; } = new List<GeminiContent>();

        [JsonPropertyName("generationConfig")]
        public GenerationConfig? GenerationConfig { get; set; }
    }

    /// <summary>
    /// Represents content to be sent to Gemini.
    /// </summary>
    public class GeminiContent
    {
        [JsonPropertyName("role")]
        public string Role { get; set; } = "user";

        [JsonPropertyName("parts")]
        public List<GeminiPart> Parts { get; set; } = new List<GeminiPart>();
    }

    /// <summary>
    /// Represents a part of the request content.
    /// </summary>
    public class GeminiPart
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }
    }

    /// <summary>
    /// Represents generation configuration for Gemini.
    /// </summary>
    public class GenerationConfig
    {
        [JsonPropertyName("temperature")]
        public double Temperature { get; set; }

        [JsonPropertyName("topP")]
        public double TopP { get; set; }

        [JsonPropertyName("topK")]
        public int TopK { get; set; }

        [JsonPropertyName("maxOutputTokens")]
        public int MaxOutputTokens { get; set; }

        [JsonPropertyName("candidateCount")]
        public int CandidateCount { get; set; } = 1;

        [JsonPropertyName("responseMimeType")]
        public string? ResponseMimeType { get; set; }
    }
}
