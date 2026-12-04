using System;

namespace NuGetDependencyReviewer.Services.Configuration
{
    /// <summary>
    /// Configuration options for Google Gemini API integration.
    /// </summary>
    public class GeminiOptions
    {
        /// <summary>
        /// Google Gemini API key.
        /// Get your API key from: https://aistudio.google.com/
        /// </summary>
        public string ApiKey { get; set; } = string.Empty;

        /// <summary>
        /// The Gemini model to use for analysis.
        /// Valid models: gemini-3.5-flash, gemini-3.5-pro, etc.
        /// </summary>
        public string Model { get; set; } = "gemini-3.5-flash";

        /// <summary>
        /// Base URL for Gemini API.
        /// </summary>
        public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";

        /// <summary>
        /// Maximum tokens in the response.
        /// </summary>
        public int MaxOutputTokens { get; set; } = 4096;

        /// <summary>
        /// Temperature for response generation (0-2).
        /// Higher values = more creative, lower values = more deterministic.
        /// </summary>
        public double Temperature { get; set; } = 0.7;

        /// <summary>
        /// Top-p sampling parameter (0-1).
        /// </summary>
        public double TopP { get; set; } = 0.9;

        /// <summary>
        /// Top-k sampling parameter.
        /// </summary>
        public int TopK { get; set; } = 40;

        /// <summary>
        /// Timeout for API requests in seconds.
        /// </summary>
        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>
        /// Validates the configuration.
        /// </summary>
        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(ApiKey))
                throw new InvalidOperationException("GeminiOptions.ApiKey is required");

            if (string.IsNullOrWhiteSpace(Model))
                throw new InvalidOperationException("GeminiOptions.Model is required");

            if (string.IsNullOrWhiteSpace(BaseUrl))
                throw new InvalidOperationException("GeminiOptions.BaseUrl is required");

            if (MaxOutputTokens <= 0)
                throw new InvalidOperationException("GeminiOptions.MaxOutputTokens must be greater than 0");

            if (Temperature < 0 || Temperature > 2)
                throw new InvalidOperationException("GeminiOptions.Temperature must be between 0 and 2");

            if (TopP <= 0 || TopP > 1)
                throw new InvalidOperationException("GeminiOptions.TopP must be between 0 and 1");

            if (TopK <= 0)
                throw new InvalidOperationException("GeminiOptions.TopK must be greater than 0");

            if (TimeoutSeconds <= 0)
                throw new InvalidOperationException("GeminiOptions.TimeoutSeconds must be greater than 0");
        }
    }
}
