using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.Configuration;
using NuGetDependencyReviewer.Services.IServices;
using System.Net;

string path = @"C:\Yash\STUFF\Repos\NuGetDependencyReviewer\SampleProject\SampleProject.csproj";

var configuration = new ConfigurationBuilder()
    .AddUserSecrets<GitHubPullRequestOptions>(optional: true)
    .AddEnvironmentVariables()
    .Build();

var apiKey = configuration["GEMINI_API_KEY"] ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "";
var model = configuration["GEMINI_MODEL"] ?? Environment.GetEnvironmentVariable("GEMINI_MODEL");

var prOptions = new GitHubPullRequestOptions
{
    Owner = configuration["GitHubPullRequest:Owner"] ?? Environment.GetEnvironmentVariable("GITHUB_PR_OWNER") ?? string.Empty,
    Repository = configuration["GitHubPullRequest:Repository"] ?? Environment.GetEnvironmentVariable("GITHUB_PR_REPO") ?? string.Empty,
    PullRequestNumber = int.TryParse(
        configuration["GitHubPullRequest:PullRequestNumber"] ?? Environment.GetEnvironmentVariable("GITHUB_PR_NUMBER"),
        out var prNumber)
        ? prNumber
        : 0,
    PersonalAccessToken = configuration["GitHubPullRequest:PersonalAccessToken"] ?? Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? string.Empty,
    ApiBaseUrl = configuration["GitHubPullRequest:ApiBaseUrl"] ?? "https://api.github.com"
};

var services = new ServiceCollection();

services.AddSingleton<IConfiguration>(configuration);
services.AddSingleton(prOptions);
services.AddSingleton(new ReleaseHistoryOptions());

services.AddHttpClient<INugetPackageService, NugetPackageService>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    });

services.AddHttpClient(ReleaseHistoryService.GitHubClientName, client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd("NuGetDependencyReviewer/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
});

services.AddSingleton<IDependencyRiskAnalyzer, DependencyRiskAnalyzer>();
services.AddSingleton<IPackageEvidenceCollector, PackageEvidenceCollector>();
services.AddSingleton<IReleaseHistoryService, ReleaseHistoryService>();
services.AddSingleton<IReleaseChangeAnalyzer, ReleaseChangeAnalyzer>();
services.AddSingleton<ITargetFrameworkDetector, TargetFrameworkDetector>();
services.AddSingleton<ICompatibilityAnalysisEngine, CompatibilityAnalysisEngine>();
services.AddSingleton(new RiskAggregationPolicy());
services.AddSingleton<IDependencyRiskAggregator, DependencyRiskAggregator>();
services.AddSingleton<IUpgradePlanningEngine, UpgradePlanningEngine>();
services.AddSingleton<IGitHubPullRequestClient, GitHubPullRequestClient>();
services.AddSingleton<ICentralPackageManagementResolver, CentralPackageManagementResolver>();
services.AddSingleton<IGitHubPullRequestAnalyzer, GitHubPullRequestAnalyzer>();
services.AddSingleton<IPullRequestReviewPipeline, PullRequestReviewPipeline>();
services.AddSingleton<IPullRequestReportPrinter, PullRequestReportPrinter>();
services.AddSingleton<DependencyReviewPromptBuilder>();
services.AddSingleton(sp => new NuGetDependencyScanner(
    path,
    sp.GetRequiredService<INugetPackageService>(),
    sp.GetRequiredService<IDependencyRiskAnalyzer>(),
    sp.GetRequiredService<IPackageEvidenceCollector>(),
    sp.GetRequiredService<IReleaseHistoryService>(),
    sp.GetRequiredService<IReleaseChangeAnalyzer>(),
    sp.GetRequiredService<ITargetFrameworkDetector>(),
    sp.GetRequiredService<ICompatibilityAnalysisEngine>()));

