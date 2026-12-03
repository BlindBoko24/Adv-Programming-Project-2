using CoursePlanner.Data;
using CoursePlanner.Validation;
using System;
using System.Collections.Generic;
using Xunit; // Or NUnit/MSTest depending on your test runner

namespace CoursePlanner.Tests
{
    public class ValidatorTests
    {
        private readonly Dictionary<string, Course> _mockCatalog;
        private readonly MajorRequirements _mockBseeMajor;

        public ValidatorTests()
        {
            // Set up mock catalog
            _mockCatalog = new Dictionary<string, Course>
            {
                ["MTH1163"] = new Course { Id = "1", CourseCode = "MTH 1163", Credits = 3 },
                ["MTH1173"] = new Course
                {
                    Id = "2",
                    CourseCode = "MTH 1173",
                    Credits = 3,
                    Requisites = new List<Requisite>
                    {
                        new Requisite
                        {
                            Type = "Prerequisite",
                            Details = new List<RequisiteDetail> { new RequisiteDetail { RequiredCourseCode = "MTH 1163" } }
                        }
                    }
                },
                ["PHY2213"] = new Course
                {
                    Id = "3",
                    CourseCode = "PHY 2213",
                    Credits = 3,
                    Requisites = new List<Requisite>
                    {
                        new Requisite
                        {
                            Type = "Prerequisite",
                            Details = new List<RequisiteDetail> { new RequisiteDetail { RequiredCourseCode = "MTH 1163" } }
                        }
                    }
                },
                ["EE2212"] = new Course { Id = "4", CourseCode = "EE 2212", Credits = 2 },
                ["EE3123"] = new Course { Id = "5", CourseCode = "EE 3123", Credits = 3 }
            };

            _mockBseeMajor = new MajorRequirements
            {
                CatalogYear = "2026",
                MajorCode = "BSEE",
                RequiredCourses = new HashSet<string> { "MTH1163", "MTH1173", "PHY2213" },
                RequiredElectiveCredits = 3,
                ApprovedElectives = new HashSet<string> { "EE3123" },
                MinimumTotalCredits = 12
            };
        }

        [Fact]
        public void ValidateList_ValidCourseList_ReturnsSuccess()
        {
            var validator = new Validator(_mockCatalog);
            var courses = new List<string> { "MTH 1163", "MTH-1173", "PHY2213", "EE3123" };

            var result = validator.ValidateList(courses, _mockBseeMajor);

            Assert.True(result.IsValid);
        }

        [Fact]
        public void ValidateList_MissingRequiredCourse_ReturnsFailure()
        {
            var validator = new Validator(_mockCatalog);
            var courses = new List<string> { "MTH 1163", "EE3123" }; // Missing MTH1173 & PHY2213

            var result = validator.ValidateList(courses, _mockBseeMajor);

            Assert.False(result.IsValid);
            Assert.Contains(result.ErrorMessages, e => e.Contains("Missing required course"));
        }

        [Fact]
        public void ValidatePlan_PrerequisiteInSameSemester_ReturnsFailure()
        {
            var validator = new Validator(_mockCatalog);

            // Placing MTH1173 in the same semester as its prerequisite MTH1163
            var plan = new Dictionary<string, List<string>>
            {
                ["FA1"] = new List<string> { "MTH1163", "MTH1173", "PHY2213", "EE3123" }
            };

            var result = validator.ValidatePlan(plan, _mockBseeMajor);

            Assert.False(result.IsValid);
            Assert.Contains(result.ErrorMessages, e => e.Contains("Prerequisite unsatisfied"));
        }

        [Fact]
        public void ValidatePlan_TransferCreditsInSU0_SatisfiesPrerequisites()
        {
            var validator = new Validator(_mockCatalog);

            // MTH1163 brought in via transfer in SU0 -> satisfies MTH1173 in FA1
            var plan = new Dictionary<string, List<string>>
            {
                ["SU0"] = new List<string> { "MTH1163" },
                ["FA1"] = new List<string> { "MTH1173", "PHY2213", "EE3123" }
            };

            var result = validator.ValidatePlan(plan, _mockBseeMajor);

            Assert.True(result.IsValid);
        }

        [Fact]
        public void ValidatePlan_DuplicateCourse_ReturnsFailure()
        {
            var validator = new Validator(_mockCatalog);

            var plan = new Dictionary<string, List<string>>
            {
                ["SU0"] = new List<string> { "MTH1163" },
                ["FA1"] = new List<string> { "MTH1163", "MTH1173", "PHY2213", "EE3123" }
            };

            var result = validator.ValidatePlan(plan, _mockBseeMajor);

            Assert.False(result.IsValid);
            Assert.Contains(result.ErrorMessages, e => e.Contains("Duplicate course detected"));
        }
    }
}