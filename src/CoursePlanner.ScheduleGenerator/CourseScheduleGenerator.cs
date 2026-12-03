using CoursePlanner.Data;
using CoursePlanner.Validation;

namespace CoursePlanner.ScheduleGenerator;

public sealed class CourseScheduleResult
{
    public Dictionary<string, List<string>> Semesters { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? FailedCourse { get; set; }
    public string? FailureReason { get; set; }
}

public sealed class CourseScheduleGenerator
{
    private const int CreditLimitPerSemester = 18;
    private const int MaximumYears = 8;
    private readonly Dictionary<string, Course> _coursesByCode;

    public CourseScheduleGenerator(Dictionary<string, Course> catalog)
    {
        _coursesByCode = catalog.Values
            .GroupBy(course => CourseCodeNormalizer.Normalize(course.CourseCode), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
    }

    public CourseScheduleResult Generate(IEnumerable<string> courseList, IEnumerable<string> alreadyTaken)
    {
        var result = new CourseScheduleResult();
        var completed = alreadyTaken
            .Select(CourseCodeNormalizer.Normalize)
            .Where(code => !string.IsNullOrEmpty(code))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        result.Semesters["SU0"] = completed
            .Where(_coursesByCode.ContainsKey)
            .Select(code => _coursesByCode[code].CourseCode)
            .ToList();

        var remaining = courseList
            .Select(CourseCodeNormalizer.Normalize)
            .Where(code => !string.IsNullOrEmpty(code) && !completed.Contains(code))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string code in remaining)
        {
            if (!_coursesByCode.ContainsKey(code))
            {
                result.FailedCourse = code;
                return result;
            }
        }

        for (int year = 1; year <= MaximumYears && remaining.Count > 0; year++)
        {
            ScheduleTerm($"FA{year}", "Fall", remaining, completed, result);
            ScheduleTerm($"SP{year}", "Spring", remaining, completed, result);
            ScheduleTerm($"SU{year}", "Summer", remaining, completed, result);
        }

        if (remaining.Count > 0)
        {
            result.FailedCourse = remaining.OrderBy(code => code, StringComparer.OrdinalIgnoreCase).First();
            var failedCourse = _coursesByCode[result.FailedCourse];
            var blockers = failedCourse.Requisites
                .SelectMany(requisite => requisite.Details
                    .Where(detail => !IsConcurrent(requisite, detail))
                    .Select(detail => CourseCodeNormalizer.Normalize(detail.RequiredCourseCode)))
                .Where(code => !string.IsNullOrEmpty(code) && !completed.Contains(code))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var alternative in failedCourse.Requisites.SelectMany(requisite => requisite.Alternatives))
            {
                var options = alternative.CourseGroups.Select(group => string.Join(" and ", group)).ToList();
                bool satisfied = alternative.CourseGroups.Any(group => group
                    .Select(CourseCodeNormalizer.Normalize)
                    .All(completed.Contains));
                if (!satisfied) blockers.Add($"one of {string.Join(" or ", options)}");
            }

            result.FailureReason = blockers.Count > 0
                ? $"Unmet prerequisites: {string.Join(", ", blockers)}."
                : "No offered term with an available semester credit slot was found.";
        }

        return result;
    }

    private void ScheduleTerm(
        string semester,
        string season,
        HashSet<string> remaining,
        HashSet<string> completed,
        CourseScheduleResult result)
    {
        var availableCodes = remaining
            .Where(code => IsOffered(_coursesByCode[code], season))
            .Where(code => HasPriorRequirements(_coursesByCode[code], completed))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int credits = 0;
        var scheduled = new List<string>();
        var scheduledCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string code in availableCodes.OrderBy(code => code, StringComparer.OrdinalIgnoreCase))
        {
            if (scheduledCodes.Contains(code)) continue;

            var concurrentGroup = GetConcurrentCourseGroup(code, availableCodes, completed);
            if (concurrentGroup == null) continue;

            int groupCredits = concurrentGroup
                .Where(groupCode => !scheduledCodes.Contains(groupCode))
                .Sum(groupCode => Math.Max(0, _coursesByCode[groupCode].Credits));
            if (credits + groupCredits > CreditLimitPerSemester) continue;

            foreach (string groupCode in concurrentGroup)
            {
                if (!scheduledCodes.Add(groupCode)) continue;
                scheduled.Add(_coursesByCode[groupCode].CourseCode);
                credits += Math.Max(0, _coursesByCode[groupCode].Credits);
                remaining.Remove(groupCode);
            }
        }

