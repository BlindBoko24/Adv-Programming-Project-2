using CoursePlanner.Data;
using CoursePlanner.Validation;

namespace CoursePlanner.ListGenerator;

public sealed class CourseListGenerator
{
    private readonly Dictionary<string, Course> _coursesByCode;
    private readonly Validator _validator;

    public CourseListGenerator(Dictionary<string, Course> catalog, Validator validator)
    {
        _coursesByCode = catalog.Values
            .GroupBy(course => CourseCodeNormalizer.Normalize(course.CourseCode), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        _validator = validator;
    }

    public IReadOnlyList<string> Generate(
        MajorRequirements major,
        IEnumerable<string> alreadyTaken,
        IEnumerable<string> excludedCourses)
    {
        var excluded = excludedCourses
            .Select(CourseCodeNormalizer.Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taken = alreadyTaken
            .Select(CourseCodeNormalizer.Normalize)
            .Where(code => !string.IsNullOrEmpty(code))
            .ToList();

        var required = major.RequiredCourses
            .Select(CourseCodeNormalizer.Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var equivalentGroups = major.EquivalentGroups
            .Select(group => group.Select(CourseCodeNormalizer.Normalize)
                .ToHashSet(StringComparer.OrdinalIgnoreCase))
            .ToList();

        foreach (string code in required.Where(code => !equivalentGroups.Any(group => group.Contains(code))).Concat(taken))
        {
            AddRequiredCourse(code, excluded, selected);
        }

        foreach (var group in equivalentGroups)
        {
            if (group.Overlaps(selected)) continue;

            string? substitute = group
                .Where(code => !excluded.Contains(code) && _coursesByCode.ContainsKey(code))
                .Where(code => CanMeetPrerequisites(code, selected))
                .OrderByDescending(GetCredits)
                .ThenBy(code => code, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (substitute == null)
            {
                throw new InvalidOperationException($"No available course remains for equivalent requirement: {string.Join(", ", group)}.");
            }

            selected.Add(substitute);
        }

        int totalCredits = selected.Sum(GetCredits);
        var approvedElectives = major.ApprovedElectives
            .Select(CourseCodeNormalizer.Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int electiveCredits = selected
            .Where(code => approvedElectives.Contains(code) && !required.Contains(code))
            .Sum(GetCredits);

        foreach (string elective in major.ApprovedElectives
                     .Select(CourseCodeNormalizer.Normalize)
                     .Where(code => !string.IsNullOrEmpty(code) && !excluded.Contains(code) && !selected.Contains(code))
                     .Where(_coursesByCode.ContainsKey)
                     .Where(code => CanMeetPrerequisites(code, selected))
                     .OrderByDescending(GetCredits)
                     .ThenBy(code => code, StringComparer.OrdinalIgnoreCase))
        {
            if (totalCredits >= major.MinimumTotalCredits && electiveCredits >= major.RequiredElectiveCredits)
            {
                break;
            }

            selected.Add(elective);
            int credits = GetCredits(elective);
            totalCredits += credits;
            electiveCredits += credits;
        }

        if (electiveCredits < major.RequiredElectiveCredits || totalCredits < major.MinimumTotalCredits)
        {
            throw new InvalidOperationException(
                $"Approved electives cannot meet the credit requirements (elective credits {electiveCredits}/{major.RequiredElectiveCredits}; total credits {totalCredits}/{major.MinimumTotalCredits}).");
        }

        var result = selected.Select(code => _coursesByCode[code].CourseCode).ToList();
        var validation = _validator.ValidateList(result, major);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(validation.Reason);
        }

        return result;
    }

    private bool CanMeetPrerequisites(string courseCode, HashSet<string> selected)
    {
        var course = RequireCourse(courseCode);
        foreach (var requisite in course.Requisites)
        {
            foreach (var detail in requisite.Details)
            {
                string requiredCode = CourseCodeNormalizer.Normalize(detail.RequiredCourseCode);
                if (!string.IsNullOrEmpty(requiredCode) && !selected.Contains(requiredCode)) return false;
            }

            foreach (var alternative in requisite.Alternatives)
            {
                if (!alternative.CourseGroups.Any(group => group
                    .Select(CourseCodeNormalizer.Normalize)
                    .All(selected.Contains))) return false;
            }
        }

        return true;
    }

    private void AddRequiredCourse(string code, HashSet<string> excluded, HashSet<string> selected)
    {
        string normalized = CourseCodeNormalizer.Normalize(code);
        if (excluded.Contains(normalized))
        {
            throw new InvalidOperationException($"Required or completed course {normalized} was excluded and cannot be used.");
        }

        RequireCourse(normalized);
        selected.Add(normalized);
    }

    private Course RequireCourse(string normalizedCode)
    {
        if (_coursesByCode.TryGetValue(normalizedCode, out var course)) return course;
        throw new InvalidOperationException($"Course {normalizedCode} is not present in the course catalog.");
    }

    private int GetCredits(string normalizedCode) => RequireCourse(normalizedCode).Credits;
}
