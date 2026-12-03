using System.Globalization;
using System.Text;

namespace CoursePlanner.ListGenerator;

public sealed record CatalogCourse(
    string Code,
    string Name,
    decimal Credits,
    string Terms,
    bool Required,
    List<List<List<string>>> Prereqs,
    List<List<List<string>>> Coreqs,
    bool ApprovedElective = false);

public sealed record ListResult(
    bool Success,
    IReadOnlyList<string> Courses,
    string Reason,
    IReadOnlyList<string> Warnings);

public sealed class MajorCatalog
{
    public string Name { get; set; } = "";
    public Dictionary<string, CatalogCourse> Courses { get; } = new(StringComparer.OrdinalIgnoreCase);
    public decimal ElectiveCredits { get; set; }
    public decimal MinimumTotalCredits { get; set; }
    public List<List<string>> EquivalentGroups { get; } = new();
}

public static class CourseCodes
{
    public static string Normalize(string cod)
    {
        return string.IsNullOrWhiteSpace(cod)
            ? ""
            : cod.Trim().Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToUpperInvariant();
    }
}

public static class CourseCsvLoader
{
    private static readonly string[] Needed =
    {
        "CourseCode", "CourseName", "Credits", "TermsOffered", "Required", "Prereqs", "Coreqs"
    };

    public static MajorCatalog Load(string pth)
    {
        if (!File.Exists(pth)) throw new FileNotFoundException($"File not found: {pth}");

        var rws = Parse(File.ReadAllText(pth));
        if (rws.Count < 2) throw new InvalidDataException("The file has no course rows.");

        var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int idx = 0; idx < rws[0].Count; idx++)
        {
            col[rws[0][idx].Trim().TrimStart('﻿')] = idx;
        }

        foreach (string nam in Needed)
        {
            if (!col.ContainsKey(nam)) throw new InvalidDataException($"Missing column: {nam}");
        }

        string Get(List<string> row, string nam) => col[nam] < row.Count ? row[col[nam]].Trim() : "";

        var cat = new MajorCatalog { Name = Path.GetFileNameWithoutExtension(pth) };
        for (int ind = 1; ind < rws.Count; ind++)
        {
            var row = rws[ind];
            string cod = CourseCodes.Normalize(Get(row, "CourseCode"));
            if (cod.Length == 0) continue;

            if (!decimal.TryParse(Get(row, "Credits"), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal cre) || cre < 0)
            {
                throw new InvalidDataException($"Course {cod} has an invalid credit value.");
            }

            string requiredValue = Get(row, "Required");
            if (!bool.TryParse(requiredValue, out bool req))
            {
                throw new InvalidDataException($"Course {cod} must have TRUE or FALSE in the Required column.");
            }

            cat.Courses[cod] = new CatalogCourse(
                cod,
                Get(row, "CourseName"),
                cre,
                Get(row, "TermsOffered"),
                req,
                ParseClauses(Get(row, "Prereqs")),
                ParseClauses(Get(row, "Coreqs")),
                ApprovedElective: !req);
        }

        return cat;
    }

    private static List<List<List<string>>> ParseClauses(string txt)
    {
        var res = new List<List<List<string>>>();
        if (string.IsNullOrWhiteSpace(txt)) return res;

        var opt = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        foreach (string cla in txt.Split('&', opt))
        {
            var ops = cla.Split('|', opt)
                .Select(seg => seg.Split('+', opt).Select(CourseCodes.Normalize).ToList())
                .ToList();
            if (ops.Count > 0) res.Add(ops);
        }

        return res;
    }

    private static List<List<string>> Parse(string txt)
    {
        var rws = new List<List<string>>();
        var row = new List<string>();
        var fld = new StringBuilder();
        bool quo = false;

        for (int idx = 0; idx < txt.Length; idx++)
        {
            char chr = txt[idx];
            if (quo)
            {
                if (chr == '"')
                {
                    if (idx + 1 < txt.Length && txt[idx + 1] == '"')
                    {
                        fld.Append('"');
                        idx++;
                    }
                    else
                    {
                        quo = false;
                    }
                }
                else
                {
                    fld.Append(chr);
                }
            }
            else if (chr == '"')
            {
                quo = true;
            }
            else if (chr == ',')
            {
                row.Add(fld.ToString());
                fld.Clear();
            }
            else if (chr == '\n' || chr == '\r')
            {
                if (chr == '\r' && idx + 1 < txt.Length && txt[idx + 1] == '\n') idx++;
                row.Add(fld.ToString());
                fld.Clear();
                if (row.Any(val => val.Length > 0)) rws.Add(row);
                row = new List<string>();
            }
            else
            {
                fld.Append(chr);
            }
        }

        if (fld.Length > 0 || row.Count > 0)
        {
            row.Add(fld.ToString());
            if (row.Any(val => val.Length > 0)) rws.Add(row);
        }

        return rws;
    }
}

