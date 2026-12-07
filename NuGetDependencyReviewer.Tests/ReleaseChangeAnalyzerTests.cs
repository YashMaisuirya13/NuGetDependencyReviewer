using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using System;
using System.Collections.Generic;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class ReleaseChangeAnalyzerTests
    {
        private readonly ReleaseChangeAnalyzer _analyzer = new();

        [Fact]
        public void Analyze_FiltersVersionBoundariesAndSortsAscendingSemVer()
        {
            var history = new PackageReleaseHistory
            {
                PackageId = "Serilog",
                IsAvailable = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v5.0.0",
                        Title = "5.0.0",
                        Description = "* New feature - Future release above target.",
                        SourceUrl = "https://github.com/serilog/serilog/releases/tag/v5.0.0"
                    },
                    new()
                    {
                        Tag = "v4.4.2",
                        Title = "4.4.2",
                        Description = "* Fix - Final target fix.",
                        SourceUrl = "https://github.com/serilog/serilog/releases/tag/v4.4.2"
                    },
                    new()
                    {
                        Tag = "v4.0.0-preview.1",
                        Title = "4.0.0-preview.1",
                        Description = "* New feature - Preview channel.",
                        SourceUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0-preview.1"
                    },
                    new()
                    {
                        Tag = "v4.0.0",
                        Title = "4.0.0",
                        Description = "* Breaking change: Dropped legacy sink API.",
                        SourceUrl = "https://github.com/serilog/serilog/releases/tag/v4.0.0"
                    },
                    new()
                    {
                        Tag = "v3.12.0",
                        Title = "3.12.0",
                        Description = "* New feature - Installed version should be excluded.",
                        SourceUrl = "https://github.com/serilog/serilog/releases/tag/v3.12.0"
                    },
                    new()
                    {
                        Tag = "v3.10.0",
                        Title = "3.10.0",
                        Description = "* Fix - Older version should be excluded.",
                        SourceUrl = "https://github.com/serilog/serilog/releases/tag/v3.10.0"
                    }
                }
            };

            var result = _analyzer.Analyze("Serilog", "3.12.0", "4.4.2", history);

            Assert.Equal("Available", result.EvidenceStatus);
            Assert.True(result.Coverage.IsCoverageComplete);
            Assert.Equal(3, result.ReleasesAnalyzed);
            Assert.Equal(new[] { "v4.0.0-preview.1", "v4.0.0", "v4.4.2" },
                result.AnalyzedReleases.ConvertAll(r => r.Tag));
            Assert.Equal(3, result.Changes.Count);
        }

        [Fact]
        public void Analyze_CategorizesChangesAndPreservesSourceUrl()
        {
            var releaseUrl = "https://github.com/example/pkg/releases/tag/v2.0.0";
            var history = new PackageReleaseHistory
            {
                PackageId = "Example.Pkg",
                IsAvailable = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v2.0.0",
                        Title = "2.0.0",
                        SourceUrl = releaseUrl,
                        Description = """
                            * New feature - Added streaming JSON support
                            * Fix - Fixed null reference in parser
                            * Reduced memory allocation in hot path
                            * Breaking change: Removed legacy XML serializer
                            * Fixed CVE-2025-12345 vulnerability in header parsing
                            * Change - Updated internal helper naming
                            """
                    }
                }
            };

            var result = _analyzer.Analyze("Example.Pkg", "1.0.0", "2.0.0", history);

            Assert.Equal("Available", result.EvidenceStatus);
            Assert.Equal(6, result.Changes.Count);
            Assert.Equal(ChangeCategory.NewFeature, result.Changes[0].Category);
            Assert.Equal(ChangeCategory.BugFix, result.Changes[1].Category);
            Assert.Equal(ChangeCategory.Performance, result.Changes[2].Category);
            Assert.Equal(ChangeCategory.BreakingChange, result.Changes[3].Category);
            Assert.Equal(ChangeCategory.Security, result.Changes[4].Category);
            Assert.Equal(ChangeCategory.Other, result.Changes[5].Category);

            Assert.All(result.Changes, c => Assert.Equal(releaseUrl, c.SourceUrl));
        }

        [Fact]
        public void Analyze_DoesNotClassifyAsBreakingOrSecurityWithoutExplicitEvidence()
        {
            var history = new PackageReleaseHistory
            {
                PackageId = "Example.Pkg",
                IsAvailable = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v1.1.0",
                        Title = "1.1.0",
                        SourceUrl = "https://github.com/example/pkg/releases/tag/v1.1.0",
                        Description = """
                            * Change - Avoid LINQ expression trees in reflection
                            * Updated token formatting for readability
                            """
                    }
                }
            };

            var result = _analyzer.Analyze("Example.Pkg", "1.0.0", "1.1.0", history);

            Assert.Equal(2, result.Changes.Count);
            Assert.DoesNotContain(result.Changes, c => c.Category == ChangeCategory.BreakingChange);
            Assert.DoesNotContain(result.Changes, c => c.Category == ChangeCategory.Security);
        }

        [Fact]
        public void Analyze_HandlesUnavailableAndTagOnlyHistoriesWithoutInventingNotes()
        {
            var unavailable = _analyzer.Analyze(
                "MissingPkg",
                "1.0.0",
                "2.0.0",
                new PackageReleaseHistory
                {
                    PackageId = "MissingPkg",
                    IsAvailable = false,
                    UnavailableReason = "GitHub repository not found (HTTP 404)."
                });

            Assert.Equal("Unavailable", unavailable.EvidenceStatus);
            Assert.Equal(0, unavailable.ReleasesAnalyzed);
            Assert.Empty(unavailable.Changes);

            var tagOnly = _analyzer.Analyze(
                "TagOnlyPkg",
                "1.0.0",
                "2.0.0",
                new PackageReleaseHistory
                {
                    PackageId = "TagOnlyPkg",
                    IsAvailable = true,
                    SourceType = "GitHubTag",
                    Releases = new List<ReleaseEntry>
                    {
                        new()
                        {
                            Tag = "v2.0.0",
                            Title = "v2.0.0",
                            IsTagOnly = true,
                            Description = null,
                            SourceUrl = "https://github.com/example/tagonly/releases/tag/v2.0.0"
                        }
                    }
                });

            Assert.Equal("Incomplete", tagOnly.EvidenceStatus);
            Assert.Equal(1, tagOnly.ReleasesAnalyzed);
            Assert.Empty(tagOnly.Changes);
        }

        [Fact]
        public void Analyze_MarksPartial_WhenTargetVersionReleaseIsMissing()
        {
            var history = new PackageReleaseHistory
            {
                PackageId = "PartialPkg",
                IsAvailable = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v1.1.0",
                        Title = "1.1.0",
                        Description = "* Fix - Minor patch.",
                        SourceUrl = "https://github.com/example/partial/releases/tag/v1.1.0"
                    }
                }
            };

            var result = _analyzer.Analyze("PartialPkg", "1.0.0", "1.2.0", history);

            Assert.Equal("Partial", result.EvidenceStatus);
            Assert.Equal("Partial", result.Coverage.CoverageStatus);
            Assert.False(result.Coverage.IsCoverageComplete);
            Assert.Equal(1, result.Coverage.RetrievedReleaseCount);
            Assert.Contains(result.Coverage.MissingVersionInformation, m => m.Contains("1.2.0"));
            Assert.Single(result.Changes);
        }

        [Fact]
        public void Analyze_MarksCoverageIncomplete_WhenReleaseDescriptionsAreMissing()
        {
            var history = new PackageReleaseHistory
            {
                PackageId = "NoDescPkg",
                IsAvailable = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v1.1.0",
                        Title = "1.1.0",
                        Description = "",
                        SourceUrl = "https://github.com/example/nodesc/releases/tag/v1.1.0"
                    }
                }
            };

            var result = _analyzer.Analyze("NoDescPkg", "1.0.0", "1.1.0", history);

            Assert.Equal("Partial", result.Coverage.CoverageStatus);
            Assert.False(result.Coverage.IsCoverageComplete);
            Assert.Contains(result.Coverage.MissingVersionInformation, m => m.Contains("missing or empty descriptions"));
        }

        [Fact]
        public void Analyze_MarksCoverageIncomplete_WhenMajorBoundaryHistoryIsMissing()
        {
            var history = new PackageReleaseHistory
            {
                PackageId = "Serilog",
                IsAvailable = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v4.4.2",
                        Title = "4.4.2",
                        Description = "* Fix - Minor bug fix.",
                        SourceUrl = "https://github.com/serilog/serilog/releases/tag/v4.4.2"
                    }
                }
            };

            var result = _analyzer.Analyze("Serilog", "2.12.0", "4.4.2", history);

            Assert.False(result.Coverage.IsCoverageComplete);
            Assert.Equal("Partial", result.Coverage.CoverageStatus);
            Assert.Contains(result.Coverage.MissingVersionInformation, m => m.Contains("3.x"));
        }

        [Fact]
        public void Analyze_RetainsOriginalReleaseDescriptionAndAvoidsFalseBreakingClassification()
        {
            var rawBody = """
                * Change - Avoid LINQ expression trees in reflection
                * Breaking change: Dropped legacy XML config support
                """;

            var history = new PackageReleaseHistory
            {
                PackageId = "Example.Pkg",
                IsAvailable = true,
                IsPaginationExhausted = true,
                SourceType = "GitHubRelease",
                Releases = new List<ReleaseEntry>
                {
                    new()
                    {
                        Tag = "v2.0.0",
                        Title = "2.0.0",
                        Description = rawBody,
                        SourceUrl = "https://github.com/example/pkg/releases/tag/v2.0.0"
                    }
                }
            };

            var result = _analyzer.Analyze("Example.Pkg", "1.0.0", "2.0.0", history);

            Assert.Equal(2, result.Changes.Count);
            Assert.Equal(ChangeCategory.Other, result.Changes[0].Category);
            Assert.Equal(ChangeCategory.BreakingChange, result.Changes[1].Category);
            Assert.All(result.Changes, c => Assert.Equal(rawBody, c.OriginalReleaseDescription));
        }
    }
}
