using CoursePlanner.Data;
using CoursePlanner.ListGenerator;

internal static class MajorCatalogIntegration
{
    public static Dictionary<string, Course> BuildCourseCatalog(MajorCatalog majorCatalog, IEnumerable<Course> databaseCourses)
    {
        foreach (Course course in databaseCourses)
        {
            string code = CourseCodes.Normalize(course.CourseCode);
            if (code.Length == 0) continue;

            var databasePrerequisites = ToClauses(course.Requisites, concurrent: false);
            var databaseCorequisites = ToClauses(course.Requisites, concurrent: true);
            if (majorCatalog.Courses.TryGetValue(code, out var csvCourse))
            {
                majorCatalog.Courses[code] = csvCourse with
                {
                    Credits = csvCourse.Credits > 0 ? csvCourse.Credits : course.Credits,
                    Terms = string.IsNullOrWhiteSpace(csvCourse.Terms)
                        ? !string.IsNullOrWhiteSpace(course.TermsOffered) ? course.TermsOffered : course.TermSessionCycle ?? ""
                        : csvCourse.Terms,
                    Prereqs = csvCourse.Prereqs.Count > 0 ? csvCourse.Prereqs : databasePrerequisites,
                    Coreqs = csvCourse.Coreqs.Count > 0 ? csvCourse.Coreqs : databaseCorequisites
                };
            }
            else
            {
                majorCatalog.Courses.Add(code, new CatalogCourse(
                    code,
                    course.Title ?? "",
                    course.Credits,
                    !string.IsNullOrWhiteSpace(course.TermsOffered) ? course.TermsOffered : course.TermSessionCycle ?? "",
                    Required: false,
                    Prereqs: databasePrerequisites,
                    Coreqs: databaseCorequisites));
            }
        }

        return majorCatalog.Courses.Values.ToDictionary(
            course => CourseCodes.Normalize(course.Code),
            ToCourse,
            StringComparer.OrdinalIgnoreCase);
    }

    private static Course ToCourse(CatalogCourse catalogCourse)
    {
        if (catalogCourse.Credits != decimal.Truncate(catalogCourse.Credits))
        {
            throw new InvalidDataException($"Course {catalogCourse.Code} has a fractional credit value, which the course planner cannot schedule.");
        }

        return new Course
        {
            Id = catalogCourse.Code,
            CourseCode = catalogCourse.Code,
            Title = catalogCourse.Name,
            Credits = decimal.ToInt32(catalogCourse.Credits),
            TermsOffered = catalogCourse.Terms,
            Requisites = ToRequisites(catalogCourse.Prereqs, catalogCourse.Coreqs)
        };
    }

    private static List<Requisite> ToRequisites(
        List<List<List<string>>> prerequisites,
        List<List<List<string>>> corequisites)
    {
        var requisites = new List<Requisite>();
        AddRequisites(requisites, prerequisites, "Prerequisite", "previous");
        AddRequisites(requisites, corequisites, "Corequisite", "concurrent");
        return requisites;
    }

    private static void AddRequisites(
        List<Requisite> requisites,
        List<List<List<string>>> clauses,
        string type,
        string timing)
    {
        foreach (var clause in clauses)
        {
            if (clause.Count > 1)
            {
                requisites.Add(new Requisite
                {
                    Type = type,
                    Alternatives = new List<RequisiteAlternative>
                    {
                        new() { CourseGroups = clause, Timing = timing }
                    }
                });
                continue;
            }

            requisites.Add(new Requisite
            {
                Type = type,
                Details = clause[0].Select(code => new RequisiteDetail
                {
                    RequiredCourseCode = code,
                    Timing = timing
                }).ToList()
            });
        }
    }

    private static List<List<List<string>>> ToClauses(IEnumerable<Requisite> requisites, bool concurrent)
    {
        var clauses = new List<List<List<string>>>();
        foreach (var requisite in requisites)
        {
            bool requisiteIsConcurrent = (requisite.Type ?? "").Contains("concurrent", StringComparison.OrdinalIgnoreCase) ||
                                         (requisite.Type ?? "").Contains("corequisite", StringComparison.OrdinalIgnoreCase);
            foreach (var detail in requisite.Details)
            {
                bool detailIsConcurrent = (detail.Timing ?? "").Contains("concurrent", StringComparison.OrdinalIgnoreCase) ||
                                          ((detail.Timing ?? "").Length == 0 && requisiteIsConcurrent);
                if (detailIsConcurrent != concurrent) continue;
                string code = CourseCodes.Normalize(detail.RequiredCourseCode);
                if (code.Length > 0) clauses.Add(new List<List<string>> { new() { code } });
            }

            foreach (var alternative in requisite.Alternatives)
            {
                bool alternativeIsConcurrent = (alternative.Timing ?? "").Contains("concurrent", StringComparison.OrdinalIgnoreCase);
                if (alternativeIsConcurrent != concurrent) continue;
                var options = alternative.CourseGroups
                    .Select(group => group.Select(CourseCodes.Normalize).Where(code => code.Length > 0).ToList())
                    .Where(group => group.Count > 0)
                    .ToList();
                if (options.Count > 0) clauses.Add(options);
            }
        }

        return clauses;
    }
}