public sealed class CourseListGenerator
{
    private readonly MajorCatalog _cat;
    private readonly Func<IReadOnlyList<string>, (bool Ok, string Why)>? _val;

    public CourseListGenerator(MajorCatalog cat, Func<IReadOnlyList<string>, (bool Ok, string Why)>? val = null)
    {
        _cat = cat;
        _val = val;
    }

    public ListResult Generate(IEnumerable<string> taken, IEnumerable<string> excluded)
    {
        var tak = taken.Select(CourseCodes.Normalize)
            .Where(itm => itm.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exc = excluded.Select(CourseCodes.Normalize)
            .Where(itm => itm.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wrn = new List<string>();
        var unknownTaken = tak.Where(code => !_cat.Courses.ContainsKey(code)).ToList();
        if (unknownTaken.Count > 0)
        {
            return Fail($"Completed courses are missing from the loaded catalog: {string.Join(", ", unknownTaken)}.");
        }

        foreach (string cod in tak)
        {
            if (exc.Contains(cod)) return Fail($"Completed course {cod} was excluded and cannot be used.");
            sel.Add(cod);
        }

        foreach (var crs in _cat.Courses.Values.Where(course => course.Required))
        {
            if (exc.Contains(crs.Code)) return Fail($"Required course {crs.Code} was excluded and cannot be used.");
            sel.Add(crs.Code);
        }

        foreach (var group in _cat.EquivalentGroups)
        {
            if (group.Any(sel.Contains) || group.Any(tak.Contains)) continue;

            var options = new List<(string Code, HashSet<string> Courses, decimal Credits, int Count)>();
            foreach (string code in group.Where(code => _cat.Courses.ContainsKey(code) && !exc.Contains(code)))
            {
                var candidate = new HashSet<string>(sel, StringComparer.OrdinalIgnoreCase) { code };
                if (!Close(code, candidate, tak, exc, null, false)) continue;
                options.Add((code, candidate, candidate.Except(sel).Sum(Credits), candidate.Count - sel.Count));
            }

            if (options.Count == 0) return Fail($"No available course remains for equivalent requirement: {string.Join(" or ", group)}.");

            var selectedOption = options
                .OrderBy(option => option.Count)
                .ThenBy(option => option.Credits)
                .ThenBy(option => Irregular(option.Code))
                .ThenBy(option => option.Code, StringComparer.OrdinalIgnoreCase)
                .First();
            sel.UnionWith(selectedOption.Courses);
        }

        foreach (string cod in sel.Where(code => !tak.Contains(code)).ToList())
        {
            if (!Close(cod, sel, tak, exc, wrn, true))
            {
                return Fail($"Could not resolve the prerequisites for {cod}.");
            }
        }

        decimal tot = sel.Sum(Credits);
        decimal ele = ElectiveCreditsIn(sel);

        while (ele < _cat.ElectiveCredits || tot < _cat.MinimumTotalCredits)
        {
            decimal neededElective = Math.Max(0, _cat.ElectiveCredits - ele);
            decimal neededTotal = Math.Max(0, _cat.MinimumTotalCredits - tot);
            var candidates = new List<(string Code, HashSet<string> Courses, decimal TotalGain, decimal ElectiveGain, int Count)>();

            foreach (var course in _cat.Courses.Values.Where(course => course.ApprovedElective && !sel.Contains(course.Code) && !exc.Contains(course.Code)))
            {
                var candidate = new HashSet<string>(sel, StringComparer.OrdinalIgnoreCase) { course.Code };
                if (!Close(course.Code, candidate, tak, exc, null, false)) continue;

                decimal totalGain = candidate.Except(sel).Sum(Credits);
                decimal electiveGain = ElectiveCreditsIn(candidate) - ele;
                if (totalGain <= 0 || electiveGain < 0 || (electiveGain == 0 && neededTotal == 0)) continue;
                candidates.Add((course.Code, candidate, totalGain, electiveGain, candidate.Count - sel.Count));
            }

            if (candidates.Count == 0)
            {
                return Fail($"Not enough approved electives remain (elective credits {ele}/{_cat.ElectiveCredits}; total credits {tot}/{_cat.MinimumTotalCredits}).");
            }

            var suitable = candidates
                .Where(candidate => candidate.TotalGain >= neededTotal && candidate.ElectiveGain >= neededElective)
                .OrderBy(candidate => candidate.TotalGain)
                .ThenBy(candidate => candidate.Count)
                .ThenBy(candidate => Irregular(candidate.Code))
                .ThenBy(candidate => candidate.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var choice = suitable.Count > 0
                ? suitable[0]
                : candidates.OrderBy(candidate => candidate.Count)
                    .ThenBy(candidate => candidate.TotalGain)
                    .ThenBy(candidate => Irregular(candidate.Code))
                    .ThenBy(candidate => candidate.Code, StringComparer.OrdinalIgnoreCase)
                    .First();

            sel.UnionWith(choice.Courses);
            tot += choice.TotalGain;
            ele = ElectiveCreditsIn(sel);
        }

        var lis = sel.OrderBy(itm => itm, StringComparer.OrdinalIgnoreCase).ToList();

        if (_val != null)
        {
            var chk = _val(lis);
            if (!chk.Ok) return Fail(chk.Why);
        }

        return new ListResult(true, lis, "", wrn.Distinct().ToList());
    }

    private bool Close(
        string cod,
        HashSet<string> sel,
        HashSet<string> tak,
        HashSet<string> exc,
        List<string>? wrn,
        bool sof)
    {
        var crs = _cat.Courses[cod];
        foreach (var cla in crs.Prereqs.Concat(crs.Coreqs))
        {
            if (cla.Any(ops => ops.All(itm => sel.Contains(itm) || tak.Contains(itm)))) continue;

            List<string>? bst = null;
            decimal bco = 0;
            foreach (var opn in cla)
            {
                decimal cst = 0;
                bool fea = true;
                foreach (string itm in opn)
                {
                    if (sel.Contains(itm) || tak.Contains(itm)) continue;
                    if (!_cat.Courses.ContainsKey(itm) || exc.Contains(itm))
                    {
                        fea = false;
                        break;
                    }

                    cst += _cat.Courses[itm].Credits;
                }

                if (fea && (bst == null || cst < bco))
                {
                    bst = opn;
                    bco = cst;
                }
            }

            if (bst == null)
            {
                if (!sof) return false;
                string txt = string.Join(" or ", cla.Select(lst => string.Join(" and ", lst)));
                wrn?.Add($"{cod} needs {txt} (not in this major's list; assumed completed elsewhere).");
                continue;
            }

            foreach (string itm in bst)
            {
                if (sel.Contains(itm) || tak.Contains(itm)) continue;
                sel.Add(itm);
                if (!Close(itm, sel, tak, exc, wrn, sof)) return false;
            }
        }

        return true;
    }

    private decimal Credits(string cod) => _cat.Courses[cod].Credits;

    private decimal ElectiveCreditsIn(IEnumerable<string> courses) => courses
        .Where(code => _cat.Courses[code].ApprovedElective && !_cat.Courses[code].Required)
        .Sum(Credits);

    private int Irregular(string cod)
    {
        string trm = _cat.Courses[cod].Terms;
        bool irr = trm.Length == 0
            || trm.StartsWith("Upon", StringComparison.OrdinalIgnoreCase)
            || trm.StartsWith("None", StringComparison.OrdinalIgnoreCase);
        return irr ? 1 : 0;
    }

    private static ListResult Fail(string why)
    {
        return new ListResult(false, Array.Empty<string>(), why, Array.Empty<string>());
    }
}

public static class ListGeneratorConsole
{
    public static void Run()
    {
        Console.Write("Path to the major CSV file: ");
        string pth = (Console.ReadLine() ?? "").Trim().Trim('"');

        MajorCatalog cat;
        try
        {
            cat = CourseCsvLoader.Load(pth);
        }
        catch (Exception err)
        {
            Console.WriteLine($"Could not read the file: {err.Message}");
            return;
        }

        cat.ElectiveCredits = ReadNumber("Elective credits needed: ");
        cat.MinimumTotalCredits = ReadNumber("Minimum total credits (0 to skip): ");
        var tak = ReadCodes("Courses already taken (comma separated, blank for none): ");
        var exc = ReadCodes("Courses to exclude (comma separated, blank for none): ");

        var res = new CourseListGenerator(cat).Generate(tak, exc);
        if (!res.Success)
        {
            Console.WriteLine($"Could not generate a list: {res.Reason}");
            return;
        }

        Console.WriteLine($"Course list for {cat.Name}:");
        foreach (string cod in res.Courses)
        {
            var crs = cat.Courses[cod];
            Console.WriteLine($"{crs.Code}  {crs.Name}  ({crs.Credits} cr){(crs.Required ? "" : "  [elective]")}");
        }

        Console.WriteLine($"Total credits: {res.Courses.Sum(cod => cat.Courses[cod].Credits)}");
        foreach (string wrn in res.Warnings) Console.WriteLine($"Note: {wrn}");
    }

    private static decimal ReadNumber(string msg)
    {
        while (true)
        {
            Console.Write(msg);
            if (decimal.TryParse(Console.ReadLine(), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal num) && num >= 0)
            {
                return num;
            }

            Console.WriteLine("Enter a number of 0 or more.");
        }
    }

    private static List<string> ReadCodes(string msg)
    {
        Console.Write(msg);
        return (Console.ReadLine() ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(CourseCodes.Normalize)
            .ToList();
    }
}