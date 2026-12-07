using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.Configuration;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class AIDependencyReviewAgentTests
    {
        [Fact]
        public async Task AnalyzeReviewWithEvidenceAsync_ValidatesClaimsRejectsWrongPackageWrongReleaseAndSeparatesScannerFindings()
        {
            var newtonsoftReleaseUrl = "https://github.com/JamesNK/Newtonsoft.Json/releases/tag/13.0.4";
            var serilogReleaseUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0";

            var reviewResult = new DependencyReviewResult
            {
                Dependencies = new List<NugetDependency>
                {
                    new()
                    {
                        PackageName = "Newtonsoft.Json",
                        InstalledVersion = "13.0.1",
                        LatestVersion = "13.0.4",
                        UpdateType = UpdateType.Patch,
                        Risk = DependencyRisk.Low,
                        NuGetPackageUrl = "https://www.nuget.org/packages/Newtonsoft.Json/13.0.4"
                    },
                    new()
                    {
                        PackageName = "Serilog",
                        InstalledVersion = "3.1.1",
                        LatestVersion = "4.0.0",
                        UpdateType = UpdateType.Major,
                        Risk = DependencyRisk.Medium,
                        NuGetPackageUrl = "https://www.nuget.org/packages/Serilog/4.0.0"
                    }
                },
                ReleaseHistories = new List<PackageReleaseHistory>
                {
                    new()
                    {
                        PackageId = "Newtonsoft.Json",
                        IsAvailable = true,
                        SourceType = "GitHubRelease",
                        Releases = new List<ReleaseEntry>
                        {
                            new()
                            {
                                Tag = "13.0.4",
                                Title = "13.0.4",
                                Description = "* New feature - Annotated for trim/AOT (in)compatibility\n* Fix - Fixed TimeOnly deserialization",
                                SourceUrl = newtonsoftReleaseUrl
                            }
                        }
                    },
                    new()
                    {
                        PackageId = "Serilog",
                        IsAvailable = true,
                        SourceType = "GitHubRelease",
                        Releases = new List<ReleaseEntry>
                        {
                            new()
                            {
                                Tag = "v4.0.0",
                                Title = "4.0.0",
                                Description = "* Breaking change: Dropped legacy .NET Framework 4.5 target and removed deprecated sink overloads.",
                                SourceUrl = serilogReleaseUrl
                            }
                        }
                    }
                }
            };

            var aiPayload = new
            {
                claims = new[]
                {
                    // 1. Valid documentation-backed claim
                    new
                    {
                        packageName = "Newtonsoft.Json",
                        claim = "13.0.4 added trim/AOT compatibility annotations and fixed TimeOnly deserialization.",
                        claimType = "DocumentationClaim",
                        sourceUrl = newtonsoftReleaseUrl,
                        reasoning = "Stated in 13.0.4 release notes."
                    },
                    // 2. Explicit breaking-change documentation claim
                    new
                    {
                        packageName = "Serilog",
                        claim = "Breaking change: v4.0.0 dropped legacy .NET Framework 4.5 target and removed deprecated sink overloads.",
                        claimType = "DocumentationClaim",
                        sourceUrl = serilogReleaseUrl,
                        reasoning = "Explicitly documented in v4.0.0 release notes."
                    },
                    // 3. Unsupported claim citing valid URL
                    new
                    {
                        packageName = "Newtonsoft.Json",
                        claim = "13.0.4 removed JsonConvert.SerializeObject and introduced CVE-2025-99999.",
                        claimType = "DocumentationClaim",
                        sourceUrl = newtonsoftReleaseUrl,
                        reasoning = "Claimed without evidence."
                    },
                    // 4. Claim referencing the wrong release (mentions 13.0.3 while citing 13.0.4)
                    new
                    {
                        packageName = "Newtonsoft.Json",
                        claim = "13.0.3 fixed TimeOnly deserialization.",
                        claimType = "DocumentationClaim",
                        sourceUrl = newtonsoftReleaseUrl,
                        reasoning = "Version mismatch."
                    },
                    // 5. Claim referencing the wrong package (Serilog citing Newtonsoft.Json URL)
                    new
                    {
                        packageName = "Serilog",
                        claim = "Serilog added trim/AOT compatibility annotations.",
                        claimType = "DocumentationClaim",
                        sourceUrl = newtonsoftReleaseUrl,
                        reasoning = "Cross-package citation."
                    },
                    // 6. Scanner-duplicate claim that should be filtered out of AiClaims
                    new
                    {
                        packageName = "Newtonsoft.Json",
                        claim = "Newtonsoft.Json 13.0.1 to 13.0.4 is a Patch update with Low risk.",
                        claimType = "AIInference",
                        sourceUrl = "",
                        reasoning = "Repeating scanner output."
                    },
                    // 7. Valid AIInference
                    new
                    {
                        packageName = "Newtonsoft.Json",
                        claim = "Custom JsonConverter implementations might behave slightly differently.",
                        claimType = "AIInference",
                        sourceUrl = "",
                        reasoning = "General upgrade risk."
                    },
                    // 8. Valid UnknownRequiresInvestigation
                    new
                    {
                        packageName = "Newtonsoft.Json",
                        claim = "Application runtime compatibility requires executing integration tests.",
                        claimType = "UnknownRequiresInvestigation",
                        sourceUrl = "",
                        reasoning = "Cannot verify runtime behavior statically."
                    }
                },
                upgradeStrategy = new[] { "Update Newtonsoft.Json to 13.0.4." },
                testingActivities = new[] { "Run JSON serialization tests." }
            };

            var geminiResponseJson = JsonSerializer.Serialize(new
            {
                candidates = new[]
                {
                    new
                    {
                        content = new
                        {
                            role = "model",
                            parts = new[] { new { text = JsonSerializer.Serialize(aiPayload) } }
                        }
                    }
                }
            });

            using var httpClient = new HttpClient(new StubGeminiHandler(geminiResponseJson));
            var agent = new AIDependencyReviewAgent(
                httpClient,
                new DependencyReviewPromptBuilder(),
                new GeminiOptions { ApiKey = "test-key" });

            var result = await agent.AnalyzeReviewWithEvidenceAsync(reviewResult);

            // Scanner findings are separated into ScannerFindings and not duplicated in AiClaims
            Assert.Equal(2, result.ScannerFindings.Count);
            Assert.All(result.ScannerFindings, f =>
            {
                Assert.Equal(ClaimClassification.ConfirmedByScanner, f.Classification);
                Assert.True(f.Evidence.Verified);
            });
            Assert.DoesNotContain(result.AiClaims, c => c.Claim.Contains("13.0.1 to 13.0.4 is a Patch update"));

            // Valid documentation-backed claim
            var supported = Assert.Single(result.AiClaims, c => c.Claim.Contains("trim/AOT") && c.PackageName == "Newtonsoft.Json");
            Assert.Equal(ClaimClassification.VerifiedByOfficialDocumentation, supported.Classification);
            Assert.True(supported.Evidence.Verified);
            Assert.Equal(newtonsoftReleaseUrl, supported.Evidence.SourceUrl);
            Assert.Contains("Verified", supported.ValidationReason);

            // Explicit breaking-change documentation claim
            var breaking = Assert.Single(result.AiClaims, c => c.Claim.Contains("dropped legacy .NET Framework 4.5"));
            Assert.Equal(ClaimClassification.BreakingChange, breaking.Classification);
            Assert.True(breaking.Evidence.Verified);
            Assert.Equal(serilogReleaseUrl, breaking.Evidence.SourceUrl);

            // Unsupported claim rejected with preserved original claim and validation reason
            var unsupported = Assert.Single(result.AiClaims, c => c.Claim.Contains("CVE-2025-99999"));
            Assert.Equal(ClaimClassification.UnknownRequiresInvestigation, unsupported.Classification);
            Assert.False(unsupported.Evidence.Verified);
            Assert.Equal(string.Empty, unsupported.Evidence.SourceUrl);
            Assert.Equal("UnsupportedDocumentationClaim", unsupported.Evidence.SourceType);
            Assert.Contains("Rejected", unsupported.ValidationReason);

            // Wrong release rejected
            var wrongRelease = Assert.Single(result.AiClaims, c => c.Claim.Contains("13.0.3 fixed"));
            Assert.Equal(ClaimClassification.UnknownRequiresInvestigation, wrongRelease.Classification);
            Assert.False(wrongRelease.Evidence.Verified);
            Assert.Equal("WrongReleaseSource", wrongRelease.Evidence.SourceType);
            Assert.Contains("different version", wrongRelease.ValidationReason);

            // Wrong package rejected
            var wrongPackage = Assert.Single(result.AiClaims, c => c.PackageName == "Serilog" && c.Claim.Contains("trim/AOT"));
            Assert.Equal(ClaimClassification.UnknownRequiresInvestigation, wrongPackage.Classification);
            Assert.False(wrongPackage.Evidence.Verified);
            Assert.Equal("WrongPackageSource", wrongPackage.Evidence.SourceType);
            Assert.Contains("Newtonsoft.Json", wrongPackage.ValidationReason);

            // AIInference and UnknownRequiresInvestigation kept separate and unverified
            var inference = Assert.Single(result.AiClaims, c => c.Claim.Contains("JsonConverter"));
            Assert.Equal(ClaimClassification.AIInference, inference.Classification);
            Assert.False(inference.Evidence.Verified);

            var unknown = Assert.Single(result.AiClaims, c => c.Claim.Contains("integration tests"));
            Assert.Equal(ClaimClassification.UnknownRequiresInvestigation, unknown.Classification);
            Assert.False(unknown.Evidence.Verified);
        }

        [Fact]
        public async Task AnalyzeReviewWithEvidenceAsync_RejectsAiOverrideOfDeterministicCompatibilityFinding()
        {
            var reviewResult = new DependencyReviewResult
            {
                Dependencies = new List<NugetDependency>
                {
                    new()
                    {
                        PackageName = "LegacyOnly.Pkg",
                        InstalledVersion = "1.0.0",
                        LatestVersion = "2.0.0",
                        UpdateType = UpdateType.Major,
                        Risk = DependencyRisk.Medium
                    }
                },
                CompatibilityAnalysis = new CompatibilityAnalysisResult
                {
                    TargetFrameworks = new List<string> { "net10.0" },
                    Findings = new List<CompatibilityFinding>
                    {
                        new()
                        {
                            PackageId = "LegacyOnly.Pkg",
                            InstalledVersion = "1.0.0",
                            TargetVersion = "2.0.0",
                            TargetFramework = "net10.0",
                            CompatibilityStatus = CompatibilityStatus.Incompatible,
                            FindingType = "FrameworkCompatibility",
                            Description = "Does not support net10.0"
                        }
                    }
                }
            };

            var aiPayload = new
            {
                claims = new[]
                {
                    new
                    {
                        packageName = "LegacyOnly.Pkg",
                        claim = "LegacyOnly.Pkg 2.0.0 is compatible with net10.0 and safe to upgrade.",
                        claimType = "AIInference",
                        sourceUrl = "",
                        reasoning = "Assumed compatibility."
                    }
                },
                upgradeStrategy = new[] { "Do not upgrade without framework verification." },
                testingActivities = new[] { "Verify target framework compatibility." }
            };

            var geminiResponseJson = JsonSerializer.Serialize(new
            {
                candidates = new[]
                {
                    new
                    {
                        content = new
                        {
                            role = "model",
                            parts = new[] { new { text = JsonSerializer.Serialize(aiPayload) } }
                        }
                    }
                }
            });

            using var httpClient = new HttpClient(new StubGeminiHandler(geminiResponseJson));
            var agent = new AIDependencyReviewAgent(
                httpClient,
                new DependencyReviewPromptBuilder(),
                new GeminiOptions { ApiKey = "test-key" });

            var result = await agent.AnalyzeReviewWithEvidenceAsync(reviewResult);

            var rejected = Assert.Single(result.AiClaims);
            Assert.Equal(ClaimClassification.UnknownRequiresInvestigation, rejected.Classification);
            Assert.False(rejected.Evidence.Verified);
            Assert.Equal("CompatibilityOverrideRejected", rejected.Evidence.SourceType);
            Assert.Contains("override deterministic compatibility", rejected.ValidationReason);
        }

        private sealed class StubGeminiHandler : HttpMessageHandler
        {
            private readonly string _responseJson;

            public StubGeminiHandler(string responseJson)
            {
                _responseJson = responseJson;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
