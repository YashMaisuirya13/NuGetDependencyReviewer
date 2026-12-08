using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class CentralPackageManagementResolverTests
    {
        [Fact]
        public async Task ResolveAsync_FindsDirectoryPackagesPropsInProjectDirectory()
        {
            var propsXml = """
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="Serilog" Version="4.4.2" />
                  </ItemGroup>
                </Project>
                """;

            var client = new StubClient
            {
                Files =
                {
                    ["src/App/Directory.Packages.props@sha1"] = propsXml
                }
            };

            var resolver = new CentralPackageManagementResolver(client);
            var ctx = await resolver.ResolveAsync("org", "repo", "src/App/App.csproj", "sha1");

            Assert.True(ctx.IsFound);
            Assert.Equal("src/App/Directory.Packages.props", ctx.PropsFilePath);
            Assert.True(ctx.ManagePackageVersionsCentrally);
            Assert.True(ctx.PackageVersions["Serilog"].IsResolved);
            Assert.Equal("4.4.2", ctx.PackageVersions["Serilog"].Version);
        }

        [Fact]
        public async Task ResolveAsync_ProbesParentDirectories_WhenNotInProjectDirectory()
        {
            var propsXml = """
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="Newtonsoft.Json" Version="13.0.4" />
                  </ItemGroup>
                </Project>
                """;

            var client = new StubClient
            {
                Files =
                {
                    ["Directory.Packages.props@sha1"] = propsXml
                }
            };

            var resolver = new CentralPackageManagementResolver(client);
            var ctx = await resolver.ResolveAsync("org", "repo", "src/Sub/App/App.csproj", "sha1");

            Assert.True(ctx.IsFound);
            Assert.Equal("Directory.Packages.props", ctx.PropsFilePath);
            Assert.Equal("13.0.4", ctx.PackageVersions["Newtonsoft.Json"].Version);
            Assert.Equal(new[]
            {
                "src/Sub/App/Directory.Packages.props",
                "src/Sub/Directory.Packages.props",
                "src/Directory.Packages.props",
                "Directory.Packages.props"
            }, client.RequestedPaths);
        }

        [Fact]
        public async Task ResolveAsync_FlagsConditionalPropertyConflictingAndImportDeclarations()
        {
            var propsXml = """
                <Project>
                  <Import Project="Other.props" />
                  <ItemGroup>
                    <PackageVersion Include="CondPkg" Version="1.0.0" Condition="'$(TargetFramework)' == 'net8.0'" />
                    <PackageVersion Include="PropPkg" Version="$(MyPropVersion)" />
                    <PackageVersion Include="DupPkg" Version="1.0.0" />
                    <PackageVersion Include="DupPkg" Version="2.0.0" />
                  </ItemGroup>
                </Project>
                """;

            var client = new StubClient
            {
                Files = { ["Directory.Packages.props@sha1"] = propsXml }
            };

            var resolver = new CentralPackageManagementResolver(client);
            var ctx = await resolver.ResolveAsync("org", "repo", "App.csproj", "sha1");

            Assert.True(ctx.IsFound);
            Assert.True(ctx.HasUnsupportedImports);
            Assert.True(ctx.HasConflictingDeclarations);
            Assert.False(ctx.PackageVersions["CondPkg"].IsResolved);
            Assert.True(ctx.PackageVersions["CondPkg"].HasCondition);
            Assert.False(ctx.PackageVersions["PropPkg"].IsResolved);
            Assert.True(ctx.PackageVersions["PropPkg"].HasUnsupportedProperty);
            Assert.False(ctx.PackageVersions["DupPkg"].IsResolved);
            Assert.True(ctx.PackageVersions["DupPkg"].HasConflict);
        }

        [Fact]
        public async Task ResolveAsync_RespectsCancellationToken()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var resolver = new CentralPackageManagementResolver(new StubClient());

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                resolver.ResolveAsync("org", "repo", "App.csproj", "sha1", cts.Token));
        }

        private sealed class StubClient : IGitHubPullRequestClient
        {
            public Dictionary<string, string?> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<string> RequestedPaths { get; } = new();

            public Task<GitHubPullRequest> GetPullRequestAsync(string o, string r, int n, CancellationToken ct = default)
                => Task.FromResult(new GitHubPullRequest());

            public Task<GitHubPullRequestFilesResult> GetPullRequestFilesAsync(string o, string r, int n, CancellationToken ct = default)
                => Task.FromResult(new GitHubPullRequestFilesResult());

            public Task<string?> GetFileContentAsync(string owner, string repository, string filePath, string commitSha, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                RequestedPaths.Add(filePath);
                Files.TryGetValue($"{filePath}@{commitSha}", out var content);
                return Task.FromResult(content);
            }
        }
    }
}
