using NuGetDependencyReviewer.Services;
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
    public class PackageEvidenceCollectorTests
    {
        private const string ServiceIndexJson = """
            {
              "version": "3.0.0",
              "resources": [
                { "@id": "https://api.nuget.org/v3/registration5-gz-semver2/", "@type": "RegistrationsBaseUrl/3.6.0" },
                { "@id": "https://api.nuget.org/v3-flatcontainer/", "@type": "PackageBaseAddress/3.0.0" },
                { "@id": "https://api.nuget.org/v3/vulnerabilities/index.json", "@type": "VulnerabilityInfo/6.7.0" }
              ]
            }
            """;

        [Fact]
        public async Task CollectEvidenceAsync_ExtractsAllMetadataAndRepositoryUrl_WhenAvailable()
        {
            var registrationJson = """
                {
                  "items": [
                    {
                      "items": [
                        {
                          "catalogEntry": {
                            "version": "4.4.2",
                            "listed": true,
                            "projectUrl": "https://serilog.net/",
                            "releaseNotes": "Added channel-based async sink."
                          }
                        }
                      ]
                    }
                  ]
                }
                """;

            var nuspecXml = """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Serilog</id>
                    <version>4.4.2</version>
                    <projectUrl>https://serilog.net/</projectUrl>
                    <repository type="git" url="https://github.com/serilog/serilog" />
                    <releaseNotes>Added channel-based async sink.</releaseNotes>
                  </metadata>
                </package>
                """;

            var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
            {
                ["https://api.nuget.org/v3/index.json"] = (HttpStatusCode.OK, ServiceIndexJson),
                ["https://api.nuget.org/v3/registration5-gz-semver2/serilog/index.json"] = (HttpStatusCode.OK, registrationJson),
                ["https://api.nuget.org/v3-flatcontainer/serilog/4.4.2/serilog.nuspec"] = (HttpStatusCode.OK, nuspecXml)
            });

            using var httpClient = new HttpClient(handler);
            var packageService = new NugetPackageService(httpClient);
            var collector = new PackageEvidenceCollector(packageService);

            var evidence = await collector.CollectEvidenceAsync("Serilog", "2.12.0");

            Assert.Equal("Serilog", evidence.PackageId);
            Assert.Equal("2.12.0", evidence.InstalledVersion);
            Assert.Equal("4.4.2", evidence.LatestVersion);
            Assert.Equal("https://serilog.net/", evidence.ProjectUrl);
            Assert.Equal("https://github.com/serilog/serilog", evidence.RepositoryUrl);
            Assert.Equal("Added channel-based async sink.", evidence.ReleaseNotes);
            Assert.Equal("https://www.nuget.org/packages/Serilog/4.4.2", evidence.NuGetPackageUrl);
        }

        [Fact]
        public async Task CollectEvidenceAsync_HandlesMissingRepositoryUrlGracefully()
        {
            var registrationJson = """
                {
                  "items": [
                    {
                      "items": [
                        {
                          "catalogEntry": {
                            "version": "13.0.4",
                            "listed": true,
                            "projectUrl": "https://www.newtonsoft.com/json",
                            "releaseNotes": "Bug fixes."
                          }
                        }
                      ]
                    }
                  ]
                }
                """;

            var nuspecWithoutRepo = """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Newtonsoft.Json</id>
                    <version>13.0.4</version>
                    <projectUrl>https://www.newtonsoft.com/json</projectUrl>
                  </metadata>
                </package>
                """;

            var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
            {
                ["https://api.nuget.org/v3/index.json"] = (HttpStatusCode.OK, ServiceIndexJson),
                ["https://api.nuget.org/v3/registration5-gz-semver2/newtonsoft.json/index.json"] = (HttpStatusCode.OK, registrationJson),
                ["https://api.nuget.org/v3-flatcontainer/newtonsoft.json/13.0.4/newtonsoft.json.nuspec"] = (HttpStatusCode.OK, nuspecWithoutRepo)
            });

            using var httpClient = new HttpClient(handler);
            var packageService = new NugetPackageService(httpClient);
            var collector = new PackageEvidenceCollector(packageService);

            var evidence = await collector.CollectEvidenceAsync("Newtonsoft.Json", "13.0.1");

            Assert.Equal("13.0.4", evidence.LatestVersion);
            Assert.Equal("https://www.newtonsoft.com/json", evidence.ProjectUrl);
            Assert.Null(evidence.RepositoryUrl);
            Assert.Equal("Bug fixes.", evidence.ReleaseNotes);
            Assert.Equal("https://www.nuget.org/packages/Newtonsoft.Json/13.0.4", evidence.NuGetPackageUrl);
        }

        [Fact]
        public async Task CollectEvidenceAsync_HandlesMissingReleaseNotesGracefully()
        {
            var registrationJson = """
                {
                  "items": [
                    {
                      "items": [
                        {
                          "catalogEntry": {
                            "version": "1.2.0",
                            "listed": true,
                            "projectUrl": "https://example.org/pkg"
                          }
                        }
                      ]
                    }
                  ]
                }
                """;

            var handler = new StubHttpMessageHandler(new Dictionary<string, (HttpStatusCode, string)>
            {
                ["https://api.nuget.org/v3/index.json"] = (HttpStatusCode.OK, ServiceIndexJson),
                ["https://api.nuget.org/v3/registration5-gz-semver2/sample.pkg/index.json"] = (HttpStatusCode.OK, registrationJson),
                ["https://api.nuget.org/v3-flatcontainer/sample.pkg/1.2.0/sample.pkg.nuspec"] = (HttpStatusCode.NotFound, "")
            });

            using var httpClient = new HttpClient(handler);
            var packageService = new NugetPackageService(httpClient);
            var collector = new PackageEvidenceCollector(packageService);

            var evidence = await collector.CollectEvidenceAsync("Sample.Pkg", "1.0.0");

            Assert.Equal("Sample.Pkg", evidence.PackageId);
            Assert.Equal("1.0.0", evidence.InstalledVersion);
            Assert.Equal("1.2.0", evidence.LatestVersion);
            Assert.Equal("https://example.org/pkg", evidence.ProjectUrl);
            Assert.Null(evidence.RepositoryUrl);
            Assert.Null(evidence.ReleaseNotes);
            Assert.Equal("https://www.nuget.org/packages/Sample.Pkg/1.2.0", evidence.NuGetPackageUrl);
        }

        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly Dictionary<string, (HttpStatusCode StatusCode, string Content)> _responses;

            public StubHttpMessageHandler(Dictionary<string, (HttpStatusCode, string)> responses)
            {
                _responses = new Dictionary<string, (HttpStatusCode, string)>(responses, StringComparer.OrdinalIgnoreCase);
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = request.RequestUri?.ToString() ?? string.Empty;
                if (_responses.TryGetValue(url, out var entry))
                {
                    var response = new HttpResponseMessage(entry.StatusCode)
                    {
                        Content = new StringContent(entry.Content, Encoding.UTF8, "application/json")
                    };
                    return Task.FromResult(response);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }
    }
}
