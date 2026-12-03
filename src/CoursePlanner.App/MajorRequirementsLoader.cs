using CoursePlanner.Validation;

internal static class MajorRequirementsLoader
{
    public static IReadOnlyList<MajorRequirements> Load()
    {
        var requirements = new List<MajorRequirements>();
        foreach (string file in FindRequirementFiles())
        {
            var plan = PlanParser.ParseFile(file);
            if (string.IsNullOrWhiteSpace(plan.MajorCode) || string.IsNullOrWhiteSpace(plan.CatalogYear))
            {
                continue;
            }

            requirements.Add(new MajorRequirements
            {
                CatalogYear = plan.CatalogYear,
                MajorCode = plan.MajorCode,
                MajorName = plan.MajorName,
                RequiredCourses = plan.GetAllCourses()
                    .Select(CourseCodeNormalizer.Normalize)
                    .Where(code => !string.IsNullOrEmpty(code))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase),
                RequiredElectiveCredits = plan.ElectiveCreditsRequired,
                ApprovedElectives = plan.ApprovedElectiveCodes
                    .Select(CourseCodeNormalizer.Normalize)
                    .Where(code => !string.IsNullOrEmpty(code))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase),
                EquivalentGroups = plan.EquivalentGroups
                    .Select(group => group.Select(CourseCodeNormalizer.Normalize)
                        .Where(code => !string.IsNullOrEmpty(code))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase))
                    .Where(group => group.Count > 0)
                    .ToList()
            });
        }

        if (requirements.Count == 0)
        {
            throw new FileNotFoundException("No major requirement files in Gilmore format were found.");
        }

        return requirements
            .DistinctBy(major => $"{major.MajorCode}|{major.CatalogYear}", StringComparer.OrdinalIgnoreCase)
            .OrderBy(major => major.MajorCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(major => major.CatalogYear, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> FindRequirementFiles()
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
            {
                string outputDirectory = Path.Combine(directory.FullName, "MajorRequirements");
                if (Directory.Exists(outputDirectory)) directories.Add(outputDirectory);

                string sourceDirectory = Path.Combine(directory.FullName, "Additional Files");
                if (Directory.Exists(sourceDirectory)) directories.Add(sourceDirectory);
            }
        }

        return directories
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.txt", SearchOption.TopDirectoryOnly))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
    }
}