        if (scheduled.Count > 0)
        {
            result.Semesters[semester] = scheduled;
            foreach (string code in scheduled)
            {
                completed.Add(CourseCodeNormalizer.Normalize(code));
            }
        }
    }

    private static bool IsOffered(Course course, string season)
    {
        string offerings = $"{course.TermsOffered} {course.TermSessionCycle}";
        if (offerings.Contains("USR", StringComparison.OrdinalIgnoreCase) ||
            offerings.Contains("Upon Sufficient Request", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(offerings)) return true;
        if (offerings.Contains("EACH", StringComparison.OrdinalIgnoreCase)) return true;
        return offerings.Contains(season, StringComparison.OrdinalIgnoreCase) ||
               offerings.Contains(season == "Fall" ? "FA" : season == "Spring" ? "SP" : "SUM", StringComparison.OrdinalIgnoreCase);
    }

    private bool HasPriorRequirements(Course course, HashSet<string> completed)
    {
        bool priorDetailsSatisfied = course.Requisites
            .SelectMany(requisite => requisite.Details.Select(detail => (requisite, detail)))
            .Where(item => !IsConcurrent(item.requisite, item.detail))
            .All(item => completed.Contains(CourseCodeNormalizer.Normalize(item.detail.RequiredCourseCode)));
        bool priorAlternativesSatisfied = course.Requisites
            .SelectMany(requisite => requisite.Alternatives)
            .Where(alternative => !IsConcurrent(alternative.Timing))
            .All(alternative => alternative.CourseGroups.Any(group => group
                .Select(CourseCodeNormalizer.Normalize)
                .All(completed.Contains)));
        return priorDetailsSatisfied && priorAlternativesSatisfied;
    }

    private HashSet<string>? GetConcurrentCourseGroup(string courseCode, HashSet<string> available, HashSet<string> completed)
    {
        var group = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        pending.Enqueue(courseCode);

        while (pending.Count > 0)
        {
            string currentCode = pending.Dequeue();
            if (completed.Contains(currentCode) || !group.Add(currentCode)) continue;

            var course = _coursesByCode[currentCode];
            foreach (var item in course.Requisites.SelectMany(requisite =>
                         requisite.Details.Select(detail => (requisite, detail))))
            {
                if (!IsConcurrent(item.requisite, item.detail)) continue;

                string requiredCode = CourseCodeNormalizer.Normalize(item.detail.RequiredCourseCode);
                if (completed.Contains(requiredCode)) continue;
                if (!available.Contains(requiredCode)) return null;
                pending.Enqueue(requiredCode);
            }

            foreach (var alternative in course.Requisites.SelectMany(requisite => requisite.Alternatives)
                         .Where(alternative => IsConcurrent(alternative.Timing)))
            {
                if (alternative.CourseGroups.Any(option => option
                    .Select(CourseCodeNormalizer.Normalize)
                    .All(completed.Contains))) continue;

                var concurrentOption = alternative.CourseGroups.FirstOrDefault(option => option
                    .Select(CourseCodeNormalizer.Normalize)
                    .All(requiredCode => completed.Contains(requiredCode) || available.Contains(requiredCode)));
                if (concurrentOption == null) return null;

                foreach (string requiredCode in concurrentOption.Select(CourseCodeNormalizer.Normalize))
                {
                    if (!completed.Contains(requiredCode)) pending.Enqueue(requiredCode);
                }
            }
        }

        return group;
    }

    private static bool IsConcurrent(Requisite requisite, RequisiteDetail detail)
    {
        return IsConcurrent(detail.Timing) ||
               (requisite.Type ?? string.Empty).Contains("concurrent", StringComparison.OrdinalIgnoreCase) ||
               (requisite.Type ?? string.Empty).Contains("corequisite", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsConcurrent(string? timing)
    {
        return (timing ?? string.Empty).Contains("concurrent", StringComparison.OrdinalIgnoreCase);
    }
}
