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
                    ValidatePlan(validator);
                    break;
                case "2":
                    GeneratePlan(catalog, validator);
                    break;
                case "0":
                    return;
                default:
                    Console.WriteLine("Please choose 1, 2, or 0.");
                    break;
            }
        }
    }

    private static void ValidatePlan(Validator validator)
    {
        IReadOnlyList<MajorRequirements> majors;
        try
        {
            majors = MajorRequirementsLoader.Load();
        }
        catch (IOException exception)
        {
            Console.WriteLine($"Could not load major requirements: {exception.Message}");
            return;
        }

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

    private static void GeneratePlan(Dictionary<string, Course> databaseCatalog, Validator validator)
    {
        string? csvPath = ReadCourseCsvPath();
        if (csvPath == null) return;

        MajorCatalog csvCatalog;
        Dictionary<string, Course> runtimeCatalog;
        try
        {
            csvCatalog = CourseCsvLoader.Load(csvPath);
            runtimeCatalog = MajorCatalogIntegration.BuildCourseCatalog(csvCatalog, databaseCatalog.Values);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not load the course CSV: {exception.Message}");
            return;
        }

        var generationValidator = new Validator(runtimeCatalog);
        string majorCode = ReadText("Major code", InferMajorCode(csvPath));
        string catalogYear = ReadText("Catalog year", "2026");
        string defaultMajorName = majorCode.Equals("BSEE", StringComparison.OrdinalIgnoreCase)
            ? "Bachelor of Science in Electrical Engineering"
            : csvCatalog.Name;
        string majorName = ReadText("Major name", defaultMajorName);
        csvCatalog.ElectiveCredits = ReadCreditRequirement("Elective credits required", 9);
        csvCatalog.MinimumTotalCredits = ReadCreditRequirement("Minimum total credits required", 124);

        var major = new MajorRequirements
        {
            CatalogYear = catalogYear,
            MajorCode = majorCode,
            MajorName = majorName,
            RequiredCourses = csvCatalog.Courses.Values
                .Where(course => course.Required)
                .Select(course => CourseCodeNormalizer.Normalize(course.Code))
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            RequiredElectiveCredits = decimal.ToInt32(csvCatalog.ElectiveCredits),
            ApprovedElectives = csvCatalog.Courses.Values
                .Where(course => course.ApprovedElective && !course.Required)
                .Select(course => CourseCodeNormalizer.Normalize(course.Code))
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            MinimumTotalCredits = decimal.ToInt32(csvCatalog.MinimumTotalCredits)
        };

        var completed = ReadCourseCodes("Courses already completed (comma or space separated; blank for none): ");
        var excludedCourses = ReadCourseCodes("Courses to exclude (comma or space separated; blank for none): ")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listGenerator = new CourseListGenerator(csvCatalog, courseCodes =>
        {
            var validation = generationValidator.ValidateList(courseCodes, major);
            return (validation.IsValid, validation.Reason);
        });
        var scheduleGenerator = new CourseScheduleGenerator(runtimeCatalog);

        for (int attempt = 1; attempt <= MaximumGenerationAttempts; attempt++)
        {
            Console.WriteLine($"Generating plan (attempt {attempt} of {MaximumGenerationAttempts})...");
            var listResult = listGenerator.Generate(completed, excludedCourses);
            if (!listResult.Success)
            {
                Console.WriteLine($"Unable to build a course list: {listResult.Reason}");
                return;
            }

            foreach (string warning in listResult.Warnings)
            {
                Console.WriteLine($"Note: {warning}");
            }

            IReadOnlyList<string> courseList = listResult.Courses;
            var listValidation = generationValidator.ValidateList(courseList, major);
            if (!listValidation.IsValid)
            {
                Console.WriteLine($"Unable to build a course list: {listValidation.Reason}");
                return;
            }

            var schedule = scheduleGenerator.Generate(courseList, completed);
            if (!string.IsNullOrEmpty(schedule.FailedCourse))
            {
                string failedCourse = CourseCodeNormalizer.Normalize(schedule.FailedCourse);
                bool isRequired = csvCatalog.Courses.TryGetValue(CourseCodes.Normalize(failedCourse), out var failedCatalogCourse) &&
                                  failedCatalogCourse.Required;
                if (isRequired || completed.Contains(failedCourse))
                {
                    Console.WriteLine($"Could not schedule required course {schedule.FailedCourse}. {schedule.FailureReason} Generation stopped without excluding a required or completed course.");
                    return;
                }

                excludedCourses.Add(failedCourse);
                Console.WriteLine($"Could not place {schedule.FailedCourse} ({schedule.FailureReason}); excluding it and retrying.");
                continue;
            }

            var validation = generationValidator.ValidatePlan(schedule.Semesters, major);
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

    private static string ReadText(string label, string defaultValue)
    {
        Console.Write($"{label} (Enter for {defaultValue}): ");
        string? value = Console.ReadLine()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value;
    }

    private static int ReadCreditRequirement(string label, int defaultValue)
    {
        while (true)
        {
            Console.Write($"{label} (Enter for {defaultValue}): ");
            string? value = Console.ReadLine()?.Trim();
            if (string.IsNullOrWhiteSpace(value)) return defaultValue;
            if (int.TryParse(value, out int credits) && credits >= 0) return credits;
            Console.WriteLine("Enter a whole number of 0 or greater.");
        }
    }

    private static string InferMajorCode(string csvPath)
    {
        var match = Regex.Match(Path.GetFileName(csvPath), @"(?:^|_)((?:BS|BA)[A-Z]{2,4})(?:_|\b)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : "MAJOR";
    }

    private static List<string> ReadCourseCodes(string prompt)
    {
        Console.Write(prompt);
        return (Console.ReadLine() ?? string.Empty)
            .Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(CourseCodeNormalizer.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? ReadCourseCsvPath()
    {
        Console.Write("Absolute path to the course CSV file: ");
        string? path = Console.ReadLine()?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path))
        {
            Console.WriteLine("A CSV file path is required.");
            return null;
        }

        if (!Path.IsPathRooted(path))
        {
            Console.WriteLine("Enter an absolute path to the CSV file.");
            return null;
        }

        if (!File.Exists(path))
        {
            Console.WriteLine($"Course CSV file not found: {path}");
            return null;
        }

        return path;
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