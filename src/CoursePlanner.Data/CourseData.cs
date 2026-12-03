namespace CoursePlanner.Data
{
    using System.Collections.Generic;

    public class Course
    {
        public string Id { get; set; }
        public string CourseCode { get; set; }
        public string Title { get; set; }
        public int Credits { get; set; }
        public string TermSessionCycle { get; set; }
        public string TermYearlyCycle { get; set; }
        public string YearsOffered { get; set; }
        public string TermsOffered { get; set; }
        public List<Requisite> Requisites { get; set; } = new List<Requisite>();
    }

    public class Requisite
    {
        public string CourseId { get; set; }
        public string Type { get; set; }
        public List<RequisiteDetail> Details { get; set; } = new List<RequisiteDetail>();
        public List<RequisiteAlternative> Alternatives { get; set; } = new List<RequisiteAlternative>();
    }

    public class RequisiteAlternative
    {
        public List<List<string>> CourseGroups { get; set; } = new List<List<string>>();
        public string Timing { get; set; }
    }

    public class RequisiteDetail
    {
        public string RequirementCode { get; set; }
        public string RequiredCourseCode { get; set; }
        public string MinimumGrade { get; set; }
        public string Timing { get; set; }
    }
}