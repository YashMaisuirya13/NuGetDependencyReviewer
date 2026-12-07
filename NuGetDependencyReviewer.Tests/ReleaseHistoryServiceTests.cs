using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.Configuration;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class ReleaseHistoryServiceTests
    {
        [Fact]
        public async Task GetReleaseHistoryAsync_ReturnsRelevantReleases_WhenGitHubReleasesExist()
        {
            var releasesJson = """
                [
                  {
                    "tag_name": "v4.4.2",
                    "name": "Serilog 4.4.2",
                    "body": "Improved async channel performance.",
                    "published_at": "2026-01-15T10:00:00Z",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/v4.4.2",
                    "draft": false,
                    "prerelease": false
                  },
                  {
                    "tag_name": "v2.12.0",
                    "name": "Serilog 2.12.0",
                    "body": "Baseline installed release.",
                    "published_at": "2022-09-01T10:00:00Z",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/v2.12.0",
                    "draft": false,
                    "prerelease": false
                  },
                  {
                    "tag_name": "v1.5.0",
                    "name": "Serilog 1.5.0",
                    "body": "Older release outside range.",
                    "published_at": "2015-01-01T10:00:00Z",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/v1.5.0",
                    "draft": false,
                    "prerelease": false
                  }
                ]
                """;

            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/serilog/serilog/releases?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, releasesJson)
            });

            var service = new ReleaseHistoryService(factory);

            var history = await service.GetReleaseHistoryAsync(
                "Serilog",
                "https://github.com/serilog/serilog.git",
                "2.12.0",
                "4.4.2");

            Assert.True(history.IsAvailable);
            Assert.Equal("GitHubRelease", history.SourceType);
            Assert.Equal("https://github.com/serilog/serilog.git", history.RepositoryUrl);
            Assert.Equal(2, history.Releases.Count);

            Assert.Equal("Serilog 4.4.2", history.Releases[0].Title);
            Assert.Equal("v4.4.2", history.Releases[0].Tag);
            Assert.Equal("Improved async channel performance.", history.Releases[0].Description);
            Assert.NotNull(history.Releases[0].PublishedAt);
            Assert.Equal("https://github.com/serilog/serilog/releases/tag/v4.4.2", history.Releases[0].SourceUrl);
            Assert.False(history.Releases[0].IsTagOnly);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_FallsBackToTags_WhenNoGitHubReleasesExist()
        {
            var tagsJson = """
                [
                  { "name": "v13.0.4" },
                  { "name": "v13.0.1" }
                ]
                """;

            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/JamesNK/Newtonsoft.Json/releases?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, "[]"),
                ["https://api.github.com/repos/JamesNK/Newtonsoft.Json/tags?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, tagsJson)
            });

            var service = new ReleaseHistoryService(factory);

            var history = await service.GetReleaseHistoryAsync(
                "Newtonsoft.Json",
                "https://github.com/JamesNK/Newtonsoft.Json",
                "13.0.1",
                "13.0.4");

            Assert.True(history.IsAvailable);
            Assert.Equal("GitHubTag", history.SourceType);
            Assert.Equal(2, history.Releases.Count);
            Assert.True(history.Releases[0].IsTagOnly);
            Assert.Null(history.Releases[0].Description);
            Assert.Null(history.Releases[0].PublishedAt);
            Assert.Equal("https://github.com/JamesNK/Newtonsoft.Json/releases/tag/v13.0.4", history.Releases[0].SourceUrl);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_MarksUnavailable_WhenBothReleasesAndTagsAreEmpty()
        {
            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/owner/empty-repo/releases?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, "[]"),
                ["https://api.github.com/repos/owner/empty-repo/tags?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, "[]")
            });

            var service = new ReleaseHistoryService(factory);

            var history = await service.GetReleaseHistoryAsync(
                "EmptyPkg",
                "https://github.com/owner/empty-repo",
                "1.0.0",
                "2.0.0");

            Assert.False(history.IsAvailable);
            Assert.Equal("Unavailable", history.SourceType);
            Assert.Contains("No GitHub releases or tags", history.UnavailableReason);
            Assert.Empty(history.Releases);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_HandlesHttp404Gracefully()
        {
            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/owner/missing-repo/releases?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.NotFound, "{\"message\":\"Not Found\"}")
            });

            var service = new ReleaseHistoryService(factory);

            var history = await service.GetReleaseHistoryAsync(
                "MissingPkg",
                "https://github.com/owner/missing-repo",
                "1.0.0",
                "2.0.0");

            Assert.False(history.IsAvailable);
            Assert.Equal("Unavailable", history.SourceType);
            Assert.Contains("404", history.UnavailableReason);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_HandlesRateLimitingGracefully()
        {
            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/owner/rate-limited/releases?per_page=100"] = () =>
                {
                    var resp = JsonResponse(HttpStatusCode.Forbidden, "{\"message\":\"API rate limit exceeded\"}");
                    resp.Headers.Add("X-RateLimit-Remaining", "0");
                    return resp;
                }
            });

            var service = new ReleaseHistoryService(factory);

            var history = await service.GetReleaseHistoryAsync(
                "RateLimitedPkg",
                "https://github.com/owner/rate-limited",
                "1.0.0",
                "2.0.0");

            Assert.False(history.IsAvailable);
            Assert.Equal("Unavailable", history.SourceType);
            Assert.Contains("rate limit", history.UnavailableReason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_HandlesMalformedJsonGracefully()
        {
            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/owner/bad-json/releases?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, "{ not valid json")
            });

            var service = new ReleaseHistoryService(factory);

            var history = await service.GetReleaseHistoryAsync(
                "BadJsonPkg",
                "https://github.com/owner/bad-json",
                "1.0.0",
                "2.0.0");

            Assert.False(history.IsAvailable);
            Assert.Equal("Unavailable", history.SourceType);
            Assert.Contains("Malformed", history.UnavailableReason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_IncludesSerilogCoreAndExcludesSinkReleases()
        {
            var releasesJson = """
                [
                  {
                    "tag_name": "v4.4.2",
                    "name": "Serilog 4.4.2",
                    "body": "Core release.",
                    "published_at": "2026-01-15T10:00:00Z",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/v4.4.2",
                    "draft": false
                  },
                  {
                    "tag_name": "Serilog.Sinks.Debug-3.0.0",
                    "name": "Serilog.Sinks.Debug 3.0.0",
                    "body": "Debug sink release.",
                    "published_at": "2025-05-01T10:00:00Z",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/Serilog.Sinks.Debug-3.0.0",
                    "draft": false
                  },
                  {
                    "tag_name": "Serilog.Formatting.Compact-3.0.0",
                    "name": "Serilog.Formatting.Compact 3.0.0",
                    "body": "Compact formatter release.",
                    "published_at": "2025-04-01T10:00:00Z",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/Serilog.Formatting.Compact-3.0.0",
                    "draft": false
                  }
                ]
                """;

            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/serilog/serilog/releases?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, releasesJson)
            });

            var service = new ReleaseHistoryService(factory);
            var history = await service.GetReleaseHistoryAsync(
                "Serilog",
                "https://github.com/serilog/serilog",
                "2.12.0",
                "4.4.2");

            Assert.True(history.IsAvailable);
            Assert.Single(history.Releases);
            Assert.Equal("v4.4.2", history.Releases[0].Tag);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_SupportsMultipleTagFormatsAndCustomPrefixes()
        {
            var releasesJson = """
                [
                  {
                    "tag_name": "Serilog-4.0.0",
                    "name": "4.0.0",
                    "body": "Major release.",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/Serilog-4.0.0",
                    "draft": false
                  },
                  {
                    "tag_name": "Serilog/4.1.0",
                    "name": "4.1.0",
                    "body": "Minor release.",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/Serilog/4.1.0",
                    "draft": false
                  },
                  {
                    "tag_name": "core-v4.2.0",
                    "name": "4.2.0",
                    "body": "Custom prefixed release.",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/core-v4.2.0",
                    "draft": false
                  },
                  {
                    "tag_name": "v4.4.2",
                    "name": "4.4.2",
                    "body": "Latest release.",
                    "html_url": "https://github.com/serilog/serilog/releases/tag/v4.4.2",
                    "draft": false
                  }
                ]
                """;

            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/serilog/serilog/releases?per_page=100"] =
                    () => JsonResponse(HttpStatusCode.OK, releasesJson)
            });

            var options = new ReleaseHistoryOptions
            {
                PackageTagPrefixes =
                {
                    ["Serilog"] = new[] { "core-" }
                }
            };

            var service = new ReleaseHistoryService(factory, options);
            var history = await service.GetReleaseHistoryAsync(
                "Serilog",
                "https://github.com/serilog/serilog",
                "2.12.0",
                "4.4.2");

            Assert.True(history.IsAvailable);
            Assert.Equal(4, history.Releases.Count);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_ExhaustsPagination_AndMarksComplete()
        {
            var page1Json = """
                [
                  {
                    "tag_name": "v2.0.0",
                    "name": "2.0.0",
                    "body": "Latest release.",
                    "html_url": "https://github.com/owner/paginated/releases/tag/v2.0.0",
                    "draft": false
                  }
                ]
                """;

            var page2Json = """
                [
                  {
                    "tag_name": "v1.1.0",
                    "name": "1.1.0",
                    "body": "Intermediate release on page 2.",
                    "html_url": "https://github.com/owner/paginated/releases/tag/v1.1.0",
                    "draft": false
                  }
                ]
                """;

            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/owner/paginated/releases?per_page=100"] = () =>
                {
                    var resp = JsonResponse(HttpStatusCode.OK, page1Json);
                    resp.Headers.Add("Link", "<https://api.github.com/repos/owner/paginated/releases?per_page=100&page=2>; rel=\"next\"");
                    return resp;
                },
                ["https://api.github.com/repos/owner/paginated/releases?per_page=100&page=2"] =
                    () => JsonResponse(HttpStatusCode.OK, page2Json)
            });

            var service = new ReleaseHistoryService(factory);
            var history = await service.GetReleaseHistoryAsync(
                "PaginatedPkg",
                "https://github.com/owner/paginated",
                "1.0.0",
                "2.0.0");

            Assert.True(history.IsAvailable);
            Assert.True(history.IsPaginationExhausted);
            Assert.Equal(2, history.Releases.Count);

            var analyzer = new ReleaseChangeAnalyzer();
            var analysis = analyzer.Analyze("PaginatedPkg", "1.0.0", "2.0.0", history);
            Assert.True(analysis.Coverage.IsCoverageComplete);
            Assert.Equal("Complete", analysis.Coverage.CoverageStatus);
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_MarksPaginationIncomplete_WhenSubsequentPageFails()
        {
            var page1Json = """
                [
                  {
                    "tag_name": "v2.0.0",
                    "name": "2.0.0",
                    "body": "Latest release.",
                    "html_url": "https://github.com/owner/partial-page/releases/tag/v2.0.0",
                    "draft": false
                  }
                ]
                """;

            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>
            {
                ["https://api.github.com/repos/owner/partial-page/releases?per_page=100"] = () =>
                {
                    var resp = JsonResponse(HttpStatusCode.OK, page1Json);
                    resp.Headers.Add("Link", "<https://api.github.com/repos/owner/partial-page/releases?per_page=100&page=2>; rel=\"next\"");
                    return resp;
                },
                ["https://api.github.com/repos/owner/partial-page/releases?per_page=100&page=2"] =
                    () => JsonResponse(HttpStatusCode.TooManyRequests, "{}")
            });

            var service = new ReleaseHistoryService(factory);
            var history = await service.GetReleaseHistoryAsync(
                "PartialPagePkg",
                "https://github.com/owner/partial-page",
                "1.0.0",
                "2.0.0");

            Assert.True(history.IsAvailable);
            Assert.False(history.IsPaginationExhausted);

            var analyzer = new ReleaseChangeAnalyzer();
            var analysis = analyzer.Analyze("PartialPagePkg", "1.0.0", "2.0.0", history);
            Assert.False(analysis.Coverage.IsCoverageComplete);
            Assert.Equal("Partial", analysis.Coverage.CoverageStatus);
            Assert.Contains(analysis.Coverage.MissingVersionInformation, m => m.Contains("pagination"));
        }

        [Fact]
        public async Task GetReleaseHistoryAsync_HandlesMissingRepositoryUrlGracefully()
        {
            var factory = CreateFactory(new Dictionary<string, Func<HttpResponseMessage>>());
            var service = new ReleaseHistoryService(factory);

            var history = await service.GetReleaseHistoryAsync("NoRepoPkg", null, "1.0.0", "2.0.0");

            Assert.False(history.IsAvailable);
            Assert.Equal("Unavailable", history.SourceType);
            Assert.Contains("missing", history.UnavailableReason, StringComparison.OrdinalIgnoreCase);
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string content)
        {
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
        }

        private static IHttpClientFactory CreateFactory(Dictionary<string, Func<HttpResponseMessage>> routes)
        {
            return new StubHttpClientFactory(new StubHttpMessageHandler(routes));
        }

        private sealed class StubHttpClientFactory : IHttpClientFactory
        {
            private readonly HttpMessageHandler _handler;

            public StubHttpClientFactory(HttpMessageHandler handler)
            {
                _handler = handler;
            }

            public HttpClient CreateClient(string name) => new HttpClient(_handler, disposeHandler: false);
        }

        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly Dictionary<string, Func<HttpResponseMessage>> _routes;

            public StubHttpMessageHandler(Dictionary<string, Func<HttpResponseMessage>> routes)
            {
                _routes = new Dictionary<string, Func<HttpResponseMessage>>(routes, StringComparer.OrdinalIgnoreCase);
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = request.RequestUri?.ToString() ?? string.Empty;
                if (_routes.TryGetValue(url, out var factory))
                {
                    return Task.FromResult(factory());
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }
    }
}
