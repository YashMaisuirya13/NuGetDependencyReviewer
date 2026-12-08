using NuGetDependencyReviewer.Models.Enums;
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
    public class GitHubPullRequestClientTests
    {
        [Fact]
        public async Task GetPullRequestAsync_ReturnsPullRequestMetadata()
        {
            var prJson = """
                {
                  "number": 42,
                  "title": "Bump Serilog and Newtonsoft.Json",
                  "html_url": "https://github.com/myorg/myrepo/pull/42",
                  "head": { "ref": "deps/bump", "sha": "head123" },
                  "base": { "ref": "main", "sha": "base456" }
                }
                """;

            var client = CreateClient(new StubHandler((_, _) => JsonResponse(HttpStatusCode.OK, prJson)));

            var pr = await client.GetPullRequestAsync("myorg", "myrepo", 42);

            Assert.Equal(42, pr.Number);
            Assert.Equal("Bump Serilog and Newtonsoft.Json", pr.Title);
            Assert.Equal("deps/bump", pr.SourceBranch);
            Assert.Equal("main", pr.TargetBranch);
            Assert.Equal("head123", pr.HeadCommitSha);
            Assert.Equal("base456", pr.BaseCommitSha);
        }

        [Fact]
        public async Task GetPullRequestFilesAsync_FollowsPaginationAndMapsStatuses()
        {
            var page1 = """
                [
                  { "filename": "src/App/App.csproj", "status": "modified" },
                  { "filename": "src/New/New.csproj", "status": "added" }
                ]
                """;
            var page2 = """
                [
                  { "filename": "src/Old/Old.csproj", "status": "removed" },
                  { "filename": "src/Renamed/NewName.csproj", "previous_filename": "src/Renamed/OldName.csproj", "status": "renamed" }
                ]
                """;

            var handler = new StubHandler((req, _) =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("page=2"))
                    return JsonResponse(HttpStatusCode.OK, page2);

                var resp = JsonResponse(HttpStatusCode.OK, page1);
                resp.Headers.Add("Link", "<https://api.github.com/repos/myorg/myrepo/pulls/42/files?per_page=100&page=2>; rel=\"next\"");
                return resp;
            });

            var client = CreateClient(handler);

            var result = await client.GetPullRequestFilesAsync("myorg", "myrepo", 42);

            Assert.True(result.IsPaginationComplete);
            Assert.Equal(4, result.Files.Count);
            Assert.Equal(PullRequestFileChangeType.Modified, result.Files[0].ChangeType);
            Assert.Equal(PullRequestFileChangeType.Added, result.Files[1].ChangeType);
            Assert.Equal(PullRequestFileChangeType.Deleted, result.Files[2].ChangeType);
            Assert.Equal(PullRequestFileChangeType.Renamed, result.Files[3].ChangeType);
            Assert.Equal("src/Renamed/OldName.csproj", result.Files[3].PreviousFileName);
        }

        [Fact]
        public async Task GetPullRequestFilesAsync_MarksPaginationIncomplete_WhenMaxPagesReached()
        {
            var page1 = """[{ "filename": "src/App/App.csproj", "status": "modified" }]""";

            var handler = new StubHandler((_, _) =>
            {
                var resp = JsonResponse(HttpStatusCode.OK, page1);
                resp.Headers.Add("Link", "<https://api.github.com/repos/myorg/myrepo/pulls/42/files?per_page=100&page=2>; rel=\"next\"");
                return resp;
            });

            var options = new GitHubPullRequestOptions { MaxFilePages = 1, RetryDelayMilliseconds = 0 };
            var client = CreateClient(handler, options);

            var result = await client.GetPullRequestFilesAsync("myorg", "myrepo", 42);

            Assert.False(result.IsPaginationComplete);
            Assert.Single(result.Files);
        }

        [Fact]
        public async Task GetFileContentAsync_ReturnsNullOn404_AndDecodesBase64WhenJsonReturned()
        {
            var expectedXml = "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>";
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(expectedXml));
            var jsonContent = $$"""
                {
                  "content": "{{encoded}}",
                  "encoding": "base64"
                }
                """;

            var handler = new StubHandler((req, _) =>
            {
                if (req.RequestUri!.ToString().Contains("Missing.csproj"))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                return JsonResponse(HttpStatusCode.OK, jsonContent);
            });

            var client = CreateClient(handler);

            var missing = await client.GetFileContentAsync("myorg", "myrepo", "Missing.csproj", "head123");
            var found = await client.GetFileContentAsync("myorg", "myrepo", "App.csproj", "head123");

            Assert.Null(missing);
            Assert.Equal(expectedXml, found);
        }

        [Fact]
        public async Task GetPullRequestAsync_ThrowsAuthenticationException_AndRedactsTokenOn401()
        {
            const string secretToken = "ghp_super_secret_token_12345";
            var handler = new StubHandler((_, _) =>
                JsonResponse(HttpStatusCode.Unauthorized, $"{{\"message\":\"Bad credentials for {secretToken}\"}}"));

            var options = new GitHubPullRequestOptions
            {
                PersonalAccessToken = secretToken,
                RetryDelayMilliseconds = 0
            };
            var client = CreateClient(handler, options);

            var ex = await Assert.ThrowsAsync<GitHubAuthenticationException>(() =>
                client.GetPullRequestAsync("myorg", "myrepo", 42));

            Assert.DoesNotContain(secretToken, ex.Message);
            Assert.Contains("[REDACTED]", ex.Message);
            Assert.Equal(1, handler.CallCount); // No retries on 401
        }

        [Fact]
        public async Task GetPullRequestAsync_Differentiates403PermissionFrom403RateLimit()
        {
            var permissionHandler = new StubHandler((_, _) =>
                JsonResponse(HttpStatusCode.Forbidden, "{\"message\":\"Resource not accessible by integration\"}"));
            var permissionClient = CreateClient(permissionHandler);

            await Assert.ThrowsAsync<GitHubPermissionException>(() =>
                permissionClient.GetPullRequestAsync("myorg", "myrepo", 42));

            var rateLimitHandler = new StubHandler((_, _) =>
            {
                var resp = JsonResponse(HttpStatusCode.Forbidden, "{\"message\":\"API rate limit exceeded\"}");
                resp.Headers.Add("X-RateLimit-Remaining", "0");
                resp.Headers.Add("X-RateLimit-Reset", "1700000000");
                return resp;
            });
            var rateLimitClient = CreateClient(rateLimitHandler);

            var rateEx = await Assert.ThrowsAsync<GitHubRateLimitException>(() =>
                rateLimitClient.GetPullRequestAsync("myorg", "myrepo", 42));
            Assert.NotNull(rateEx.ResetAt);
        }

        [Fact]
        public async Task GetPullRequestAsync_ThrowsRateLimitExceptionOn429()
        {
            var handler = new StubHandler((_, _) =>
                JsonResponse(HttpStatusCode.TooManyRequests, "{\"message\":\"You have exceeded a secondary rate limit\"}"));
            var client = CreateClient(handler);

            await Assert.ThrowsAsync<GitHubRateLimitException>(() =>
                client.GetPullRequestAsync("myorg", "myrepo", 42));
        }

        [Fact]
        public async Task GetPullRequestAsync_RetriesTransient503AndSucceeds()
        {
            var prJson = """
                {
                  "number": 7,
                  "title": "Retry test",
                  "head": { "ref": "feat", "sha": "h1" },
                  "base": { "ref": "main", "sha": "b1" }
                }
                """;

            var handler = new StubHandler((_, count) =>
                count == 1
                    ? JsonResponse(HttpStatusCode.ServiceUnavailable, "{\"message\":\"Service unavailable\"}")
                    : JsonResponse(HttpStatusCode.OK, prJson));

            var options = new GitHubPullRequestOptions { MaxRetries = 2, RetryDelayMilliseconds = 0 };
            var client = CreateClient(handler, options);

            var pr = await client.GetPullRequestAsync("myorg", "myrepo", 7);

            Assert.Equal(2, handler.CallCount);
            Assert.Equal(7, pr.Number);
        }

        [Fact]
        public async Task GetPullRequestAsync_RespectsCancellationToken()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var client = CreateClient(new StubHandler((_, _) => JsonResponse(HttpStatusCode.OK, "{}")));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                client.GetPullRequestAsync("myorg", "myrepo", 1, cts.Token));
        }

        private static GitHubPullRequestClient CreateClient(StubHandler handler, GitHubPullRequestOptions? options = null)
        {
            options ??= new GitHubPullRequestOptions { RetryDelayMilliseconds = 0 };
            return new GitHubPullRequestClient(new StubFactory(handler), options);
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json)
        {
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }

        private sealed class StubFactory : IHttpClientFactory
        {
            private readonly HttpMessageHandler _handler;

            public StubFactory(HttpMessageHandler handler) => _handler = handler;

            public HttpClient CreateClient(string name) => new HttpClient(_handler, disposeHandler: false);
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _responder;
            public int CallCount { get; private set; }

            public StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CallCount++;
                return Task.FromResult(_responder(request, CallCount));
            }
        }
    }
}
