using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Extracts TargetFramework and TargetFrameworks declarations from .csproj XML.
    /// </summary>
    public class TargetFrameworkDetector : ITargetFrameworkDetector
    {
        public IReadOnlyList<string> DetectTargetFrameworks(XDocument projectDocument)
        {
            if (projectDocument == null)
                throw new ArgumentNullException(nameof(projectDocument));

            var frameworks = new List<string>();

            foreach (var element in projectDocument.Descendants())
            {
                var name = element.Name.LocalName;
                if (!string.Equals(name, "TargetFramework", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(name, "TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(element.Value))
                    continue;

                var parts = element.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var part in parts)
                {
                    if (!string.IsNullOrWhiteSpace(part))
                        frameworks.Add(part);
                }
            }

            return frameworks.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
