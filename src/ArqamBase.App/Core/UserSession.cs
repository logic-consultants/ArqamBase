using ArqamBase.Data;
using Microsoft.Win32.SafeHandles;

namespace ArqamBase.App.Core;

/// <summary>The signed-in app user, their role, and the Windows account used for SQL Server.</summary>
public sealed class UserSession : IDisposable
{
    public required string UserName { get; init; }
    public required string DisplayName { get; init; }
    public required AppRole Role { get; init; }
    /// <summary>The SQL Server login, e.g. DAS-SVR\feeclerk1.</summary>
    public required string SqlLoginName { get; init; }
    public SafeAccessTokenHandle? WindowsToken { get; init; }
    public bool CreatedFirstAdmin { get; init; }
    public bool MustChangePassword { get; set; }

    public bool IsAdmin => Role == AppRole.Admin;

    /// <summary>Whether the dashboard shows this user amounts of money (fees received and owed, expenses): only an Admin and the Accountant.</summary>
    public bool SeesMoney => Role is AppRole.Admin or AppRole.Accountant;

    /// <summary>The departments (coordinator) or classes and sections (teacher in charge) this user looks after.</summary>
    public IReadOnlyList<UserScope> Scopes { get; init; } = [];

    /// <summary>This role's rights per screen as set on the Permissions screen (screens without a row keep the built-in rights).</summary>
    public IReadOnlyDictionary<string, (bool View, bool Change)> ScreenRights { get; init; } = new Dictionary<string, (bool, bool)>();

    /// <summary>Whether this user sees a screen: an Admin always; otherwise as set on the Permissions screen, else by its area.</summary>
    public bool CanViewScreen(string screenKey, AppArea? area) =>
        IsAdmin || (ScreenRights.TryGetValue(screenKey, out var r) ? r.View : BuiltInView(screenKey, area));

    /// <summary>Whether this user may change data on a screen: an Admin always; otherwise as set on the Permissions screen, else by its area.</summary>
    public bool CanChange(string screenKey, AppArea area) =>
        IsAdmin || (ScreenRights.TryGetValue(screenKey, out var r) ? r.View && r.Change : BuiltInChange(screenKey, area));

    // Rights before any Permissions screen setting: by area, but for these screens.
    private bool BuiltInView(string screenKey, AppArea? area) => screenKey == "sendmessage"
        ? Role is AppRole.Manager or AppRole.Accountant or AppRole.Coordinator
        : area is not { } a || CanView(a);

    private bool BuiltInChange(string screenKey, AppArea area) => screenKey is "feedef" or "periodicfee" ? Role == AppRole.Manager : CanEdit(area);

    public static string RoleLabel(AppRole role) => role switch
    {
        AppRole.FeeClerk => "Fee clerk",
        AppRole.ReadOnly => "Read-only",
        AppRole.TeacherInCharge => "Teacher in charge",
        _ => role.ToString()
    };

    /// <summary>Area-level edit rights. Coordinators and teachers in charge mark attendance only where <see cref="Covers"/> allows.</summary>
    public bool CanEdit(AppArea area) => Role switch
    {
        AppRole.Admin => true,
        AppRole.Manager => area != AppArea.Accounts,
        AppRole.FeeClerk => area == AppArea.Fees,
        AppRole.Admissions => area is AppArea.Students or AppArea.Attendance,
        AppRole.Coordinator or AppRole.TeacherInCharge => area == AppArea.Attendance,
        AppRole.Accountant => area == AppArea.Accounts,
        _ => false
    };

    /// <summary>
    /// Which areas the user sees. A coordinator sees students, attendance and their reports, a teacher in charge only
    /// attendance. The accounts are seen only by an Admin, the Accountant and read-only users. Everyone else, a Manager too, sees the rest.
    /// </summary>
    public bool CanView(AppArea area) => Role switch
    {
        AppRole.Coordinator => area is AppArea.Students or AppArea.Attendance or AppArea.Reports,
        AppRole.TeacherInCharge => area is AppArea.Attendance or AppArea.Reports,
        _ when area == AppArea.Accounts => Role is AppRole.Admin or AppRole.Accountant or AppRole.ReadOnly,
        _ => true
    };

    /// <summary>Whether attendance is limited to the user's departments or classes.</summary>
    public bool IsScoped => Role is AppRole.Coordinator or AppRole.TeacherInCharge;

    /// <summary>Whether the user may see and mark this class and section (in this department); everyone does unless scoped.</summary>
    public bool Covers(int? departmentId, int classId, int? sectionId) =>
        !IsScoped || Scopes.Any(s => (s.DepartmentId is int d && d == departmentId)
                                     || (s.ClassId == classId && (sectionId is null || s.SectionId == sectionId)));

    /// <summary>Only an Admin may mark or change an earlier day's attendance; everyone else marks today's.</summary>
    public bool CanChangeDay(DateTime date) => IsAdmin || date.Date == DateTime.Today;

    public void Dispose() => WindowsToken?.Dispose();
}

public enum AppArea { Setup, Students, Fees, Attendance, Staff, Accounts, Messages, Reports }
