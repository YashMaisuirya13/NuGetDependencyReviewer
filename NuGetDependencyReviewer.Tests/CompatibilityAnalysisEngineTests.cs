using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using System.Collections.Generic;
using System.Xml.Linq;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class CompatibilityAnalysisEngineTests
    {
        private readonly TargetFrameworkDetector _detector = new();
        private readonly CompatibilityAnalysisEngine _engine = new();

        [Fact]
        public void DetectTargetFrameworks_ReadsSingleAndMultipleTargetFrameworks()
        {
            var singleDoc = XDocument.Parse("""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            var multiDoc = XDocument.Parse("""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net8.0; net10.0</TargetFrameworks>
                  </PropertyGroup>
                </Project>
                """);

            Assert.Equal(new[] { "net10.0" }, _detector.DetectTargetFrameworks(singleDoc));
            Assert.Equal(new[] { "net8.0", "net10.0" }, _detector.DetectTargetFrameworks(multiDoc));
        }

        [Fact]
        public void Analyze_MarksCompatible_WhenPackageSupportsSingleTargetFramework()
        {
            var deps = new List<NugetDependency>
            {
                new()
                {
                    PackageName = "Newtonsoft.Json",
                    InstalledVersion = "13.0.1",
                    LatestVersion = "13.0.4",
                    NuGetPackageUrl = "https://www.nuget.org/packages/Newtonsoft.Json/13.0.4",
                    SupportedFrameworks = new List<string> { ".NETStandard2.0", "net6.0" }
                }
            };

            var result = _engine.Analyze(new[] { "net10.0" }, deps, new List<PackageChangeAnalysis>());

            var finding = Assert.Single(result.Findings);
            Assert.Equal(CompatibilityStatus.Compatible, finding.CompatibilityStatus);
            Assert.Equal("FrameworkCompatibility", finding.FindingType);
            Assert.Equal("net10.0", finding.TargetFramework);
            Assert.Equal("High", finding.Confidence);
        }

        [Fact]
        public void Analyze_DetectsPartialCompatibility_AcrossMultipleTargetFrameworks()
        {
            var deps = new List<NugetDependency>
            {
                new()
                {
                    PackageName = "ModernOnly.Pkg",
                    InstalledVersion = "1.0.0",
                    LatestVersion = "2.0.0",
                    NuGetPackageUrl = "https://www.nuget.org/packages/ModernOnly.Pkg/2.0.0",
                    SupportedFrameworks = new List<string> { "net10.0" }
                }
            };

            var result = _engine.Analyze(new[] { "net8.0", "net10.0" }, deps, new List<PackageChangeAnalysis>());

            Assert.Contains(result.Findings, f => f.TargetFramework == "net8.0" && f.CompatibilityStatus == CompatibilityStatus.Incompatible);
            Assert.Contains(result.Findings, f => f.TargetFramework == "net10.0" && f.CompatibilityStatus == CompatibilityStatus.Compatible);
            Assert.Contains(result.Findings, f => f.FindingType == "PartialFrameworkCompatibility" && f.CompatibilityStatus == CompatibilityStatus.PotentiallyIncompatible);
        }

        [Fact]
        public void Analyze_MarksIncompatible_WhenPackageOnlySupportsLegacyFramework()
        {
            var deps = new List<NugetDependency>
            {
                new()
                {
                    PackageName = "LegacyOnly.Pkg",
                    InstalledVersion = "1.0.0",
                    LatestVersion = "1.1.0",
                    NuGetPackageUrl = "https://www.nuget.org/packages/LegacyOnly.Pkg/1.1.0",
                    SupportedFrameworks = new List<string> { "net48" }
                }
            };

            var result = _engine.Analyze(new[] { "net10.0" }, deps, new List<PackageChangeAnalysis>());

            var finding = Assert.Single(result.Findings);
            Assert.Equal(CompatibilityStatus.Incompatible, finding.CompatibilityStatus);
            Assert.Equal("FrameworkCompatibility", finding.FindingType);
            Assert.Contains("net48", finding.Description);
        }

        [Fact]
        public void Analyze_MarksUnknown_WhenPackageFrameworkMetadataIsMissing()
        {
            var deps = new List<NugetDependency>
            {
                new()
                {
                    PackageName = "NoMeta.Pkg",
                    InstalledVersion = "1.0.0",
                    LatestVersion = "1.2.0",
                    NuGetPackageUrl = "https://www.nuget.org/packages/NoMeta.Pkg/1.2.0",
                    SupportedFrameworks = new List<string>()
                }
            };

            var result = _engine.Analyze(new[] { "net10.0" }, deps, new List<PackageChangeAnalysis>());

            var finding = Assert.Single(result.Findings);
            Assert.Equal(CompatibilityStatus.Unknown, finding.CompatibilityStatus);
            Assert.Equal("MissingPackageFrameworkMetadata", finding.FindingType);
            Assert.Equal("Low", finding.Confidence);
        }

        [Fact]
        public void Analyze_MarksUnknown_WhenTargetFrameworkIsInvalidOrMissing()
        {
            var deps = new List<NugetDependency>
            {
                new()
                {
                    PackageName = "Serilog",
                    InstalledVersion = "2.12.0",
                    LatestVersion = "4.4.2",
                    SupportedFrameworks = new List<string> { "net8.0" }
                }
            };

            var invalidTfmResult = _engine.Analyze(new[] { "invalid-tfm-xyz" }, deps, new List<PackageChangeAnalysis>());
            var invalidFinding = Assert.Single(invalidTfmResult.Findings);
            Assert.Equal(CompatibilityStatus.Unknown, invalidFinding.CompatibilityStatus);
            Assert.Equal("InvalidTargetFramework", invalidFinding.FindingType);

            var missingTfmResult = _engine.Analyze(new string[0], deps, new List<PackageChangeAnalysis>());
            var missingFinding = Assert.Single(missingTfmResult.Findings);
            Assert.Equal(CompatibilityStatus.Unknown, missingFinding.CompatibilityStatus);
            Assert.Equal("MissingTargetFramework", missingFinding.FindingType);
        }

        [Fact]
        public void Analyze_SurfacesDocumentedBreakingChangesWithSourceUrl()
        {
            var releaseUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0";
            var deps = new List<NugetDependency>
            {
                new()
                {
                    PackageName = "Serilog",
                    InstalledVersion = "2.12.0",
                    LatestVersion = "4.4.2",
                    SupportedFrameworks = new List<string> { "net8.0" }
                }
            };

            var changeAnalyses = new List<PackageChangeAnalysis>
            {
                new()
                {
                    PackageId = "Serilog",
                    InstalledVersion = "2.12.0",
                    TargetVersion = "4.4.2",
                    Changes = new List<DocumentedChange>
                    {
                        new()
                        {
                            ReleaseTag = "v4.0.0",
                            Description = "Breaking change: Dropped .NET Framework 4.5 support.",
                            Category = ChangeCategory.BreakingChange,
                            SourceUrl = releaseUrl
                        }
                    }
                }
            };

            var result = _engine.Analyze(new[] { "net10.0" }, deps, changeAnalyses);

            var breaking = Assert.Single(result.Findings, f => f.FindingType == "DocumentedBreakingChange");
            Assert.Equal(CompatibilityStatus.PotentiallyIncompatible, breaking.CompatibilityStatus);
            Assert.Equal(releaseUrl, breaking.EvidenceSource);
            Assert.Equal("High", breaking.Confidence);
            Assert.Contains("v4.0.0", breaking.Description);
        }
    }
}
