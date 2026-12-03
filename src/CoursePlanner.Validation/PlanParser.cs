using CoursePlanner.Validation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CoursePlanner.Validation
{
    public static class PlanParser
    {
        private static readonly HashSet<string> SemesterHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SU0", "SU1", "SU2", "SU3", "SU4", "SU5", "SU6",
            "FA1", "FA2", "FA3", "FA4", "FA5", "FA6",
            "SP1", "SP2", "SP3", "SP4", "SP5", "SP6"
        };

        /// <summary>
        /// Parses a Gilmore format schedule string or file into a structured StudentPlan.
        /// </summary>
        public static StudentPlan Parse(string rawText)
        {
            var plan = new StudentPlan();
            var lines = rawText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            string currentSemester = null;
            bool reachedEnd = false;
            bool inEquivalents = false;

            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;

                // 1. Header Line: MAJOR 2026 BSEE Bachelor of Science in Electrical Engineering
                if (line.StartsWith("MAJOR", StringComparison.OrdinalIgnoreCase))
                {
                    var tokens = line.Split(new[] { ' ' }, 4, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length >= 2) plan.CatalogYear = tokens[1];
                    if (tokens.Length >= 3) plan.MajorCode = tokens[2];
                    if (tokens.Length >= 4) plan.MajorName = tokens[3];
                    continue;
                }

                if (line.Equals("EQUIVALENTS", StringComparison.OrdinalIgnoreCase))
                {
                    inEquivalents = true;
                    continue;
                }

                if (inEquivalents)
                {
                    var group = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                                    .Select(CourseCodeNormalizer.Normalize)
                                    .ToList();
                    if (group.Count > 0) plan.EquivalentGroups.Add(group);
                    continue;
                }

                if (line.Equals("END", StringComparison.OrdinalIgnoreCase))
                {
                    reachedEnd = true;
                    currentSemester = null;
                    continue;
                }

                // 2. Parse Electives (Line directly after END)
                if (reachedEnd && plan.ElectiveCreditsRequired == 0)
                {
                    var tokens = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length > 0 && int.TryParse(tokens[0], out int credits))
                    {
                        plan.ElectiveCreditsRequired = credits;
                        plan.ApprovedElectiveCodes = tokens.Skip(1)
                                                          .Select(CourseCodeNormalizer.Normalize)
                                                          .ToList();
                    }
                    continue;
                }

                // 3. Semester tokens & courses
                var words = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var word in words)
                {
                    string upperWord = word.ToUpperInvariant();
                    if (SemesterHeaders.Contains(upperWord))
                    {
                        currentSemester = upperWord;
                        if (!plan.Semesters.ContainsKey(currentSemester))
                        {
                            plan.Semesters[currentSemester] = new List<string>();
                        }
                    }
                    else if (currentSemester != null)
                    {
                        // "ELECTIVE" is a placeholder in schedule templates
                        if (!upperWord.Equals("ELECTIVE", StringComparison.OrdinalIgnoreCase))
                        {
                            plan.Semesters[currentSemester].Add(CourseCodeNormalizer.Normalize(word));
                        }
                    }
                }
            }

            return plan;
        }

        public static StudentPlan ParseFile(string filePath) => Parse(File.ReadAllText(filePath));
    }
}