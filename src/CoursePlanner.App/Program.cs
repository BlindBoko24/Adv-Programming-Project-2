using System.Text.RegularExpressions;
using CoursePlanner.Data;
using CoursePlanner.ListGenerator;
using CoursePlanner.ScheduleGenerator;
using CoursePlanner.Validation;

public class Program
{
    private const int MaximumGenerationAttempts = 5;

    public static void Main(string[] args)
    {
        var catalog = CourseCatalogCache.Instance;
        var majors = MajorRequirementsLoader.Load();
        var validator = new Validator(catalog);

        while (true)
        {
            Console.WriteLine();
            Console.WriteLine("Course Planner");
            Console.WriteLine("1. Validate a plan");
            Console.WriteLine("2. Generate a plan");
            Console.WriteLine("0. Exit");
            Console.Write("Choose an option: ");

            switch (Console.ReadLine()?.Trim())
            {
                case "1":
                    ValidatePlan(majors, validator);
                    break;
                case "2":
                    GeneratePlan(majors, catalog, validator);
                    break;
                case "0":
                    return;
                default:
                    Console.WriteLine("Please choose 1, 2, or 0.");
                    break;
            }
        }
    }

    private static void ValidatePlan(IReadOnlyList<MajorRequirements> majors, Validator validator)
    {
        var plan = ReadPlan();
        var major = majors.FirstOrDefault(item =>
            item.MajorCode.Equals(plan.MajorCode, StringComparison.OrdinalIgnoreCase) &&
            item.CatalogYear.Equals(plan.CatalogYear, StringComparison.OrdinalIgnoreCase));

        if (major == null)
        {
            Console.WriteLine($"NO: No requirements are loaded for {plan.MajorCode} {plan.CatalogYear}.");
            return;
        }

        var result = validator.ValidatePlan(plan.Semesters, major);
        Console.WriteLine(result.IsValid ? "YES" : $"NO: {result.Reason}");
    }

    private static StudentPlan ReadPlan()
    {
        Console.WriteLine("1. Read a Gilmore plan from a file");
        Console.WriteLine("2. Paste a Gilmore plan (enter DONE on a line by itself when finished)");
        Console.Write("Choose input type: ");

        if (Console.ReadLine()?.Trim() == "1")
        {
            Console.Write("Plan file path: ");
            string? path = Console.ReadLine()?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                throw new FileNotFoundException("The selected plan file does not exist.", path);
            }

            return PlanParser.ParseFile(path);
        }

        var lines = new List<string>();
        string? line;
        while ((line = Console.ReadLine()) != null && !line.Equals("DONE", StringComparison.OrdinalIgnoreCase))
        {
            lines.Add(line);
        }

        return PlanParser.Parse(string.Join(Environment.NewLine, lines));
    }

    private static void GeneratePlan(IReadOnlyList<MajorRequirements> majors, Dictionary<string, Course> catalog, Validator validator)
    {
        var major = SelectMajor(majors);
        if (major == null) return;

        Console.Write("Courses already completed (comma or space separated; leave blank if none): ");
        var completed = (Console.ReadLine() ?? string.Empty)
            .Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(CourseCodeNormalizer.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var excludedCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var listGenerator = new CourseListGenerator(catalog, validator);
        var scheduleGenerator = new CourseScheduleGenerator(catalog);

        for (int attempt = 1; attempt <= MaximumGenerationAttempts; attempt++)
        {
            Console.WriteLine($"Generating plan (attempt {attempt} of {MaximumGenerationAttempts})...");
            IReadOnlyList<string> courseList;
            try
            {
                courseList = listGenerator.Generate(major, completed, excludedCourses);
            }
            catch (InvalidOperationException exception)
            {
                Console.WriteLine($"Unable to build a course list: {exception.Message}");
                return;
            }

            var listValidation = validator.ValidateList(courseList, major);
            if (!listValidation.IsValid)
            {
                Console.WriteLine($"Unable to build a course list: {listValidation.Reason}");
                return;
            }

            var schedule = scheduleGenerator.Generate(courseList, completed);
            if (!string.IsNullOrEmpty(schedule.FailedCourse))
            {
                string failedCourse = CourseCodeNormalizer.Normalize(schedule.FailedCourse);
                bool isRequired = major.RequiredCourses
                    .Select(CourseCodeNormalizer.Normalize)
                    .Any(code => code.Equals(failedCourse, StringComparison.OrdinalIgnoreCase));
                if (isRequired || completed.Contains(failedCourse))
                {
                    Console.WriteLine($"Could not schedule required course {schedule.FailedCourse}. {schedule.FailureReason} Generation stopped without excluding a required or completed course.");
                    return;
                }

                excludedCourses.Add(failedCourse);
                Console.WriteLine($"Could not place {schedule.FailedCourse} ({schedule.FailureReason}); excluding it and retrying.");
                continue;
            }

            var validation = validator.ValidatePlan(schedule.Semesters, major);
            if (!validation.IsValid)
            {
                Console.WriteLine($"Generated schedule did not pass validation: {validation.Reason}");
                return;
            }

            Console.WriteLine(FormatGilmorePlan(major, schedule.Semesters));
            return;
        }

        Console.WriteLine($"Could not generate a valid schedule after {MaximumGenerationAttempts} attempts. Excluded courses: {string.Join(", ", excludedCourses)}");
    }

    private static MajorRequirements? SelectMajor(IReadOnlyList<MajorRequirements> majors)
    {
        Console.WriteLine("Available majors:");
        for (int i = 0; i < majors.Count; i++)
        {
            Console.WriteLine($"{i + 1}. {majors[i].MajorName} ({majors[i].MajorCode}, {majors[i].CatalogYear})");
        }

        Console.Write("Choose a major: ");
        if (int.TryParse(Console.ReadLine(), out int choice) && choice >= 1 && choice <= majors.Count)
        {
            return majors[choice - 1];
        }

        Console.WriteLine("Invalid major selection.");
        return null;
    }

    private static string FormatGilmorePlan(MajorRequirements major, Dictionary<string, List<string>> semesters)
    {
        var lines = new List<string> { $"MAJOR {major.CatalogYear} {major.MajorCode} {major.MajorName}" };
        foreach (var semester in semesters)
        {
            lines.Add($"{semester.Key} {string.Join(" ", semester.Value.Select(FormatCourseCode))}".TrimEnd());
        }

        lines.Add("END");
        lines.Add($"{major.RequiredElectiveCredits} {string.Join(" ", major.ApprovedElectives.OrderBy(code => code, StringComparer.OrdinalIgnoreCase).Select(FormatCourseCode))}".TrimEnd());
        lines.Add("EQUIVALENTS");
        lines.AddRange(major.EquivalentGroups.Select(group => string.Join(" ", group.OrderBy(code => code, StringComparer.OrdinalIgnoreCase).Select(FormatCourseCode))));
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatCourseCode(string code)
    {
        string normalized = CourseCodeNormalizer.Normalize(code);
        var match = Regex.Match(normalized, @"^([A-Z]+)(.+)$");
        return match.Success ? $"{match.Groups[1].Value}-{match.Groups[2].Value}" : code;
    }
}