using ArqamBase.App.Core;
using ArqamBase.App.Screens;
using ArqamBase.Data;

namespace ArqamBase.App.Shell;

/// <summary>One entry in the navigation pane and ribbon.</summary>
public sealed record ScreenInfo(string Key, string Title, string Group, char Glyph, int Phase, string Replaces = "",
    Func<ScreenContext, ScreenBase>? Create = null, bool AdminOnly = false);

public static class ScreenCatalog
{
    public static readonly IReadOnlyList<ScreenInfo> All =
    [
        new("dashboard", "Dashboard", "Home", Icons.Home, 1, Create: c => new DashboardScreen(c)),

        new("students", "Students", "Students", Icons.Person, 2, "frmStudents", c => new StudentsScreen(c)),
        new("family", "Family", "Students", Icons.People, 2, "frmFamilyDetails", c => new FamilyScreen(c)),
        new("classes", "Class information", "Students", Icons.School, 6, "frmClassInformation", c => new ClassInformationScreen(c)),
        new("promotion", "Promotion", "Students", Icons.Up, 6, "frmClassPromote", c => new PromotionScreen(c)),

        new("ledger", "Fee ledger", "Fees", Icons.Ledger, 3, "Ledger", c => new FeeLedgerScreen(c)),
        new("periodicfee", "Periodic fee update", "Fees", Icons.Refresh, 3, "Feeupdate", c => new PeriodicFeeScreen(c)),
        new("feedef", "Fee definition", "Fees", Icons.Money, 3, "frmFeeDefinition, frmClassFeeIncrease", c => new FeeDefinitionScreen(c)),
        new("challans", "Print challans", "Fees", Icons.Print, 3, "frmPrintChallanClasewise", c => new PrintChallansScreen(c)),

        new("attendance", "Mark attendance", "Attendance", Icons.Check, 6, "frmClassAttendance", c => new AttendanceScreen(c)),
        new("staffattendance", "Staff attendance", "Attendance", Icons.IdCard, 6, Create: c => new StaffAttendanceScreen(c)),
        new("staffschedule", "Staff schedule", "Attendance", Icons.Clock, 6, Create: c => new StaffScheduleScreen(c), AdminOnly: true),
        new("holidays", "Holidays", "Attendance", Icons.Calendar, 1, Create: c => new SetupListsScreen(c, "Holidays")),

        new("staff", "Staff", "Staff & salaries", Icons.IdCard, 6, "frmStaff", c => new StaffScreen(c)),
        new("salary", "Salary sheet", "Staff & salaries", Icons.Money, 7, "Excel salary sheets", c => new SalarySheetScreen(c), AdminOnly: true),
        new("advances", "Employee advances", "Staff & salaries", Icons.Receipt, 7, "Advance Request Form", c => new AdvancesScreen(c), AdminOnly: true),
        new("joboffers", "Job offer letters", "Staff & salaries", Icons.Document, 7, "Job offer letter (Word)", c => new JobOfferTemplatesScreen(c), AdminOnly: true),

        new("vouchers", "Daily voucher", "Accounts", Icons.Receipt, 8, "Trans_head, table1", c => new VouchersScreen(c)),
        new("coa", "Chart of accounts", "Accounts", Icons.Book, 8, "Enter Accounts, Account Types", c => new ChartOfAccountsScreen(c)),
        new("accledger", "Account ledger", "Accounts", Icons.Ledger, 8, "Account ledger reports", c => new AccountLedgerScreen(c)),

        new("sendmessage", "Send message", "Messages", Icons.Send, 5, Create: c => new SendToScreen(c)),
        new("messages", "WhatsApp, email & SMS", "Messages", Icons.Chat, 5, "frmUnpaidWhatsApp, frmWhatsAppsend", c => new MessagesScreen(c), AdminOnly: true),
        new("messagetemplates", "Message templates", "Messages", Icons.Document, 5, Create: c => new MessageTemplatesScreen(c), AdminOnly: true),
        new("messagesettings", "Message settings", "Messages", Icons.Settings, 5, Create: c => new MessageSettingsScreen(c), AdminOnly: true),
        new("googlecontacts", "Google Contacts", "Messages", Icons.People, 5, "GoogleContacts, modGoogleContacts", c => new GoogleContactsScreen(c), AdminOnly: true),

        new("reports", "Reports centre", "Reports", Icons.Chart, 4, "the Access reports", c => new ReportsScreen(c)),

        new("setuplists", "Setup lists", "Setup", Icons.Grid, 1, Create: c => new SetupListsScreen(c)),
        new("schoolinfo", "School information", "Setup", Icons.School, 2, "CampusInfo", c => new SchoolInfoScreen(c)),
        new("permissions", "Permissions", "Setup", Icons.Lock, 9, Create: c => new PermissionsScreen(c), AdminOnly: true),
        new("settings", "Settings", "Setup", Icons.Settings, 1, Create: c => new SettingsScreen(c)),
    ];

