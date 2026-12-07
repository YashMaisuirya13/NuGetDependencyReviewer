using NuGetDependencyReviewer.Models.Enums;
using System.Collections.Generic;
using System.Linq;

namespace NuGetDependencyReviewer.Models
{
    /// <summary>
    /// Represents a single dependency review claim with its classification and verification evidence.
    /// </summary>
    public class ClassifiedClaim
    {
        public string PackageName { get; set; } = "";

        public string Claim { get; set; } = "";

        public ClaimClassification Classification { get; set; }

        public string Reasoning { get; set; } = "";

        public string ValidationReason { get; set; } = "";

        public ReviewEvidence Evidence { get; set; } = new ReviewEvidence();
    }

    /// <summary>
    /// Structured, evidence-aware dependency review output separating deterministic
    /// scanner findings from AI-generated claims.
    /// </summary>
    public class EvidenceAwareReviewResult
    {
        public List<ClassifiedClaim> ScannerFindings { get; set; } = new List<ClassifiedClaim>();

        public List<ClassifiedClaim> AiClaims { get; set; } = new List<ClassifiedClaim>();

        public List<ClassifiedClaim> Claims => ScannerFindings.Concat(AiClaims).ToList();

        public List<string> UpgradeStrategy { get; set; } = new List<string>();

        public List<string> TestingActivities { get; set; } = new List<string>();

        public List<ReviewEvidence> AllEvidence => Claims.Select(c => c.Evidence).ToList();
    }
}
