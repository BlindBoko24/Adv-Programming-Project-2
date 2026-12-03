using System;
using System.Collections.Generic;
using System.Linq;

namespace CoursePlanner.Validation
{
    /// <summary>
    /// Utility to normalize course codes across formats (e.g. "ME-2222", "ME 2222", "me2222" -> "ME2222").
    /// </summary>
    public static class CourseCodeNormalizer
    {
        public static string Normalize(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return string.Empty;
            return code.Replace(" ", "").Replace("-", "").Trim().ToUpperInvariant();
        }
    }

    /// <summary>
    /// Structured result of any validation operation.
    /// </summary>
    public class ValidationResult
    {
        public bool IsValid { get; set; }
        public List<string> ErrorMessages { get; set; } = new List<string>();
        public string Reason => ErrorMessages.Count > 0 ? string.Join("; ", ErrorMessages) : "Valid";

        public static ValidationResult Success() => new ValidationResult { IsValid = true };
        public static ValidationResult Failure(params string[] errors) => new ValidationResult
        {
            IsValid = false,
            ErrorMessages = errors.ToList()
        };
        public static ValidationResult Failure(IEnumerable<string> errors) => new ValidationResult
        {
            IsValid = false,
            ErrorMessages = errors.ToList()
        };
    }

    /// <summary>
    /// Represents the requirements for a given major & catalog year.
    /// </summary>
    public class MajorRequirements
    {
        public string CatalogYear { get; set; }
        public string MajorCode { get; set; }
        public string MajorName { get; set; }
        public HashSet<string> RequiredCourses { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int RequiredElectiveCredits { get; set; }
        public HashSet<string> ApprovedElectives { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<HashSet<string>> EquivalentGroups { get; set; } = new List<HashSet<string>>();
        public int MinimumTotalCredits { get; set; } = 124;
    }

    /// <summary>
    /// Represents a student plan parsed from Gilmore's format.
    /// </summary>
    public class StudentPlan
    {
        public string CatalogYear { get; set; }
        public string MajorCode { get; set; }
        public string MajorName { get; set; }

        // Maps semester key (e.g., "SU0", "FA1", "SP1") to ordered list of course codes
        public Dictionary<string, List<string>> Semesters { get; set; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public int ElectiveCreditsRequired { get; set; }
        public List<string> ApprovedElectiveCodes { get; set; } = new List<string>();
        public List<List<string>> EquivalentGroups { get; set; } = new List<List<string>>();

        public IEnumerable<string> GetAllCourses()
        {
            return Semesters.Values.SelectMany(c => c).Where(c => !string.IsNullOrWhiteSpace(c));
        }
    }
}