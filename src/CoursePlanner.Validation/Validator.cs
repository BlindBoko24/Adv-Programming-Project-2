using CoursePlanner.Data;
using CoursePlanner.Validation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CoursePlanner.Validation
{
    public interface IValidator
    {
        ValidationResult ValidateList(IEnumerable<string> courseList, MajorRequirements major);
        ValidationResult ValidatePlan(Dictionary<string, List<string>> semesterPlan, MajorRequirements major);
    }

    public class Validator : IValidator
    {
        private readonly Dictionary<string, Course> _catalog;
        private readonly Dictionary<string, Course> _normalizedCatalog;

        public Validator(Dictionary<string, Course> catalog = null)
        {
            _catalog = catalog ?? CourseCatalogCache.Instance ?? new Dictionary<string, Course>();

            // Build normalized index for O(1) lookup whether inputs use "ME-2222", "ME 2222", or "ME2222"
            _normalizedCatalog = new Dictionary<string, Course>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _catalog)
            {
                var course = kvp.Value;
                string normKey = CourseCodeNormalizer.Normalize(course.CourseCode ?? course.Id);
                if (!string.IsNullOrEmpty(normKey) && !_normalizedCatalog.ContainsKey(normKey))
                {
                    _normalizedCatalog[normKey] = course;
                }
            }
        }

        /// <summary>
        /// Validates that a raw list of courses covers all required courses, electives, and credit limits.
        /// </summary>
        public ValidationResult ValidateList(IEnumerable<string> courseList, MajorRequirements major)
        {
            if (courseList == null) return ValidationResult.Failure("Course list cannot be null.");
            if (major == null) return ValidationResult.Failure("Major requirements cannot be null.");

            var errors = new List<string>();
            var normalizedList = new HashSet<string>(
                courseList.Select(CourseCodeNormalizer.Normalize).Where(c => !string.IsNullOrEmpty(c)),
                StringComparer.OrdinalIgnoreCase
            );

            // 1. Check all required core courses
            foreach (var required in major.RequiredCourses)
            {
                string normReq = CourseCodeNormalizer.Normalize(required);
                if (!IsRequirementSatisfied(normReq, normalizedList, major.EquivalentGroups))
                {
                    errors.Add($"Missing required course: {required}");
                }
            }

            // 2. Count Credits and Validate Electives
            int totalCredits = 0;
            int electiveCredits = 0;

            foreach (var code in normalizedList)
            {
                int credits = GetCourseCredits(code);
                totalCredits += credits;

                bool isRequired = major.RequiredCourses.Any(r => CourseCodeNormalizer.Normalize(r).Equals(code, StringComparison.OrdinalIgnoreCase));

                if (!isRequired)
                {
                    if (major.ApprovedElectives.Contains(code))
                    {
                        electiveCredits += credits;
                    }
                    else
                    {
                        errors.Add($"Course {code} is not an approved elective or required course for {major.MajorCode}");
                    }
                }
            }

            // 3. Verify Elective & Total Credit Thresholds
            if (electiveCredits < major.RequiredElectiveCredits)
            {
                errors.Add($"Insufficient elective credits: earned {electiveCredits}, required {major.RequiredElectiveCredits}");
            }

            if (totalCredits < major.MinimumTotalCredits)
            {
                errors.Add($"Insufficient total credits: earned {totalCredits}, required {major.MinimumTotalCredits}");
            }

            return errors.Count == 0 ? ValidationResult.Success() : ValidationResult.Failure(errors);
        }

        /// <summary>
        /// Validates a sequenced schedule across terms (prerequisites, no duplicates, term cycles).
        /// </summary>
        public ValidationResult ValidatePlan(Dictionary<string, List<string>> semesterPlan, MajorRequirements major)
        {
            if (semesterPlan == null) return ValidationResult.Failure("Semester plan cannot be null.");

            var errors = new List<string>();
            var allCourses = semesterPlan.Values.SelectMany(c => c)
                                                .Select(CourseCodeNormalizer.Normalize)
                                                .Where(c => !string.IsNullOrEmpty(c))
                                                .ToList();

            // 1. First run ValidateList
            var listResult = ValidateList(allCourses, major);
            if (!listResult.IsValid)
            {
                errors.AddRange(listResult.ErrorMessages);
            }

            // 2. Check for Duplicate Courses across terms
            var seenCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var completedCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Canonical order of semesters
            var orderedSemesters = semesterPlan.OrderBy(kvp => GetSemesterSortKey(kvp.Key)).ToList();

            foreach (var kvp in orderedSemesters)
            {
                string semester = kvp.Key;
                var currentTermCourses = kvp.Value.Select(CourseCodeNormalizer.Normalize)
                                                   .Where(c => !string.IsNullOrEmpty(c))
                                                   .ToList();

                foreach (var courseCode in currentTermCourses)
                {
                    // Duplicate check
                    if (seenCourses.Contains(courseCode))
                    {
                        errors.Add($"Duplicate course detected: {courseCode} is scheduled more than once (found in {semester})");
                    }
                    seenCourses.Add(courseCode);

                    // Term cycle check (e.g., FA vs SP)
                    if (!IsOfferedInTerm(courseCode, semester))
                    {
                        errors.Add($"Course {courseCode} is not offered in semester term {semester}");
                    }

                    // Prerequisite check
                    var prereqErrors = CheckPrerequisites(courseCode, semester, completedCourses, currentTermCourses);
                    errors.AddRange(prereqErrors);
                }

                // Add current term courses to completed set for subsequent terms
                foreach (var c in currentTermCourses)
                {
                    completedCourses.Add(c);
                }
            }

            return errors.Count == 0 ? ValidationResult.Success() : ValidationResult.Failure(errors);
        }

        // Requires the hyphen: real syntax is "EE-2221"; rule names like "REAR3153" must NOT match.
        private static readonly Regex CodeRx = new Regex(@"\b[A-Za-z]{2,4}-\d{4}[A-Za-z]?\b", RegexOptions.Compiled);
        private static readonly Regex GroupHeaderRx = new Regex(@"^\s*Take\s+(\d+|all)\s+groups?\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // PRINT "..." messages, "(2670)" Ids, and grade clauses are noise
        private static readonly Regex NoiseRx = new Regex(
            @"PRINT\s+""[^""]*""|\(\d+\)|Minimum\s+grade\s+[A-Za-z,]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private sealed record SyntaxGroup(List<string> Codes, bool AnyOf, int CreditsNeeded = 0);

        private static (int Needed, List<SyntaxGroup> Groups, bool Unverifiable) ParseSyntax(string syntax)
        {
            int needed = 1;
            bool all = false, unverifiable = false;
            var groups = new List<SyntaxGroup>();

            foreach (var raw in (syntax ?? "").Split('#'))
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;

                var header = GroupHeaderRx.Match(raw);
                if (header.Success)
                {
                    all = header.Groups[1].Value.Equals("all", StringComparison.OrdinalIgnoreCase);
                    if (!all) needed = int.Parse(header.Groups[1].Value);
                    continue;
                }

                string chunk = NoiseRx.Replace(raw, " ");
                var codes = CodeRx.Matches(chunk)
                                  .Select(m => CourseCodeNormalizer.Normalize(m.Value))
                                  .Distinct().ToList();

                // No course code = test score, "Take 0 courses", "From rule ...", "Take 9 credits; From Subject ..."
                // The validator can't check these, so the whole requirement is skipped.
                if (codes.Count == 0) { unverifiable = true; continue; }

                // "A B or C" = any one of them; no "or" = all of them
                var cr = Regex.Match(chunk, @"Take\s+(\d+)\s+credits?\s*;\s*From\s+courses\b", RegexOptions.IgnoreCase);
                int creditsNeeded = cr.Success ? int.Parse(cr.Groups[1].Value) : 0;

                groups.Add(new SyntaxGroup(codes,
                    cr.Success || Regex.IsMatch(chunk, @"\bor\b", RegexOptions.IgnoreCase),
                    creditsNeeded));
            }

            if (all) needed = groups.Count;
            return (Math.Min(needed, groups.Count), groups, unverifiable);
        }

        private List<string> CheckPrerequisites(string courseCode, string semester,
            HashSet<string> completed, List<string> concurrent)
        {
            var errors = new List<string>();
            if (!_normalizedCatalog.TryGetValue(courseCode, out var course) || course.Requisites == null)
                return errors;

            foreach (var req in course.Requisites)
                foreach (var detail in req.Details)
                {
                    // MinimumGrade holds Enforcement: "required" or "recommended"
                    if (detail.MinimumGrade?.IndexOf("recommend", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    var (needed, groups, unverifiable) = ParseSyntax(detail.RequiredCourseCode);
                    if (unverifiable || groups.Count == 0) continue;

                    // previous = earlier term only; concurrent / previousOrConcurrent = same term allowed too
                    bool allowSameTerm = !string.Equals(detail.Timing ?? "previous", "previous",
                                                        StringComparison.OrdinalIgnoreCase);

                    bool CodeMet(string code) =>
                        code == courseCode ||
                        completed.Contains(code) ||
                        (allowSameTerm && concurrent.Contains(code));

                    int CreditsOf(string code) => _normalizedCatalog.TryGetValue(code, out var c) ? c.Credits : 0;

                    bool GroupMet(SyntaxGroup g) =>
                        g.CreditsNeeded > 0 ? g.Codes.Where(CodeMet).Sum(CreditsOf) >= g.CreditsNeeded
                        : g.AnyOf ? g.Codes.Any(CodeMet)
                                            : g.Codes.All(CodeMet);

                    if (groups.Count(GroupMet) < needed)
                    {
                        string options = string.Join(" OR ", groups.Select(g =>
                            "(" + string.Join(g.AnyOf ? " | " : " + ", g.Codes) + ")"));
                        errors.Add($"Prerequisite unsatisfied for {courseCode} in {semester}: requires {options}" +
                                   (allowSameTerm ? " (same term allowed)" : " in an earlier term"));
                    }
                }
            return errors;
        }


        private bool IsRequirementSatisfied(string requiredCode, HashSet<string> takenCourses, List<HashSet<string>> equivalents)
        {
            if (takenCourses.Contains(requiredCode)) return true;

            // Check equivalent/swappable groups
            foreach (var group in equivalents)
            {
                if (group.Contains(requiredCode))
                {
                    if (group.Any(takenCourses.Contains)) return true;
                }
            }

            return false;
        }

        private int GetCourseCredits(string courseCode)
        {
            if (_normalizedCatalog.TryGetValue(courseCode, out var course))
            {
                return course.Credits > 0 ? course.Credits : 3; // Default 3 if unlisted
            }
            return 3;
        }

        private bool IsOfferedInTerm(string courseCode, string semester)
        {
            // Placeholder: When Person A adds termSessionCycle to Course, evaluate here.
            // Currently defaults to true to allow flexible scheduling across FA/SP/SU.
            return true;
        }

        private int GetSemesterSortKey(string semester)
        {
            string s = semester.ToUpperInvariant().Trim();
            if (s.StartsWith("SU0")) return 0;
            if (s.StartsWith("FA1")) return 10;
            if (s.StartsWith("SP1")) return 20;
            if (s.StartsWith("SU1")) return 25;
            if (s.StartsWith("FA2")) return 30;
            if (s.StartsWith("SP2")) return 40;
            if (s.StartsWith("SU2")) return 45;
            if (s.StartsWith("FA3")) return 50;
            if (s.StartsWith("SP3")) return 60;
            if (s.StartsWith("SU3")) return 65;
            if (s.StartsWith("FA4")) return 70;
            if (s.StartsWith("SP4")) return 80;
            return 999;
        }
    }
}