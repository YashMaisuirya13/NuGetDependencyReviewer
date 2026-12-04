using System;
using System.Collections.Generic;
using System.Text;

namespace NuGetDependencyReviewer.Models
{
    public class NugetDependency
    {
        public string PackageName { get; set; } = string.Empty;
        public string InstalledVersion { get; set; } = string.Empty;
        public string? LatestVersion { get; set; }
        public bool IsOutdated { get; set; }
    }
}
