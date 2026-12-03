using CoursePlanner.Data;
using CoursePlanner.Validation;
using System;
using System.Collections.Generic;
using System.Linq;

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

        private List<string> CheckPrerequisites(string courseCode, string semester, HashSet<string> completedCourses, List<string> concurrentCourses)
        {
            var errors = new List<string>();
            if (!_normalizedCatalog.TryGetValue(courseCode, out var course) || course.Requisites == null)
            {
                return errors;
            }

            foreach (var req in course.Requisites)
            {
                foreach (var alternative in req.Alternatives)
                {
                    bool isConcurrentAlternative = (alternative.Timing ?? string.Empty).Contains("concurrent", StringComparison.OrdinalIgnoreCase);
                    bool satisfied = alternative.CourseGroups.Any(group => group
                        .Select(CourseCodeNormalizer.Normalize)
                        .All(reqCode => completedCourses.Contains(reqCode) ||
                                        (isConcurrentAlternative && concurrentCourses.Contains(reqCode))));
                    if (!satisfied)
                    {
                        string options = string.Join(" or ", alternative.CourseGroups.Select(group => string.Join(" and ", group)));
                        errors.Add($"Prerequisite unsatisfied for {courseCode} in {semester}: requires {options}");
                    }
                }

                foreach (var detail in req.Details)
                {
                    string reqCode = CourseCodeNormalizer.Normalize(detail.RequiredCourseCode);
                    if (string.IsNullOrEmpty(reqCode)) continue;

                    bool isConcurrent = (detail.Timing ?? string.Empty).Contains("concurrent", StringComparison.OrdinalIgnoreCase) ||
                                        ((detail.Timing ?? string.Empty).Length == 0 &&
                                         (req.Type.IndexOf("Corequisite", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                          req.Type.IndexOf("Concurrent", StringComparison.OrdinalIgnoreCase) >= 0));

                    // Prerequisite: must be strictly completed in a PRIOR semester
                    if (isConcurrent)
                    {
                        // Corequisite: Can be taken concurrently in the SAME semester OR completed prior
                        bool satisfied = completedCourses.Contains(reqCode) || concurrentCourses.Contains(reqCode);
                        if (!satisfied)
                        {
                            errors.Add($"Corequisite missing for {courseCode} in {semester}: requires {detail.RequiredCourseCode}");
                        }
                    }
                    else
                    {
                        // Standard Prerequisite: Must be completed in a PRIOR semester
                        if (!completedCourses.Contains(reqCode))
                        {
                            errors.Add($"Prerequisite unsatisfied for {courseCode} in {semester}: requires {detail.RequiredCourseCode} in an earlier semester");
                        }
                    }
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
            return _normalizedCatalog.TryGetValue(courseCode, out var course) ? course.Credits : 3;
        }

        private bool IsOfferedInTerm(string courseCode, string semester)
        {
            if (semester.Equals("SU0", StringComparison.OrdinalIgnoreCase)) return true;
            if (!_normalizedCatalog.TryGetValue(courseCode, out var course)) return true;

            string offerings = $"{course.TermsOffered} {course.TermSessionCycle}";
            if (string.IsNullOrWhiteSpace(offerings)) return true;
            if (offerings.Contains("USR", StringComparison.OrdinalIgnoreCase) ||
                offerings.Contains("Upon Sufficient Request", StringComparison.OrdinalIgnoreCase)) return true;
            if (offerings.Contains("EACH", StringComparison.OrdinalIgnoreCase)) return true;

            string term = semester.ToUpperInvariant();
            if (term.StartsWith("FA", StringComparison.Ordinal))
            {
                return offerings.Contains("Fall", StringComparison.OrdinalIgnoreCase) ||
                       offerings.Contains("FALL", StringComparison.OrdinalIgnoreCase) ||
                       offerings.Contains("FA", StringComparison.OrdinalIgnoreCase);
            }
            if (term.StartsWith("SP", StringComparison.Ordinal))
            {
                return offerings.Contains("Spring", StringComparison.OrdinalIgnoreCase) ||
                       offerings.Contains("SPR", StringComparison.OrdinalIgnoreCase) ||
                       offerings.Contains("SP", StringComparison.OrdinalIgnoreCase);
            }
            if (term.StartsWith("SU", StringComparison.Ordinal))
            {
                return offerings.Contains("Summer", StringComparison.OrdinalIgnoreCase) ||
                       offerings.Contains("SUM", StringComparison.OrdinalIgnoreCase) ||
                       offerings.Contains("SU", StringComparison.OrdinalIgnoreCase);
            }

            return false;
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