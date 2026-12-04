using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System.Net;

string path = @"C:\Yash\STUFF\Repos\NuGetDependencyReviewer\SampleProject\SampleProject.csproj";

// Pure DI composition root with a single shared HttpClient
using var handler = new HttpClientHandler
{
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
};
using var httpClient = new HttpClient(handler);

INugetPackageService packageService = new NugetPackageService(httpClient);
IDependencyRiskAnalyzer riskAnalyzer = new DependencyRiskAnalyzer();
IPackageEvidenceCollector evidenceCollector = new PackageEvidenceCollector(packageService);

var scanner = new NuGetDependencyScanner(path, packageService, riskAnalyzer, evidenceCollector);

// Step 1: Review the dependencies
Console.WriteLine("🔍 Analyzing dependencies...\n");
var reviewResult = await scanner.ReviewAsync();

// Step 2: Print the results
Console.WriteLine("\n" + new string('=', 80));
Console.WriteLine("DEPENDENCY REVIEW REPORT");
Console.WriteLine(new string('=', 80) + "\n");
scanner.PrintReport(reviewResult);

// Step 3: Generate and print the AI prompt
Console.WriteLine("\n" + new string('=', 80));
Console.WriteLine("AI DEPENDENCY REVIEW PROMPT");
Console.WriteLine(new string('=', 80) + "\n");

var promptBuilder = new DependencyReviewPromptBuilder();
var prompt = promptBuilder.BuildEvidenceAwarePrompt(reviewResult);
Console.WriteLine(prompt);

Console.WriteLine("\n" + new string('=', 80));
Console.WriteLine("AI-POWERED ANALYSIS (via Google Gemini)");
Console.WriteLine(new string('=', 80) + "\n");

// Configure Gemini options from environment variables
var apiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
if (string.IsNullOrWhiteSpace(apiKey))
{
    Console.WriteLine("⚠️ GEMINI_API_KEY environment variable is not set. Skipping AI analysis.");
    Console.WriteLine("Set it in PowerShell with: $env:GEMINI_API_KEY = \"AIza...\"");
}
else
{
    var model = Environment.GetEnvironmentVariable("GEMINI_MODEL");
    var geminiOptions = new GeminiOptions
    {
        ApiKey = apiKey,
        Model = string.IsNullOrWhiteSpace(model) ? "gemini-3.5-flash" : model,
        MaxOutputTokens = 4096,
        Temperature = 0.7,
        TopP = 0.9,
        TopK = 40
    };

    // Create AI agent (reusing shared HttpClient)
    var aiAgent = new AIDependencyReviewAgent(httpClient, promptBuilder, geminiOptions);

    try
    {
        // Get AI analysis
        Console.WriteLine($"⏳ Waiting for AI analysis from Gemini ({geminiOptions.Model})...\n");
        var aiAnalysis = await aiAgent.AnalyzeReviewResultAsync(reviewResult);

        Console.WriteLine("✨ AI Analysis:");
        Console.WriteLine(new string('-', 80));
        Console.WriteLine(aiAnalysis);
        Console.WriteLine(new string('-', 80));
    }
    catch (Exception ex)
    {
        Console.WriteLine($"❌ Error: {ex.Message}");
        Console.WriteLine("Make sure you have a valid Gemini API key and an accessible model configured.");
    }
}


Console.WriteLine("\n" + new string('=', 80));
Console.WriteLine("✅ Analysis Complete");
Console.WriteLine(new string('=', 80));