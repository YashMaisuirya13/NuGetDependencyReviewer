using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NuGetDependencyReviewer.Tests
{
    public class GitHubPullRequestAnalyzerTests
    {
        [Fact]
        public async Task AnalyzeAsync_NoChangedProjectFiles_ReturnsNoProjectChangesStatus()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(10),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "README.md", ChangeType = PullRequestFileChangeType.Modified }
                    }
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 10);

            Assert.Empty(result.ChangedProjectFiles);
            Assert.True(result.IsFilePaginationComplete);
            Assert.True(result.IsAllRelevantContentRetrieved);
            Assert.True(result.IsDependencyAnalysisComplete);
            Assert.Equal("NoProjectChanges", result.OverallStatus);
            Assert.Empty(client.RequestedFileCalls);
        }

        [Fact]
        public async Task AnalyzeAsync_OneModifiedProject_RetrievesBaseAndHeadAtCorrectShas()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(11, baseSha: "base-111", headSha: "head-222"),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/App/App.csproj", ChangeType = PullRequestFileChangeType.Modified }
                    }
                },
                FileContents =
                {
                    ["src/App/App.csproj@base-111"] = "<Project>base</Project>",
                    ["src/App/App.csproj@head-222"] = "<Project>head</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 11);

            var project = Assert.Single(result.ChangedProjectFiles);
            Assert.Equal(PullRequestFileChangeType.Modified, project.ChangeType);
            Assert.Equal("<Project>base</Project>", project.BaseContent);
            Assert.Equal("<Project>head</Project>", project.HeadContent);
            Assert.True(project.IsContentRetrieved);
            Assert.True(result.IsAllRelevantContentRetrieved);
            Assert.True(result.IsDependencyAnalysisComplete);
            Assert.Contains(("src/App/App.csproj", "base-111"), client.RequestedFileCalls);
            Assert.Contains(("src/App/App.csproj", "head-222"), client.RequestedFileCalls);
        }

        [Fact]
        public async Task AnalyzeAsync_MultipleModifiedProjects_RetrievesAllProjects()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(12),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/A/A.csproj", ChangeType = PullRequestFileChangeType.Modified },
                        new() { FilePath = "src/B/B.csproj", ChangeType = PullRequestFileChangeType.Modified }
                    }
                },
                FileContents =
                {
                    ["src/A/A.csproj@base-sha"] = "<Project>A-base</Project>",
                    ["src/A/A.csproj@head-sha"] = "<Project>A-head</Project>",
                    ["src/B/B.csproj@base-sha"] = "<Project>B-base</Project>",
                    ["src/B/B.csproj@head-sha"] = "<Project>B-head</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 12);

            Assert.Equal(2, result.ChangedProjectFiles.Count);
            Assert.True(result.IsAllRelevantContentRetrieved);
            Assert.True(result.IsDependencyAnalysisComplete);
        }

        [Fact]
        public async Task AnalyzeAsync_AddedProject_RetrievesOnlyHeadContent()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(13),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/New/New.csproj", ChangeType = PullRequestFileChangeType.Added }
                    }
                },
                FileContents =
                {
                    ["src/New/New.csproj@head-sha"] = "<Project>new</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 13);

            var project = Assert.Single(result.ChangedProjectFiles);
            Assert.Null(project.BaseContent);
            Assert.Equal("<Project>new</Project>", project.HeadContent);
            Assert.True(project.IsContentRetrieved);
            Assert.Contains(("src/New/New.csproj", "head-sha"), client.RequestedFileCalls);
            Assert.All(client.RequestedFileCalls, c => Assert.Equal("head-sha", c.CommitSha));
        }

        [Fact]
        public async Task AnalyzeAsync_DeletedProject_RetrievesOnlyBaseContent()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(14),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/Old/Old.csproj", ChangeType = PullRequestFileChangeType.Deleted }
                    }
                },
                FileContents =
                {
                    ["src/Old/Old.csproj@base-sha"] = "<Project>old</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 14);

            var project = Assert.Single(result.ChangedProjectFiles);
            Assert.Equal("<Project>old</Project>", project.BaseContent);
            Assert.Null(project.HeadContent);
            Assert.True(project.IsContentRetrieved);
            Assert.Contains(("src/Old/Old.csproj", "base-sha"), client.RequestedFileCalls);
            Assert.All(client.RequestedFileCalls, c => Assert.Equal("base-sha", c.CommitSha));
        }

        [Fact]
        public async Task AnalyzeAsync_RenamedProject_RetrievesOldPathAtBaseAndNewPathAtHead()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(15, baseSha: "b1", headSha: "h1"),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new()
                        {
                            FilePath = "src/NewName/NewName.csproj",
                            PreviousFileName = "src/OldName/OldName.csproj",
                            ChangeType = PullRequestFileChangeType.Renamed
                        }
                    }
                },
                FileContents =
                {
                    ["src/OldName/OldName.csproj@b1"] = "<Project>old-path</Project>",
                    ["src/NewName/NewName.csproj@h1"] = "<Project>new-path</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 15);

            var project = Assert.Single(result.ChangedProjectFiles);
            Assert.Equal("src/OldName/OldName.csproj", project.PreviousFileName);
            Assert.Equal("src/NewName/NewName.csproj", project.FilePath);
            Assert.Equal("<Project>old-path</Project>", project.BaseContent);
            Assert.Equal("<Project>new-path</Project>", project.HeadContent);
            Assert.True(project.IsContentRetrieved);
            Assert.Contains(("src/OldName/OldName.csproj", "b1"), client.RequestedFileCalls);
            Assert.Contains(("src/NewName/NewName.csproj", "h1"), client.RequestedFileCalls);
        }

        [Fact]
        public async Task AnalyzeAsync_UnrelatedFiles_AreIgnored()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(16),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/Program.cs", ChangeType = PullRequestFileChangeType.Modified },
                        new() { FilePath = "src/App/App.csproj", ChangeType = PullRequestFileChangeType.Modified },
                        new() { FilePath = "docs/guide.md", ChangeType = PullRequestFileChangeType.Added }
                    }
                },
                FileContents =
                {
                    ["src/App/App.csproj@base-sha"] = "<Project>b</Project>",
                    ["src/App/App.csproj@head-sha"] = "<Project>h</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 16);

            var project = Assert.Single(result.ChangedProjectFiles);
            Assert.Equal("src/App/App.csproj", project.FilePath);
        }

        [Fact]
        public async Task AnalyzeAsync_MissingBaseContent_MarksContentRetrievalIncomplete()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(17),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/App/App.csproj", ChangeType = PullRequestFileChangeType.Modified }
                    }
                },
                FileContents =
                {
                    ["src/App/App.csproj@head-sha"] = "<Project>h</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 17);

            var project = Assert.Single(result.ChangedProjectFiles);
            Assert.False(project.IsContentRetrieved);
            Assert.False(result.IsAllRelevantContentRetrieved);
            Assert.Contains(result.Limitations, l => l.Contains("Missing base content"));
        }

        [Fact]
        public async Task AnalyzeAsync_MissingHeadContent_MarksContentRetrievalIncomplete()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(18),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/App/App.csproj", ChangeType = PullRequestFileChangeType.Modified }
                    }
                },
                FileContents =
                {
                    ["src/App/App.csproj@base-sha"] = "<Project>b</Project>"
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 18);

            var project = Assert.Single(result.ChangedProjectFiles);
            Assert.False(project.IsContentRetrieved);
            Assert.False(result.IsAllRelevantContentRetrieved);
            Assert.Contains(result.Limitations, l => l.Contains("Missing head content"));
        }

        [Fact]
        public async Task AnalyzeAsync_IncompletePagination_SetsFlagAndAddsLimitation()
        {
            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(19),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = false,
                    Files = new List<GitHubPullRequestFile>()
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 19);

            Assert.False(result.IsFilePaginationComplete);
            Assert.Equal("Incomplete", result.OverallStatus);
            Assert.Contains(result.Limitations, l => l.Contains("pagination", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task AnalyzeAsync_RespectsCancellationToken()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var client = new StubPullRequestClient { PullRequest = CreatePr(20) };
            var analyzer = new GitHubPullRequestAnalyzer(client);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                analyzer.AnalyzeAsync("org", "repo", 20, cts.Token));
        }

        [Fact]
        public async Task AnalyzeAsync_PropagatesGitHubApiFailures()
        {
            var permissionClient = new StubPullRequestClient
            {
                ExceptionToThrow = new GitHubPermissionException("Permission denied")
            };
            var permissionAnalyzer = new GitHubPullRequestAnalyzer(permissionClient);

            await Assert.ThrowsAsync<GitHubPermissionException>(() =>
                permissionAnalyzer.AnalyzeAsync("org", "repo", 21));

            var rateLimitClient = new StubPullRequestClient
            {
                ExceptionToThrow = new GitHubRateLimitException("Rate limit exceeded", HttpStatusCode.Forbidden)
            };
            var rateLimitAnalyzer = new GitHubPullRequestAnalyzer(rateLimitClient);

            await Assert.ThrowsAsync<GitHubRateLimitException>(() =>
                rateLimitAnalyzer.AnalyzeAsync("org", "repo", 21));
        }

        [Fact]
        public async Task AnalyzeAsync_ComparesAddedRemovedUpgradedDowngradedUnchangedAndNestedVersion()
        {
            var baseCsproj = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <PackageReference Include="Serilog" Version="2.12.0" />
                    <PackageReference Include="OldPkg"><Version>2.0.0</Version></PackageReference>
                    <PackageReference Include="RemovedPkg" Version="1.0.0" />
                    <PackageReference Include="SamePkg" Version="3.0.0" />
                  </ItemGroup>
                </Project>
                """;

            var headCsproj = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <PackageReference Include="Serilog"><Version>4.4.2</Version></PackageReference>
                    <PackageReference Include="OldPkg" Version="1.5.0" />
                    <PackageReference Include="AddedPkg" Version="1.2.3" />
                    <PackageReference Include="SamePkg" Version="3.0.0" />
                  </ItemGroup>
                </Project>
                """;

            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(30),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "App.csproj", ChangeType = PullRequestFileChangeType.Modified }
                    }
                },
                FileContents =
                {
                    ["App.csproj@base-sha"] = baseCsproj,
                    ["App.csproj@head-sha"] = headCsproj
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 30);

            Assert.True(result.IsDependencyAnalysisComplete);
            Assert.Equal("Completed", result.OverallStatus);

            var serilog = Assert.Single(result.DependencyChanges, c => c.PackageId == "Serilog");
            Assert.Equal(DependencyChangeType.Upgraded, serilog.ChangeType);
            Assert.Equal("2.12.0", serilog.BaseVersion);
            Assert.Equal("4.4.2", serilog.HeadVersion);
            Assert.Equal("ExplicitElement", serilog.HeadDeclarationSource);

            var oldPkg = Assert.Single(result.DependencyChanges, c => c.PackageId == "OldPkg");
            Assert.Equal(DependencyChangeType.Downgraded, oldPkg.ChangeType);
            Assert.Equal("2.0.0", oldPkg.BaseVersion);
            Assert.Equal("1.5.0", oldPkg.HeadVersion);
            Assert.Equal("ExplicitElement", oldPkg.BaseDeclarationSource);

            var added = Assert.Single(result.DependencyChanges, c => c.PackageId == "AddedPkg");
            Assert.Equal(DependencyChangeType.Added, added.ChangeType);

            var removed = Assert.Single(result.DependencyChanges, c => c.PackageId == "RemovedPkg");
            Assert.Equal(DependencyChangeType.Removed, removed.ChangeType);

            var same = Assert.Single(result.DependencyChanges, c => c.PackageId == "SamePkg");
            Assert.Equal(DependencyChangeType.Unchanged, same.ChangeType);
        }

        [Fact]
        public async Task AnalyzeAsync_ResolvesUnchangedCentralPackageManagementAndVersionOverride()
        {
            var csproj = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <PackageReference Include="Serilog" />
                    <PackageReference Include="Newtonsoft.Json" VersionOverride="13.0.4" />
                  </ItemGroup>
                </Project>
                """;

            var baseProps = """
                <Project>
                  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="Serilog" Version="2.12.0" />
                    <PackageVersion Include="Newtonsoft.Json" Version="13.0.1" />
                  </ItemGroup>
                </Project>
                """;

            var headProps = """
                <Project>
                  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="Serilog" Version="4.4.2" />
                    <PackageVersion Include="Newtonsoft.Json" Version="13.0.1" />
                  </ItemGroup>
                </Project>
                """;

            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(31),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    // Note: Directory.Packages.props is NOT in the PR changed files list, yet must still be probed
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "src/App/App.csproj", ChangeType = PullRequestFileChangeType.Modified }
                    }
                },
                FileContents =
                {
                    ["src/App/App.csproj@base-sha"] = csproj,
                    ["src/App/App.csproj@head-sha"] = csproj,
                    ["Directory.Packages.props@base-sha"] = baseProps,
                    ["Directory.Packages.props@head-sha"] = headProps
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 31);

            Assert.True(result.IsDependencyAnalysisComplete);

            var serilog = Assert.Single(result.DependencyChanges, c => c.PackageId == "Serilog");
            Assert.Equal(DependencyChangeType.Upgraded, serilog.ChangeType);
            Assert.True(serilog.IsCentrallyManaged);
            Assert.Equal("2.12.0", serilog.BaseVersion);
            Assert.Equal("4.4.2", serilog.HeadVersion);
            Assert.Equal("CentralPackageManagement", serilog.HeadDeclarationSource);

            var json = Assert.Single(result.DependencyChanges, c => c.PackageId == "Newtonsoft.Json");
            Assert.Equal(DependencyChangeType.Unchanged, json.ChangeType);
            Assert.Equal("13.0.4", json.HeadVersion);
            Assert.Equal("VersionOverride", json.HeadDeclarationSource);
        }

        [Fact]
        public async Task AnalyzeAsync_MarksMissingCpmConditionalPropertyAndDuplicateConflictsAsUnresolved()
        {
            var baseCsproj = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="Common.props" />
                  <ItemGroup>
                    <PackageReference Include="MissingCpmPkg" />
                    <PackageReference Include="PropPkg" Version="$(SharedVer)" />
                    <PackageReference Include="DupPkg" Version="1.0.0" />
                    <PackageReference Include="DupPkg" Version="2.0.0" />
                  </ItemGroup>
                </Project>
                """;

            var headCsproj = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <PackageReference Include="MissingCpmPkg" />
                    <PackageReference Include="PropPkg" Version="$(SharedVer)" />
                    <PackageReference Include="DupPkg" Version="2.0.0" />
                  </ItemGroup>
                </Project>
                """;

            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(32),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "App.csproj", ChangeType = PullRequestFileChangeType.Modified }
                    }
                },
                FileContents =
                {
                    ["App.csproj@base-sha"] = baseCsproj,
                    ["App.csproj@head-sha"] = headCsproj
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 32);

            Assert.False(result.IsDependencyAnalysisComplete);
            Assert.False(result.IsCentralConfigurationResolved);
            Assert.Equal("Incomplete", result.OverallStatus);
            Assert.All(result.DependencyChanges, c =>
            {
                Assert.Equal(DependencyChangeType.Unresolved, c.ChangeType);
                Assert.True(c.RequiresInvestigation);
                Assert.False(c.IsVersionResolved);
            });
            Assert.Contains(result.Limitations, l => l.Contains("<Import>"));
        }

        [Fact]
        public async Task AnalyzeAsync_ExtractsDependenciesForAddedDeletedAndRenamedProjects()
        {
            var addedCsproj = """<Project><ItemGroup><PackageReference Include="AddedOnly" Version="1.0.0" /></ItemGroup></Project>""";
            var deletedCsproj = """<Project><ItemGroup><PackageReference Include="DeletedProjPkg" Version="2.0.0" /></ItemGroup></Project>""";
            var renamedBase = """<Project><ItemGroup><PackageReference Include="RenamedPkg" Version="1.0.0" /></ItemGroup></Project>""";
            var renamedHead = """<Project><ItemGroup><PackageReference Include="RenamedPkg" Version="1.1.0" /></ItemGroup></Project>""";

            var client = new StubPullRequestClient
            {
                PullRequest = CreatePr(33),
                FilesResult = new GitHubPullRequestFilesResult
                {
                    IsPaginationComplete = true,
                    Files = new List<GitHubPullRequestFile>
                    {
                        new() { FilePath = "Added/Added.csproj", ChangeType = PullRequestFileChangeType.Added },
                        new() { FilePath = "Deleted/Deleted.csproj", ChangeType = PullRequestFileChangeType.Deleted },
                        new() { FilePath = "New/New.csproj", PreviousFileName = "Old/Old.csproj", ChangeType = PullRequestFileChangeType.Renamed }
                    }
                },
                FileContents =
                {
                    ["Added/Added.csproj@head-sha"] = addedCsproj,
                    ["Deleted/Deleted.csproj@base-sha"] = deletedCsproj,
                    ["Old/Old.csproj@base-sha"] = renamedBase,
                    ["New/New.csproj@head-sha"] = renamedHead
                }
            };

            var analyzer = new GitHubPullRequestAnalyzer(client);
            var result = await analyzer.AnalyzeAsync("org", "repo", 33);

            Assert.True(result.IsDependencyAnalysisComplete);
            Assert.Equal(DependencyChangeType.Added, Assert.Single(result.DependencyChanges, c => c.PackageId == "AddedOnly").ChangeType);
            Assert.Equal(DependencyChangeType.Removed, Assert.Single(result.DependencyChanges, c => c.PackageId == "DeletedProjPkg").ChangeType);
            Assert.Equal(DependencyChangeType.Upgraded, Assert.Single(result.DependencyChanges, c => c.PackageId == "RenamedPkg").ChangeType);
        }

        private static GitHubPullRequest CreatePr(int number, string baseSha = "base-sha", string headSha = "head-sha")
        {
            return new GitHubPullRequest
            {
                Number = number,
                Title = $"PR #{number}",
                SourceBranch = "feature",
                TargetBranch = "main",
                BaseCommitSha = baseSha,
                HeadCommitSha = headSha
            };
        }

        private sealed class StubPullRequestClient : IGitHubPullRequestClient
        {
            public GitHubPullRequest PullRequest { get; set; } = new();
            public GitHubPullRequestFilesResult FilesResult { get; set; } = new();
            public Dictionary<string, string?> FileContents { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Exception? ExceptionToThrow { get; set; }
            public List<(string FilePath, string CommitSha)> RequestedFileCalls { get; } = new();

            public Task<GitHubPullRequest> GetPullRequestAsync(
                string owner, string repository, int pullRequestNumber, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ExceptionToThrow != null) throw ExceptionToThrow;
                return Task.FromResult(PullRequest);
            }

            public Task<GitHubPullRequestFilesResult> GetPullRequestFilesAsync(
                string owner, string repository, int pullRequestNumber, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ExceptionToThrow != null) throw ExceptionToThrow;
                return Task.FromResult(FilesResult);
            }

            public Task<string?> GetFileContentAsync(
                string owner, string repository, string filePath, string commitSha, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ExceptionToThrow != null) throw ExceptionToThrow;

                RequestedFileCalls.Add((filePath, commitSha));
                FileContents.TryGetValue($"{filePath}@{commitSha}", out var content);
                return Task.FromResult(content);
            }
        }
    }
}
