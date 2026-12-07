using System;
using System.Collections.Generic;

namespace NuGetDependencyReviewer.Services.Configuration
{
    /// <summary>
    /// Configuration options for package-aware GitHub release and tag filtering.
    /// </summary>
    public class ReleaseHistoryOptions
    {
        /// <summary>
        /// Optional per-package tag prefixes (case-insensitive package ID -> allowed tag prefixes).
        /// Example: "Serilog" -> ["serilog-", "serilog/"]
        /// </summary>
        public Dictionary<string, string[]> PackageTagPrefixes { get; set; } =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Standard unprefixed release tag prefixes (e.g., "v", "release-", "rel-").
        /// </summary>
        public string[] GenericVersionPrefixes { get; set; } = new[]
        {
            "v",
            "ver",
            "version-",
            "release-",
            "release/",
            "rel-",
            "rel/"
        };
    }
}
