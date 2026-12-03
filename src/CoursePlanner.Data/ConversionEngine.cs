using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Dapper;

namespace CoursePlanner.Data
{
    public class ConversionEngine
    {
        private static readonly Regex CourseCodePattern = new Regex(@"\b[A-Z]{2,6}\s*-?\s*\d{3,4}[A-Z]?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private readonly string _databasePath;

        public ConversionEngine(string databasePath = null)
        {
            _databasePath = databasePath ?? FindDatabasePath();
        }

        private static string FindDatabasePath()
        {
            foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
                {
                    var directPath = Path.Combine(directory.FullName, "CourseInformation.sqlite");
                    if (File.Exists(directPath)) return directPath;

                    var additionalFilesPath = Path.Combine(directory.FullName, "Additional Files", "CourseInformation.sqlite");
                    if (File.Exists(additionalFilesPath)) return additionalFilesPath;
                }
            }

            throw new FileNotFoundException("CourseInformation.sqlite was not found beside the application or in an Additional Files folder.");
        }

        /// <p>Loads all courses and their requisites from SQLite into a searchable dictionary for the team.</p>
        public Dictionary<string, Course> LoadCoursesIntoDictionary()
        {
            string sql = @"
                SELECT
                    c.Id, c.SubjectCode, c.Number, c.MinimumCredits, c.Title, c.Description,
                    c.TermSessionCycle, c.TermYearlyCycle, c.YearsOffered, c.TermsOffered,
                    cr.CourseId AS RequisiteCourseId, cr.SortOrder, cr.RequirementCode AS RequisiteRequirementCode,
                    cr.IsRequired, cr.CompletionOrder,
                    crd.RequirementCode AS DetailRequirementCode, crd.Title, crd.Enforcement,
                    crd.Timing, crd.PrintableText, crd.RequirementSyntax
                FROM Courses c
                LEFT JOIN CourseRequisites cr ON c.Id = cr.CourseId
                LEFT JOIN CourseRequisiteDetails crd ON cr.RequirementCode = crd.RequirementCode;";

            var courseDict = new Dictionary<string, Course>();

            using (var connection = new SqliteConnection($"Data Source={_databasePath};"))
            {
                connection.Open();

                connection.Query<CourseRawDto, CourseRequisiteRawDto, CourseRequisiteDetailRawDto, object>(
                    sql,
                    (courseDto, reqDto, detailDto) =>
                    {
                        string courseKey = courseDto.Id;

                        // Group unique courses
                        if (!courseDict.TryGetValue(courseKey, out var course))
                        {
                            course = new Course
                            {
                                Id = courseDto.Id,
                                CourseCode = $"{courseDto.SubjectCode}-{courseDto.Number}",
                                Title = courseDto.Title,
                                Credits = (int)(courseDto.MinimumCredits ?? 0),
                                TermSessionCycle = courseDto.TermSessionCycle,
                                TermYearlyCycle = courseDto.TermYearlyCycle,
                                YearsOffered = courseDto.YearsOffered,
                                TermsOffered = courseDto.TermsOffered,
                                Requisites = new List<Requisite>()
                            };
                            courseDict.Add(courseKey, course);
                        }

                        // Group unique requisites
                        if (reqDto != null && !string.IsNullOrEmpty(reqDto.RequisiteRequirementCode))
                        {
                            string requisiteType = detailDto?.Title ?? reqDto.CompletionOrder ?? "Prerequisite";
                            var requisite = course.Requisites.FirstOrDefault(r => r.Type == requisiteType);
                            if (requisite == null)
                            {
                                requisite = new Requisite
                                {
                                    CourseId = reqDto.RequisiteCourseId,
                                    Type = requisiteType,
                                    Details = new List<RequisiteDetail>()
                                };
                                course.Requisites.Add(requisite);
                            }

                            if (detailDto != null &&
                                detailDto.DetailRequirementCode == reqDto.RequisiteRequirementCode &&
                                string.Equals(detailDto.Enforcement, "required", StringComparison.OrdinalIgnoreCase))
                            {
                                string printableText = detailDto.PrintableText ?? string.Empty;
                                bool hasUnmodeledTestScoreOptions = printableText.Contains("ACT", StringComparison.OrdinalIgnoreCase) ||
                                                                    printableText.Contains("SAT", StringComparison.OrdinalIgnoreCase) ||
                                                                    printableText.Contains("CLT", StringComparison.OrdinalIgnoreCase) ||
                                                                    printableText.Contains("placement test", StringComparison.OrdinalIgnoreCase);
                                if (!hasUnmodeledTestScoreOptions)
                                {
                                    string requirementSyntax = detailDto.RequirementSyntax ?? string.Empty;
                                    var syntaxGroups = Regex.Matches(requirementSyntax, @"#\s*Take\s+([^;#]+)")
                                        .Select(match => CourseCodePattern.Matches(match.Groups[1].Value)
                                            .Select(courseMatch => Regex.Replace(courseMatch.Value, @"[\s-]", string.Empty).ToUpperInvariant())
                                            .Distinct(StringComparer.OrdinalIgnoreCase)
                                            .ToList())
                                        .Where(group => group.Count > 0)
                                        .ToList();

                                    if (requirementSyntax.Contains("Take 1 group", StringComparison.OrdinalIgnoreCase) && syntaxGroups.Count > 1)
                                    {
                                        bool alternativeExists = requisite.Alternatives.Any(alternative =>
                                            alternative.CourseGroups.Count == syntaxGroups.Count &&
                                            alternative.CourseGroups.All(group => syntaxGroups.Any(syntaxGroup =>
                                                group.Count == syntaxGroup.Count && group.All(syntaxGroup.Contains))));
                                        if (!alternativeExists)
                                        {
                                            requisite.Alternatives.Add(new RequisiteAlternative
                                            {
                                                CourseGroups = syntaxGroups,
                                                Timing = detailDto.Timing
                                            });
                                        }
                                    }
                                    else
                                    {
                                        foreach (string clause in Regex.Split(printableText, @"\s+and\s+", RegexOptions.IgnoreCase))
                                        {
                                            if (clause.Contains(" or ", StringComparison.OrdinalIgnoreCase))
                                            {
                                                var courseGroups = Regex.Split(clause, @"\s+or\s+", RegexOptions.IgnoreCase)
                                                    .Select(option => CourseCodePattern.Matches(option)
                                                        .Select(match => Regex.Replace(match.Value, @"[\s-]", string.Empty).ToUpperInvariant())
                                                        .Distinct(StringComparer.OrdinalIgnoreCase)
                                                        .ToList())
                                                    .Where(group => group.Count > 0)
                                                    .ToList();
                                                if (courseGroups.Count > 1)
                                                {
                                                    requisite.Alternatives.Add(new RequisiteAlternative
                                                    {
                                                        CourseGroups = courseGroups,
                                                        Timing = detailDto.Timing
                                                    });
                                                    continue;
                                                }
                                            }

                                            foreach (Match match in CourseCodePattern.Matches(clause))
                                            {
                                                string requiredCourseCode = Regex.Replace(match.Value, @"[\s-]", string.Empty).ToUpperInvariant();
                                                bool detailExists = requisite.Details.Any(d =>
                                                    string.Equals(d.RequiredCourseCode, requiredCourseCode, StringComparison.OrdinalIgnoreCase) &&
                                                    string.Equals(d.MinimumGrade, detailDto.Enforcement, StringComparison.OrdinalIgnoreCase));
                                                if (!detailExists)
                                                {
                                                    requisite.Details.Add(new RequisiteDetail
                                                    {
                                                        RequirementCode = detailDto.DetailRequirementCode,
                                                        RequiredCourseCode = requiredCourseCode,
                                                        MinimumGrade = detailDto.Enforcement,
                                                        Timing = detailDto.Timing
                                                    });
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        return null;
                    },
                    splitOn: "RequisiteCourseId,DetailRequirementCode"
                );
            }

            var coursesByCode = new Dictionary<string, Course>(StringComparer.OrdinalIgnoreCase);
            foreach (Course loadedCourse in courseDict.Values.OrderBy(course => course.CourseCode, StringComparer.OrdinalIgnoreCase))
            {
                if (!coursesByCode.TryGetValue(loadedCourse.CourseCode, out var existingCourse))
                {
                    coursesByCode.Add(loadedCourse.CourseCode, loadedCourse);
                    continue;
                }

                foreach (var loadedRequisite in loadedCourse.Requisites)
                {
                    var existingRequisite = existingCourse.Requisites.FirstOrDefault(
                        requisite => requisite.Type.Equals(loadedRequisite.Type, StringComparison.OrdinalIgnoreCase));
                    if (existingRequisite == null)
                    {
                        existingCourse.Requisites.Add(loadedRequisite);
                        continue;
                    }

                    foreach (var detail in loadedRequisite.Details)
                    {
                        bool alreadyAdded = existingRequisite.Details.Any(existingDetail =>
                            string.Equals(existingDetail.RequiredCourseCode, detail.RequiredCourseCode, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(existingDetail.Timing, detail.Timing, StringComparison.OrdinalIgnoreCase));
                        if (!alreadyAdded) existingRequisite.Details.Add(detail);
                    }

                    foreach (var alternative in loadedRequisite.Alternatives)
                    {
                        bool alreadyAdded = existingRequisite.Alternatives.Any(existingAlternative =>
                            existingAlternative.CourseGroups.Count == alternative.CourseGroups.Count &&
                            existingAlternative.CourseGroups.All(group => alternative.CourseGroups.Any(otherGroup =>
                                group.Count == otherGroup.Count && group.All(otherGroup.Contains))));
                        if (!alreadyAdded) existingRequisite.Alternatives.Add(alternative);
                    }
                }
            }

            return coursesByCode;
        }
    }

    // --- Internal DTOs matching SQLite Column Types ---
    internal class CourseRawDto
    {
        public string Id { get; set; }
        public string SubjectCode { get; set; }
        public string Number { get; set; }
        public decimal? MinimumCredits { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string TermSessionCycle { get; set; }
        public string TermYearlyCycle { get; set; }
        public string YearsOffered { get; set; }
        public string TermsOffered { get; set; }
    }

    internal class CourseRequisiteRawDto
    {
        public string RequisiteCourseId { get; set; }
        public int SortOrder { get; set; }
        public string RequisiteRequirementCode { get; set; }
        public decimal? IsRequired { get; set; }
        public string CompletionOrder { get; set; }
    }

    internal class CourseRequisiteDetailRawDto
    {
        public string DetailRequirementCode { get; set; }
        public string Title { get; set; }
        public string Enforcement { get; set; }
        public string Timing { get; set; }
        public string PrintableText { get; set; }
        public string RequirementSyntax { get; set; }
    }
}