if (!string.IsNullOrWhiteSpace(apiKey))
{
    services.AddSingleton(new GeminiOptions
    {
        ApiKey = apiKey,
        Model = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model,
        MaxOutputTokens = 4096,
        Temperature = 0.7,
        TopP = 0.9,
        TopK = 40
    });
    services.AddHttpClient<IAIDependencyReviewAgent, AIDependencyReviewAgent>();
}

using var serviceProvider = services.BuildServiceProvider();

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

if (PullRequestCliRunner.IsAnalyzePrCommand(args))
{
    var prPipeline = serviceProvider.GetRequiredService<IPullRequestReviewPipeline>();
    var prPrinter = serviceProvider.GetRequiredService<IPullRequestReportPrinter>();
    Environment.ExitCode = await PullRequestCliRunner.RunAsync(
        args,
        prOptions,
        prPipeline,
        prPrinter,
        Console.Out,
        Console.Error,
        cts.Token);
    return;
}

var scanner = serviceProvider.GetRequiredService<NuGetDependencyScanner>();

// Step 1: Review the dependencies
Console.WriteLine("🔍 Analyzing dependencies...\n");
var reviewResult = await scanner.ReviewAsync();

// Step 2: Print the results
Console.WriteLine("\n" + new string('=', 80));
Console.WriteLine("DEPENDENCY REVIEW REPORT");
Console.WriteLine(new string('=', 80) + "\n");
scanner.PrintReport(reviewResult);

var promptBuilder = serviceProvider.GetRequiredService<DependencyReviewPromptBuilder>();
var prompt = promptBuilder.BuildEvidenceAwarePrompt(reviewResult);
Console.WriteLine(prompt);

Console.WriteLine("\n" + new string('=', 80));
Console.WriteLine("AI-POWERED ANALYSIS (via Google Gemini)");
Console.WriteLine(new string('=', 80) + "\n");

EvidenceAwareReviewResult? aiReviewResult = null;
var aiAgent = serviceProvider.GetService<IAIDependencyReviewAgent>();
if (aiAgent == null)
{
    Console.WriteLine("⚠️ GEMINI_API_KEY environment variable is not set. Skipping AI analysis.");
    Console.WriteLine("Set it in PowerShell with: $env:GEMINI_API_KEY = \"AIza...\"");
}
else
{
    var geminiOptions = serviceProvider.GetRequiredService<GeminiOptions>();
    try
    {
        // Get structured evidence-aware AI analysis (single Gemini call)
        Console.WriteLine($"⏳ Waiting for AI analysis from Gemini ({geminiOptions.Model})...\n");
        aiReviewResult = await aiAgent.AnalyzeReviewWithEvidenceAsync(reviewResult);

        Console.WriteLine("✨ AI Analysis:");
        Console.WriteLine(new string('-', 80));
        Console.WriteLine(AIDependencyReviewAgent.FormatEvidenceAwareReport(aiReviewResult));
        Console.WriteLine(new string('-', 80));
    }
    catch (Exception ex)
    {
        Console.WriteLine($"❌ Error: {ex.Message}");
        Console.WriteLine("Make sure you have a valid Gemini API key and an accessible model configured.");
    }
}

// Step 3: Aggregate deterministic + AI findings into consolidated upgrade risk assessments
var riskAggregator = serviceProvider.GetRequiredService<IDependencyRiskAggregator>();
reviewResult.AggregatedRisks = riskAggregator.Aggregate(reviewResult, aiReviewResult);
scanner.PrintAggregatedRiskReport(reviewResult.AggregatedRisks);

// Step 4: Generate deterministic, validated upgrade plan (plan only; never executes upgrades)
var upgradePlanningEngine = serviceProvider.GetRequiredService<IUpgradePlanningEngine>();
reviewResult.UpgradePlan = upgradePlanningEngine.CreatePlan(path, reviewResult, aiReviewResult);
scanner.PrintUpgradePlanReport(reviewResult.UpgradePlan);

Console.WriteLine("\n" + new string('=', 80));
Console.WriteLine("✅ Analysis Complete");
Console.WriteLine(new string('=', 80));
