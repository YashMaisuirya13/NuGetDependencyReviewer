using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.Configuration;

string path = @"C:\Yash\STUFF\Repos\NuGetDependencyReviewer\SampleProject\SampleProject.csproj";
var scanner = new NuGetDependencyScanner(path);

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
var prompt = promptBuilder.BuildPrompt(reviewResult);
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

    // Create HTTP client for Gemini API
    using var httpClient = new HttpClient();

    // Create AI agent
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