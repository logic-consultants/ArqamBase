using System.Globalization;
using ArqamBase.Data;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Core;

public enum FeeChange { Keep, Add, Set }

/// <summary>What a promotion does to the ticked students.</summary>
/// <param name="ToClassId">None: the students pass out.</param>
/// <param name="ToSectionId">None: each keeps their section.</param>
public sealed record PromotionPlan(int FromClassId, int? ToClassId, string ToName, int? ToSectionId, DateTime Date, FeeChange Fee, int Amount);

/// <summary>
/// Moves students to another class, or marks them as passed out, and undoes the last promotion. Each promotion is saved in one
/// go (all or nothing), logged in tblClassPromotions, and in the audit log by the tables' triggers.
/// </summary>
public static class Promotions
{
    public const string PassedOut = "Passed out";

    public sealed record Result(int Promoted, int Skipped, int NoFee);

    public static string DateText(DateTime date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>Students who are no longer in the class are skipped. NoFee counts those with no fee definition to add an amount to.</summary>
    public static Result Promote(ArqamDbContext db, string user, IReadOnlyCollection<int> ccs, PromotionPlan plan)
    {
        if (plan.ToClassId == plan.FromClassId) throw new InvalidOperationException("The class to promote to is the class the students are in.");
        var ids = ccs.ToList();
        var students = db.Students.Where(s => ids.Contains(s.Id) && s.OnRoll && s.ClassId == plan.FromClassId).ToList();
        var changeFee = plan.ToClassId is not null && plan.Fee != FeeChange.Keep;
        var definitions = changeFee ? Definitions(db, ids) : [];
        var (batch, now, noFee) = (Guid.NewGuid(), DateTime.Now, 0);
        foreach (var s in students)
        {
            var log = new ClassPromotion
            {
                BatchId = batch, PromotedOn = now, PromotedBy = user, PromotionDate = plan.Date.Date, StudentId = s.Id,
                FromClassId = plan.FromClassId, FromSectionId = s.SectionId, ToClassId = plan.ToClassId, ToSectionId = plan.ToClassId is null ? null : plan.ToSectionId ?? s.SectionId,
                OldPromotionDate = s.PromotionDate, OldPreviousClass = s.PreviousClass, OldLeavingType = s.LeavingType, OldLeavingDate = s.LeavingDate, OldLeavingReason = s.LeavingReason,
            };
            db.ClassPromotions.Add(log);
            if (plan.ToClassId is int to)
            {
                s.ClassId = to;
                s.SectionId = log.ToSectionId;
                s.PreviousClass = plan.FromClassId;
                s.PromotionDate = DateText(plan.Date);
            }
            else
            {
                s.OnRoll = false;
                s.LeavingType = "Left";
                s.LeavingDate = plan.Date.Date;
                s.LeavingReason = PassedOut;
            }
            if (!changeFee) continue;
            var d = definitions.GetValueOrDefault(s.Id);
            if (d is null && plan.Fee == FeeChange.Add) { noFee++; continue; }
            var old = d?.TuitionFee ?? 0;
            var fee = Math.Max(0, plan.Fee == FeeChange.Add ? old + plan.Amount : plan.Amount);
            if (fee == old) continue;
            if (d is null) db.FeeDefinitions.Add(d = new FeeDefinition { StudentId = s.Id, DsNo = s.DsNo, CreatedDate = DateTime.Today, RevisionNo = 0, TuitionFee = fee });
            else Revise(d, fee);
            (log.OldFee, log.NewFee) = (old, fee);
            LogFee(db, s.Id, old, fee, now, $"Promoted to {plan.ToName}");
        }
        db.SaveChanges();
        return new Result(students.Count, ids.Count - students.Count, noFee);
    }

    /// <summary>The students of the last promotion that has not been undone (none if there is no such promotion).</summary>
    public static List<ClassPromotion> Last(ArqamDbContext db)
    {
        var last = db.ClassPromotions.AsNoTracking().Where(p => p.UndoneOn == null).OrderByDescending(p => p.PromotedOn).ThenByDescending(p => p.Id).FirstOrDefault();
        return last is null ? [] : db.ClassPromotions.AsNoTracking().Where(p => p.BatchId == last.BatchId && p.UndoneOn == null).ToList();
    }

    /// <summary>
    /// Puts the students of a promotion back as they were. Anyone whose class, promotion date or leaving was changed since is left
    /// alone, and a fee changed since is kept.
    /// </summary>
    public static Result Undo(ArqamDbContext db, string user, Guid batch)
    {
        var rows = db.ClassPromotions.Where(p => p.BatchId == batch && p.UndoneOn == null).ToList();
        var ids = rows.Select(r => r.StudentId).ToList();
        var students = db.Students.Where(s => ids.Contains(s.Id)).ToDictionary(s => s.Id);
        var definitions = rows.Any(r => r.NewFee is not null) ? Definitions(db, ids) : [];
        var (now, undone, kept) = (DateTime.Now, 0, 0);
        foreach (var r in rows)
        {
            r.UndoneOn = now;
            var s = students.GetValueOrDefault(r.StudentId);
            var untouched = s is not null && (r.ToClassId is int to
                ? s.OnRoll && s.ClassId == to && s.SectionId == r.ToSectionId && s.PromotionDate == DateText(r.PromotionDate)
                : !s.OnRoll && s.ClassId == r.FromClassId && s.LeavingReason == PassedOut);
            if (!untouched) { r.UndoneBy = "not undone: changed since"; continue; }
            r.UndoneBy = user;
            undone++;
            s!.OnRoll = true;
            (s.ClassId, s.SectionId) = (r.FromClassId, r.FromSectionId);
            (s.PromotionDate, s.PreviousClass) = (r.OldPromotionDate, r.OldPreviousClass);
            (s.LeavingType, s.LeavingDate, s.LeavingReason) = (r.OldLeavingType, r.OldLeavingDate, r.OldLeavingReason);
            if (r.NewFee is not int fee) continue;
            if (definitions.GetValueOrDefault(s.Id) is not { } d || (d.TuitionFee ?? 0) != fee) { kept++; continue; }
            Revise(d, r.OldFee ?? 0);
            LogFee(db, s.Id, fee, r.OldFee ?? 0, now, "Promotion undone");
        }
        db.SaveChanges();
        return new Result(undone, rows.Count - undone, kept);
    }

    /// <summary>Each student's newest fee definition, which is the one charged.</summary>
    private static Dictionary<int, FeeDefinition> Definitions(ArqamDbContext db, List<int> ids) =>
        db.FeeDefinitions.Where(d => d.StudentId != null && ids.Contains(d.StudentId.Value)).ToList()
            .GroupBy(d => d.StudentId!.Value).ToDictionary(g => g.Key, g => g.MaxBy(d => d.Id)!);

    private static void Revise(FeeDefinition d, int fee)
    {
        d.TuitionFee = fee;
        d.RevisionDate = DateTime.Today;
        d.RevisionNo = (d.RevisionNo ?? 0) + 1;
    }

    private static void LogFee(ArqamDbContext db, int cc, int old, int fee, DateTime now, string reason) =>
        db.FeeIncreases.Add(new FeeIncrease { StudentId = cc, CurrentFee = old, IncreasedAmount = fee - old, NewFee = fee, UpdatedOn = now, Reason = reason });
}
