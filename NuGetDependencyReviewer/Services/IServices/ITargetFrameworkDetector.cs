using System.Collections.Generic;
using System.Xml.Linq;

namespace NuGetDependencyReviewer.Services.IServices
{
    /// <summary>
    /// Detects target frameworks declared in a .NET project file.
    /// </summary>
    public interface ITargetFrameworkDetector
    {
        IReadOnlyList<string> DetectTargetFrameworks(XDocument projectDocument);
    }
}
