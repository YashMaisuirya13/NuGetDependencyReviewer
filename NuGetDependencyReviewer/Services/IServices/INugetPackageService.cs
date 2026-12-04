using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using System;
using System.Collections.Generic;
using System.Text;

namespace NuGetDependencyReviewer.Services.IServices
{
    interface INugetPackageService
    {
        Task<string?> GetLatestVersionAsync(string packageId);
        UpdateType GetUpdateType(string installedVersion, string latestVersion);
        Task<List<VulnerabilityFinding>> GetVulnerabilitiesAsync(string packageName, string installedVersion);
    }   
}
