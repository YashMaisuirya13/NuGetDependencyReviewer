using NuGetDependencyReviewer.Models;
using NuGetDependencyReviewer.Models.Enums;
using NuGetDependencyReviewer.Services.IServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NuGetDependencyReviewer.Services
{
    /// <summary>
    /// Deterministically analyzes collected release histories between an installed version
    /// and a target version, extracting and categorizing documented changes.
    /// </summary>
    public class ReleaseChangeAnalyzer : IReleaseChangeAnalyzer
    {
        private static readonly Regex VersionRegex = new(
            @"(\d+\.\d+(?:\.\d+)?(?:\.\d+)?)(?:-([0-9A-Za-z.-]+))?",
            RegexOptions.Compiled);

        private static readonly Regex ListPrefixRegex = new(
            @"^(?:[-*+•]\s+|\d+[.)]\s+)",
            RegexOptions.Compiled);

        private static readonly Regex CveOrGhsaRegex = new(
            @"\b(?:CVE-\d{4}-\d+|GHSA-[0-9a-z]{4}-[0-9a-z]{4}-[0-9a-z]{4})\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public PackageChangeAnalysis Analyze(
            string packageId,
            string installedVersion,
            string targetVersion,
            PackageReleaseHistory? releaseHistory)
        {
            if (string.IsNullOrWhiteSpace(packageId))
                throw new ArgumentException("Package ID cannot be null or empty.", nameof(packageId));

            var analysis = new PackageChangeAnalysis
            {
                PackageId = packageId,
                InstalledVersion = installedVersion ?? string.Empty,
                TargetVersion = targetVersion ?? string.Empty,
                Coverage = new ReleaseCoverageResult
                {
                    InstalledVersion = installedVersion ?? string.Empty,
                    TargetVersion = targetVersion ?? string.Empty
                }
            };

            if (!TryParseSemVer(installedVersion, out var installedSemVer) ||
                !TryParseSemVer(targetVersion, out var targetSemVer))
            {
                analysis.EvidenceStatus = "Unavailable";
                analysis.UnavailableReason = "Installed or target version could not be parsed as a semantic version.";
                analysis.Coverage.CoverageStatus = "Unavailable";
                analysis.Coverage.IsCoverageComplete = false;
                analysis.Coverage.MissingVersionInformation.Add(analysis.UnavailableReason);
                return analysis;
            }

            if (targetSemVer <= installedSemVer)
            {
                analysis.EvidenceStatus = "UpToDate";
                analysis.UnavailableReason = "Package is already at or ahead of the target version.";
                analysis.Coverage.CoverageStatus = "UpToDate";
                analysis.Coverage.IsCoverageComplete = true;
                return analysis;
            }

            if (releaseHistory == null || !releaseHistory.IsAvailable || releaseHistory.Releases.Count == 0)
            {
                analysis.EvidenceStatus = "Unavailable";
                analysis.UnavailableReason = releaseHistory?.UnavailableReason ?? "No release history was retrieved.";
                analysis.Coverage.CoverageStatus = "Unavailable";
                analysis.Coverage.IsCoverageComplete = false;
                analysis.Coverage.MissingVersionInformation.Add(analysis.UnavailableReason);
                return analysis;
            }

            // Identify releases strictly newer than installedVersion and up to targetVersion, sorted ascending.
            var parsedInRange = releaseHistory.Releases
                .Select(r => (Entry: r, Parsed: TryParseSemVer(r.Tag, out var ver) ? ver : (SemVer?)null))
                .Where(x => x.Parsed.HasValue &&
                            x.Parsed.Value > installedSemVer &&
                            x.Parsed.Value <= targetSemVer)
                .OrderBy(x => x.Parsed!.Value)
                .ThenBy(x => x.Entry.PublishedAt)
                .ToList();

            var inRange = parsedInRange.Select(x => x.Entry).ToList();

            analysis.AnalyzedReleases = inRange;
            analysis.ReleasesAnalyzed = inRange.Count;
            analysis.Coverage.RetrievedReleaseCount = inRange.Count;

            if (inRange.Count == 0)
            {
                analysis.EvidenceStatus = "Unavailable";
                analysis.UnavailableReason = $"No releases found between {installedVersion} (exclusive) and {targetVersion} (inclusive).";
                analysis.Coverage.CoverageStatus = "Unavailable";
                analysis.Coverage.IsCoverageComplete = false;
                analysis.Coverage.MissingVersionInformation.Add(analysis.UnavailableReason);
                return analysis;
            }

            foreach (var release in inRange)
            {
                if (release.IsTagOnly || string.IsNullOrWhiteSpace(release.Description))
                    continue;

                analysis.Changes.AddRange(ExtractChangesFromRelease(release));
            }

            var hasOnlyTags = inRange.All(r => r.IsTagOnly);
            var hasTargetRelease = parsedInRange.Any(x => x.Parsed!.Value == targetSemVer);
            var tagOnlyCount = inRange.Count(r => r.IsTagOnly);
            var emptyDescCount = inRange.Count(r => !r.IsTagOnly && string.IsNullOrWhiteSpace(r.Description));

            var missing = analysis.Coverage.MissingVersionInformation;
            if (!releaseHistory.IsPaginationExhausted)
                missing.Add("GitHub release/tag pagination was not exhausted; older releases may be missing.");
            if (releaseHistory.IsFilteringUncertain)
                missing.Add("Multi-package repository with generic version tags; package-level filtering may be incomplete.");
            if (!hasTargetRelease)
                missing.Add($"Target version {targetVersion} was not found in retrieved release history.");
            if (tagOnlyCount > 0)
                missing.Add($"{tagOnlyCount} release entry/entries are tag-only without release descriptions.");
            if (emptyDescCount > 0)
                missing.Add($"{emptyDescCount} release(s) in range have missing or empty descriptions.");

            // Check intermediate major versions when crossing major boundaries (e.g., 2.x -> 4.x should include 3.x)
            for (var major = installedSemVer.Major + 1; major <= targetSemVer.Major; major++)
            {
                if (!parsedInRange.Any(x => x.Parsed!.Value.Major == major))
                {
                    missing.Add($"No releases retrieved for major version {major}.x.");
                }
            }

            analysis.Coverage.IsCoverageComplete = missing.Count == 0;

            if (hasOnlyTags)
            {
                analysis.EvidenceStatus = "Incomplete";
                analysis.Coverage.CoverageStatus = "Incomplete";
                analysis.UnavailableReason = "Only repository tags were found; no official release descriptions are available.";
            }
            else if (!analysis.Coverage.IsCoverageComplete)
            {
                analysis.EvidenceStatus = "Partial";
                analysis.Coverage.CoverageStatus = "Partial";
                analysis.UnavailableReason = string.Join(" ", missing);
            }
            else
            {
                analysis.EvidenceStatus = "Available";
                analysis.Coverage.CoverageStatus = "Complete";
            }

            return analysis;
        }

        private static List<DocumentedChange> ExtractChangesFromRelease(ReleaseEntry release)
        {
            var changes = new List<DocumentedChange>();
            var lines = release.Description!.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            string? currentSection = null;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // Skip horizontal markdown rules
                if (line.All(c => c == '-' || c == '=' || c == '*'))
                    continue;

                // Track markdown section headings as category context without emitting them as changes
                if (line.StartsWith('#'))
                {
                    currentSection = line.TrimStart('#', ' ', '\t');
                    continue;
                }

                var cleaned = ListPrefixRegex.Replace(line, string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(cleaned))
                    continue;

                changes.Add(new DocumentedChange
                {
                    ReleaseTag = release.Tag,
                    ReleaseTitle = release.Title,
                    Description = cleaned,
                    OriginalReleaseDescription = release.Description,
                    Category = CategorizeChange(cleaned, currentSection),
                    SourceUrl = release.SourceUrl,
                    PublishedAt = release.PublishedAt
                });
            }

            return changes;
        }

        private static ChangeCategory CategorizeChange(string text, string? sectionHeading)
        {
            var lowerText = text.ToLowerInvariant();
            var lowerSection = sectionHeading?.ToLowerInvariant() ?? string.Empty;

            // Strict rule: Never classify as BreakingChange without explicit supporting evidence.
            if (lowerSection.Contains("breaking") ||
                lowerText.Contains("breaking change") ||
                lowerText.Contains("breaking:") ||
                lowerText.Contains("[breaking]") ||
                lowerText.Contains("breaking api") ||
                lowerText.Contains("incompatible change") ||
                lowerText.Contains("dropped support for") ||
                lowerText.Contains("removed public api"))
            {
                return ChangeCategory.BreakingChange;
            }

            // Strict rule: Never classify as Security without explicit supporting evidence.
            if (lowerSection.Contains("security") ||
                lowerSection.Contains("vulnerabilit") ||
                CveOrGhsaRegex.IsMatch(text) ||
                lowerText.Contains("vulnerability") ||
                lowerText.Contains("security fix") ||
                lowerText.Contains("security patch") ||
                lowerText.Contains("security advisory") ||
                lowerText.Contains("xss") ||
                lowerText.Contains("sql injection") ||
                lowerText.Contains("csrf") ||
                lowerText.Contains("remote code execution"))
            {
                return ChangeCategory.Security;
            }

            if (lowerSection.Contains("performance") ||
                lowerText.Contains("performance") ||
                lowerText.StartsWith("perf ") ||
                lowerText.StartsWith("perf:") ||
                lowerText.Contains("faster") ||
                lowerText.Contains("throughput") ||
                lowerText.Contains("latency") ||
                lowerText.Contains("allocation"))
            {
                return ChangeCategory.Performance;
            }

            if (lowerSection.Contains("feature") ||
                lowerSection.Contains("added") ||
                lowerText.Contains("new feature") ||
                lowerText.StartsWith("feature ") ||
                lowerText.StartsWith("feature:") ||
                lowerText.StartsWith("added ") ||
                lowerText.StartsWith("add ") ||
                lowerText.Contains("support for") ||
                lowerText.StartsWith("introduced "))
            {
                return ChangeCategory.NewFeature;
            }

            if (lowerSection.Contains("fix") ||
                lowerSection.Contains("bug") ||
                lowerText.StartsWith("fix ") ||
                lowerText.StartsWith("fix:") ||
                lowerText.StartsWith("fix -") ||
                lowerText.Contains("fixed ") ||
                lowerText.Contains("bug fix") ||
                lowerText.Contains("bugfix") ||
                lowerText.Contains("resolved "))
            {
                return ChangeCategory.BugFix;
            }

            return ChangeCategory.Other;
        }

        private static bool TryParseSemVer(string? input, out SemVer semVer)
        {
            semVer = default;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            var match = VersionRegex.Match(input.Trim());
            if (!match.Success)
                return false;

            if (!Version.TryParse(match.Groups[1].Value, out var parsed))
                return false;

            var prerelease = match.Groups[2].Success ? match.Groups[2].Value : null;
            semVer = new SemVer(
                parsed.Major,
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build),
                Math.Max(0, parsed.Revision),
                prerelease);
            return true;
        }

        private readonly struct SemVer : IComparable<SemVer>, IEquatable<SemVer>
        {
            public int Major { get; }
            public int Minor { get; }
            public int Patch { get; }
            public int Revision { get; }
            public string? Prerelease { get; }

            public SemVer(int major, int minor, int patch, int revision, string? prerelease)
            {
                Major = major;
                Minor = minor;
                Patch = patch;
                Revision = revision;
                Prerelease = string.IsNullOrWhiteSpace(prerelease) ? null : prerelease;
            }

            public int CompareTo(SemVer other)
            {
                var cmp = Major.CompareTo(other.Major);
                if (cmp != 0) return cmp;

                cmp = Minor.CompareTo(other.Minor);
                if (cmp != 0) return cmp;

                cmp = Patch.CompareTo(other.Patch);
                if (cmp != 0) return cmp;

                cmp = Revision.CompareTo(other.Revision);
                if (cmp != 0) return cmp;

                // Stable version > prerelease version
                if (Prerelease == null && other.Prerelease == null) return 0;
                if (Prerelease == null) return 1;
                if (other.Prerelease == null) return -1;

                return string.Compare(Prerelease, other.Prerelease, StringComparison.OrdinalIgnoreCase);
            }

            public bool Equals(SemVer other) => CompareTo(other) == 0;
            public override bool Equals(object? obj) => obj is SemVer other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Revision, Prerelease?.ToLowerInvariant());

            public static bool operator ==(SemVer left, SemVer right) => left.CompareTo(right) == 0;
            public static bool operator !=(SemVer left, SemVer right) => left.CompareTo(right) != 0;
            public static bool operator <(SemVer left, SemVer right) => left.CompareTo(right) < 0;
            public static bool operator >(SemVer left, SemVer right) => left.CompareTo(right) > 0;
            public static bool operator <=(SemVer left, SemVer right) => left.CompareTo(right) <= 0;
            public static bool operator >=(SemVer left, SemVer right) => left.CompareTo(right) >= 0;
        }
    }
}
