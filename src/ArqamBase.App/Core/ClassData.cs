using System.Text.RegularExpressions;
using ArqamBase.App.Screens.Reports;
using ArqamBase.Data;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Core;

/// <summary>A class, its department and how many students it has on roll.</summary>
public sealed record ClassInfo(int Id, string Name, string SortName, int? DepartmentId, string Department, int Strength)
{
    /// <summary>The class's place in the school: the number in front of its sort name ("04 One" is 4).</summary>
    public int? Level => Regex.Match(SortName, @"^\s*(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;
    public bool IsHifz => Name.Contains("Hifz", StringComparison.OrdinalIgnoreCase);
    public override string ToString() => Name;
}

/// <summary>One student of a class, on Class information and Promotion.</summary>
public sealed class ClassStudent
{
    public int Cc { get; init; }
    public string Name { get; init; } = "";
    public string FatherName { get; init; } = "";
    public string Sex { get; init; } = "";
    public int? SectionId { get; init; }
    public string SectionName { get; init; } = "";
    public int? Fee { get; init; }
    public int? Balance { get; init; }
    /// <summary>Per cent of the marked days of this school year (from 1 April); none when never marked.</summary>
    public int? Attendance { get; init; }
    public string? Mobile { get; init; }
    public string? MotherMobile { get; init; }
    public string? EmergencyNo { get; init; }
    public DateTime? BirthDate { get; init; }
    public DateTime? AdmissionDate { get; init; }
    public string? PromotedOn { get; init; }
    public string? Remarks { get; init; }

    // Promotion only.
    public bool Promote { get; set; }
    public string MovesTo { get; set; } = "";
    public string Note { get; set; } = "";
}

public static class ClassData
{
    /// <summary>Every class in order; a coordinator or teacher in charge gets only their own.</summary>
    public static List<ClassInfo> Classes(ArqamDbContext db, UserSession session)
    {
        var departments = db.Departments.AsNoTracking().ToDictionary(d => d.Id, d => d.Name?.Trim() ?? "");
        var students = db.Students.AsNoTracking().Where(s => s.OnRoll && s.ClassId != null).Select(s => new { ClassId = s.ClassId!.Value, s.SectionId }).ToList();
        var classes = db.Classes.AsNoTracking().ToList();
        return classes
            .Select(c => (Class: c, Mine: students.Where(s => s.ClassId == c.Id && session.Covers(c.DepartmentId, c.Id, s.SectionId)).ToList()))
            .Where(x => !session.IsScoped || x.Mine.Count > 0)
            .Select(x => new ClassInfo(x.Class.Id, x.Class.Name?.Trim() ?? "", x.Class.SortName ?? x.Class.Name ?? "", x.Class.DepartmentId,
                x.Class.DepartmentId is int d ? departments.GetValueOrDefault(d, "") : "", x.Mine.Count))
            .OrderBy(c => c.DepartmentId ?? int.MaxValue).ThenBy(c => c.SortName).ThenBy(c => c.Id).ToList();
    }

    /// <summary>The students on roll in a class.</summary>
    /// <param name="fees">Also read the monthly fee and what is unpaid.</param>
    public static List<ClassStudent> Students(ArqamDbContext db, UserSession session, ClassInfo cls, bool fees)
    {
        var students = db.Students.AsNoTracking().Include(s => s.Family).Where(s => s.OnRoll && s.ClassId == cls.Id).ToList()
            .Where(s => session.Covers(cls.DepartmentId, cls.Id, s.SectionId)).ToList();
        var ids = students.Select(s => s.Id).ToList();
        var sections = db.Sections.AsNoTracking().ToDictionary(s => s.Id, s => s.Name?.Trim() ?? "");
        var monthly = fees ? db.MonthlyFees() : [];
        var unpaid = fees ? db.UnpaidBalances() : [];
        var year = DateTime.Today.Month >= 4 ? DateTime.Today.Year : DateTime.Today.Year - 1;
        var from = new DateTime(year, 4, 1);
        var marks = (from m in db.StudentAttendance.AsNoTracking()
                     join r in db.AttendanceRegisters.AsNoTracking() on m.RegisterId equals r.Id
                     where r.Date >= @from && ids.Contains(m.StudentId)
                     select new { m.StudentId, m.Status }).ToList()
            .GroupBy(m => m.StudentId).ToDictionary(g => g.Key, g => AttendanceData.Percent(g.Count(m => AttendanceData.CountsAsPresent(m.Status.Trim().ToUpperInvariant())), g.Count()));
        return students.Select(s => new ClassStudent
        {
            Cc = s.Id, Name = s.Name?.Trim() ?? "", FatherName = s.Family?.FatherName?.Trim() ?? "", SectionId = s.SectionId,
            SectionName = s.SectionId is int sec ? sections.GetValueOrDefault(sec, "") : "",
            Sex = s.Sex?.Trim().ToUpperInvariant() switch { "MALE" => "Boy", "FEMALE" => "Girl", var other => other ?? "" },
            Fee = monthly.TryGetValue(s.Id, out var fee) ? fee : null, Balance = fees ? unpaid.GetValueOrDefault(s.Id) : null,
            Attendance = marks.GetValueOrDefault(s.Id), Mobile = s.Family?.Mobile, MotherMobile = s.Family?.MotherMobile, EmergencyNo = s.Family?.EmergencyNo,
            BirthDate = s.BirthDate, AdmissionDate = s.AdmissionDate, PromotedOn = s.PromotionDate, Remarks = s.Remarks?.Trim(),
        }).OrderBy(s => s.SectionName).ThenBy(s => s.Name).ToList();
    }

    /// <summary>
    /// The class a class is promoted to: the next number in the sort names, for the same boys or girls. None when that is not
    /// one class (Two goes on to Three Girls and Three Boys), and none for Hifz and the last class.
    /// </summary>
    public static ClassInfo? Next(ClassInfo from, IEnumerable<ClassInfo> classes)
    {
        if (from.IsHifz || from.Level is not int level) return null;
        var next = classes.Where(c => c.Level == level + 1 && !c.IsHifz).ToList();
        static string Side(ClassInfo c) => c.Name.EndsWith("Boys", StringComparison.OrdinalIgnoreCase) ? "Boys" : c.Name.EndsWith("Girls", StringComparison.OrdinalIgnoreCase) ? "Girls" : "";
        var same = next.Where(c => Side(c) == Side(from)).ToList();
        return same.Count == 1 ? same[0] : next.Count == 1 ? next[0] : null;
    }
}