    public static ScreenInfo Get(string key) => All.First(s => s.Key == key);

    /// <summary>The screens this user sees in the navigation pane, ribbon and dashboard.</summary>
    public static IEnumerable<ScreenInfo> For(UserSession session) =>
        All.Where(s => (!s.AdminOnly || session.IsAdmin) && (!IsGrantable(s) || session.CanViewScreen(s.Key, Area(s))));

    /// <summary>
    /// Screens whose rights an Admin sets on the Permissions screen. The dashboard and Settings are everyone's;
    /// Admin-only screens stay Admin-only.
    /// </summary>
    public static bool IsGrantable(ScreenInfo s) => !s.AdminOnly && Area(s) is not null;

    /// <summary>Whether the user may see students' fees: whoever may open the fee ledger.</summary>
    public static bool SeesFees(UserSession session) => For(session).Any(s => s.Key == "ledger");

    /// <summary>Screens where "Change" means something: they check it before saving. On the others the Change tick is not offered.</summary>
    public static bool HasChangeRight(ScreenInfo s) => s.Key is "students" or "family" or "promotion" or "ledger" or "periodicfee" or "feedef" or "attendance" or "staffattendance"
        or "holidays" or "staff" or "vouchers" or "coa" or "accledger" or "setuplists" or "schoolinfo";

    /// <summary>Why a screen has no Change tick, shown on the Permissions screen.</summary>
    public static string NoChangeReason(ScreenInfo s) => s.Key switch
    {
        "sendmessage" => "Whoever sees it can send",
        _ when s.Create is null => "Screen not built yet",
        _ => "Nothing to change on this screen",
    };

    /// <summary>What a role had before any Permissions screen setting: these are also the defaults the screen starts from.</summary>
    public static (bool View, bool Change) BuiltIn(ScreenInfo s, AppRole role)
    {
        var probe = new UserSession { UserName = "", DisplayName = "", Role = role, SqlLoginName = "" };
        var area = Area(s);
        var view = !s.AdminOnly && probe.CanViewScreen(s.Key, area);
        return (view, view && area is { } b && HasChangeRight(s) && probe.CanChange(s.Key, b));
    }

    /// <summary>The area a screen belongs to; none for the dashboard and Settings, which everyone has.</summary>
    public static AppArea? Area(ScreenInfo s) => s.Key switch
    {
        "dashboard" or "settings" or "permissions" => null,
        "holidays" => AppArea.Setup,
        "staffattendance" or "staffschedule" => AppArea.Staff,
        _ => s.Group switch
        {
            "Students" => AppArea.Students,
            "Fees" => AppArea.Fees,
            "Attendance" => AppArea.Attendance,
            "Staff & salaries" => AppArea.Staff,
            "Accounts" => AppArea.Accounts,
            "Messages" => AppArea.Messages,
            "Reports" => AppArea.Reports,
            _ => AppArea.Setup,
        },
    };

    public static ScreenBase CreateScreen(ScreenInfo info, ScreenContext ctx) =>
        info.Create?.Invoke(ctx) ?? new ComingSoonScreen(ctx, info.Title, info.Phase, info.Replaces);
}
