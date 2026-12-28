using ArqamBase.App.Controls;
using ArqamBase.App.Core;
using ArqamBase.App.Shell;
using ArqamBase.Data;
using Krypton.Toolkit;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Screens;

/// <summary>
/// Start page, different for each role (see the constructor). Amounts of money are shown to, and read from the database for,
/// only an Admin and the Accountant (<see cref="UserSession.SeesMoney"/>). A part whose screen the role may not open is left out.
/// Loads in the background; Refresh reloads.
/// </summary>
public sealed class DashboardScreen : ScreenBase
{
    // What this user's dashboard is made of; nothing else is read from the database.
    private readonly bool _money, _challans, _attendance, _staff, _vouchers, _newStudents, _absent, _staffAway;
    private readonly HashSet<string> _canOpen;
    private readonly KryptonComboBox _school = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly KryptonComboBox _month = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly KryptonLabel _updated = new() { AutoSize = false, Width = 120, Height = 24, StateCommon = { ShortText = { Color1 = Theme.Muted } } };
    private readonly DashTile _onRoll, _today, _expenses, _monthTile, _unpaid, _voucherTile, _receiptsToday, _pastDue, _dueSoon, _newTile, _present, _absentTile, _staffTile;
    private readonly DashTile[] _tiles;
    private readonly DayBarChart _chart = new() { Dock = DockStyle.Top };
    private readonly Label _facts = new() { Dock = DockStyle.Top, AutoSize = false, Height = 44, Padding = new Padding(0, 8, 0, 0) };
    private readonly AttentionList _todo = new() { Dock = DockStyle.Top };
    private readonly AccessGrid _receipts = Grid();
    private readonly AccessGrid _registers = Grid();
    private readonly Label _registersInfo = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly ListCard<VoucherRow> _voucherList;
    private readonly ListCard<StudentRow> _newList;
    private readonly ListCard<AbsentRow> _absentList;
    private readonly ListCard<StaffRow> _staffList;
    private CancellationTokenSource? _loading;
    private bool _ready;

    public DashboardScreen(ScreenContext ctx) : base(ctx)
    {
        var role = ctx.Session.Role;
        _canOpen = ScreenCatalog.For(ctx.Session).Where(i => i.Create is not null).Select(i => i.Key).ToHashSet();
        bool For(string screen, params AppRole[] roles) => roles.Contains(role) && _canOpen.Contains(screen);

        _money = ctx.Session.SeesMoney;
        _challans = _money || For("ledger", AppRole.FeeClerk);
        _vouchers = For("vouchers", AppRole.Accountant);
        _attendance = For("attendance", AppRole.Admin, AppRole.Manager, AppRole.Admissions, AppRole.ReadOnly, AppRole.Coordinator, AppRole.TeacherInCharge);
        _staff = For("staffattendance", AppRole.Admin, AppRole.Manager, AppRole.ReadOnly);
        _newStudents = For("students", AppRole.Manager, AppRole.Admissions, AppRole.ReadOnly);
        _absent = _attendance && role is AppRole.Coordinator or AppRole.TeacherInCharge;
        _staffAway = _staff && role == AppRole.Manager;

        _onRoll = Tile(ctx.Session.IsScoped ? "My students" : "Students on roll", Icons.Person, "students");
        _today = Tile("Fee received today", Icons.Money, "ledger");
        _expenses = Tile("Expenses today", Icons.Receipt, "vouchers");
        _monthTile = Tile("Received this month", Icons.Chart, "reports");
        _unpaid = Tile("Unpaid challans", Icons.Receipt, "ledger");
        _voucherTile = Tile("Last daily voucher", Icons.Book, "vouchers");
        _receiptsToday = Tile("Receipts today", Icons.Money, "ledger");
        _pastDue = Tile("Past their due date", Icons.Clock, "ledger");
        _dueSoon = Tile("Due in the next 7 days", Icons.Calendar, "ledger");
        _newTile = Tile("New admissions this month", Icons.Add, "students");
        _present = Tile("Students present", Icons.Check, "attendance");
        _absentTile = Tile("Students absent", Icons.Cross, "attendance");
        _staffTile = Tile("Staff present", Icons.IdCard, "staffattendance");
        _tiles = role switch
        {
            AppRole.Admin => [_onRoll, _today, _expenses, _monthTile, _unpaid, _present, _staffTile],
            AppRole.Accountant => [_today, _monthTile, _unpaid, .. Only(_vouchers, _voucherTile)],
            AppRole.FeeClerk => [.. Only(_challans, _receiptsToday, _unpaid, _pastDue, _dueSoon), _onRoll],
            AppRole.Admissions => [_onRoll, _newTile, .. Only(_attendance, _present)],
            AppRole.Coordinator or AppRole.TeacherInCharge => [_onRoll, .. Only(_attendance, _present, _absentTile)],
            _ => [_onRoll, _newTile, .. Only(_attendance, _present, _absentTile), .. Only(_staff, _staffTile)],
        };
        var tiles = new TileGrid();
        tiles.Controls.AddRange(_tiles);

        _voucherList = new("Daily vouchers", "Search vouchers", r => $"{r.No} {r.Date:dd/MM/yyyy} {r.Type}", BindVoucherColumns,
            r => { if (_canOpen.Contains("vouchers")) Ctx.OpenScreenAt("vouchers", r.Id); });
        _newList = new("Latest admissions", "Search name, father or CC", r => $"{r.CC} {r.Student} {r.Father} {r.Class} {r.Section}", BindStudentColumns, r => OpenStudent(r.CC));
        _absentList = new("Absent and on leave today", "Search name or CC", r => $"{r.CC} {r.Student} {r.Class} {r.Section}", BindAbsentColumns, r => OpenStudent(r.CC));
        _staffList = new("Staff absent, on leave or late today", "Search staff", r => $"{r.Name} {r.Designation} {r.Status}", BindStaffColumns,
            _ => { if (_canOpen.Contains("staffattendance")) Ctx.OpenScreen("staffattendance"); });

        // The parts in reading order: the first one stands beside "Needs attention", the rest go two by two under them.
        var parts = new List<Control>();
        if (_money) parts.Add(ChartCard());
        if (_challans) parts.Add(ReceiptsCard());
        if (_vouchers) parts.Add(_voucherList.Card);
        if (role == AppRole.Admissions && _newStudents) parts.Add(_newList.Card);
        if (_attendance) parts.Add(RegistersCard());
        if (_absent) parts.Add(_absentList.Card);
        if (_staffAway) parts.Add(_staffList.Card);
        if (role != AppRole.Admissions && _newStudents) parts.Add(_newList.Card);

        var todoCard = new Card("Needs attention");
        todoCard.AddTop(_todo);
        var content = new StackPanel { Padding = new Padding(0, 0, 4, 0) };
        content.AddTop(Header(), tiles, Columns(new RatioColumns(2f, 1f), [.. parts.Take(1), todoCard]));
        foreach (var pair in parts.Skip(1).Chunk(2)) content.AddTop(Columns(new RatioColumns(1f, 1f) { StackBelow = 900 }, pair));

        var scroll = new KryptonPanel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(content);
        Controls.Add(scroll);

        LoadChoices();
        Theme.Changed += OnThemeChanged;
        _ready = true;
        _ = LoadAsync();
    }

    public override string StatusText => "Dashboard";
    public override IReadOnlyList<ScreenCommandGroup> Commands => [new("Dashboard", new ScreenCommand("Refresh", Icons.Refresh, () => _ = LoadAsync()))];
    public override void Reload() => _ = LoadAsync();

    // ----- Building -----

    private static DashTile[] Only(bool show, params DashTile[] tiles) => show ? tiles : [];

    private static RatioColumns Columns(RatioColumns row, IEnumerable<Control> cards)
    {
        foreach (var (card, i) in cards.Select((c, i) => (c, i))) { card.TabIndex = i; row.Controls.Add(card); }
        return row;
    }

    private Card ChartCard()
    {
        var card = new Card("Fee received and expenses each day");
        card.SetHeaderControl(_month);
        card.AddTop(_chart, _facts);
        return card;
    }

    private Card ReceiptsCard()
    {
        var card = new Card("Latest fee receipts");
        card.SetHeaderControl(Button("Open fee ledger", "ledger"));
        card.AddTop(_receipts);
        _receipts.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _receipts.Rows[e.RowIndex].DataBoundItem is ReceiptRow r && _canOpen.Contains("ledger")) Ctx.OpenScreenAt("ledger", r.CC);
        };
        return card;
    }

    private Card RegistersCard()
    {
        var card = new Card("Attendance today");
        card.SetHeaderControl(Button("Mark attendance", "attendance"));
        var info = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = Color.Transparent };
        info.Controls.Add(_registersInfo);
        card.AddTop(info, _registers);
        _registers.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.CellStyle is null || _registers.Rows[e.RowIndex].DataBoundItem is not RegisterRow r) return;
            if (_registers.Columns[e.ColumnIndex].DataPropertyName == nameof(RegisterRow.State))
                e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = r.Marked ? Theme.Good : Theme.Warning;
        };
        _registers.CellPainting += PaintRate;
        return card;
    }

    private void OpenStudent(int cc)
    {
        if (_canOpen.Contains("students")) Ctx.OpenScreenAt("students", cc);
    }

    /// <summary>A titled box with a search box and a grid with the standard heading filters. Double-clicking a row runs <c>open</c>.</summary>
    private sealed class ListCard<T> where T : class
    {
        private readonly AccessGrid _grid = Grid();
        private readonly KryptonTextBox _search;
        private readonly Func<T, string> _text;
        private readonly Action<AccessGrid> _columns;
        private FilterBindingList<T>? _list;

        public ListCard(string title, string hint, Func<T, string> text, Action<AccessGrid> columns, Action<T> open)
        {
            (_text, _columns) = (text, columns);
            _grid.ShowFilters = true;
            _search = Bar.Search(hint, 200);
            Card = new Card(title);
            Card.SetHeaderControl(_search);
            Card.AddTop(_grid);
            _search.TextChanged += (_, _) => Search();
            _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].DataBoundItem is T row) open(row); };
        }

        public Card Card { get; }

        public void Show(List<T> rows)
        {
            _grid.ResetColumns();
            _columns(_grid);
            _list = new FilterBindingList<T>(rows);
            Search();
            _grid.Bind(_list);
            _grid.ClearSelection();
            FitHeight(_grid, 8);
        }

        private void Search()
        {
            var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _list?.SetSearch(words.Length == 0 ? null : r => words.All(w => _text(r).Contains(w, StringComparison.OrdinalIgnoreCase)));
        }
    }

    private Control Header()
    {
        var hour = DateTime.Now.Hour;
        var greeting = hour < 12 ? "Good morning" : hour < 17 ? "Good afternoon" : "Good evening";
        var year = DateTime.Today.Month >= 7 ? DateTime.Today.Year : DateTime.Today.Year - 1;
        var title = new KryptonLabel { AutoSize = true, LabelStyle = LabelStyle.TitlePanel, Text = $"{greeting}, {Ctx.Session.DisplayName}" };
        var date = new KryptonLabel { AutoSize = true, Text = $"{DateTime.Today:dddd, d MMMM yyyy}  ·  Academic year {year}-{(year + 1) % 100:00}", Margin = new Padding(3, 9, 3, 3) };
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, BackColor = Color.Transparent, Margin = Padding.Empty };
        left.Controls.AddRange([title, date]);

        var refresh = new KryptonButton { Text = "Refresh", Width = 100, Height = 28, Values = { Image = Icons.Small(Icons.Refresh) } };
        refresh.Click += (_, _) => _ = LoadAsync();
        _updated.Margin = new Padding(3, 8, 3, 3);
        _school.Margin = new Padding(3, 4, 3, 3);
        refresh.Margin = new Padding(3, 3, 0, 3);
        var right = new FlowLayoutPanel { Dock = DockStyle.Right, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
        right.Controls.AddRange([_school, _updated, refresh]);

        // Fixed widths, so the right side never runs past the edge whatever the text says.
        var row = new Panel { Height = 36 + Card.Gap, BackColor = Color.Transparent, Padding = new Padding(0, 0, 0, Card.Gap) };
        row.Controls.Add(left);
        row.Controls.Add(right);
        row.Layout += (_, _) =>
        {
            var width = right.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.Width + c.Margin.Horizontal);
            if (right.Width != width) right.Width = width;
        };
        return row;
    }

    private DashTile Tile(string caption, char glyph, string screen) =>
        new(caption, glyph, _canOpen.Contains(screen) ? () => Ctx.OpenScreen(screen) : null);

    private Control Button(string text, string screen)
    {
        var b = new KryptonButton { Text = text, AutoSize = true, Enabled = _canOpen.Contains(screen) };
        b.Click += (_, _) => Ctx.OpenScreen(screen);
        return b;
    }

    private static AccessGrid Grid() => new()
    {
        ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToOrderColumns = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, ShowFilters = false, RowHeadersVisible = false,
        Dock = DockStyle.Top, ScrollBars = ScrollBars.Horizontal,
    };

    /// <summary>Schools for the filter, and the last twelve months for the chart.</summary>
    private void LoadChoices()
    {
        _school.Items.Add(new Inputs.Item<int?>(null, "All schools"));
        try
        {
            using var db = Ctx.Config.CreateContext(Ctx.Session);
            foreach (var s in db.Schools.AsNoTracking().Where(s => !s.IsDeleted).OrderBy(s => s.Name).ToList())
                _school.Items.Add(new Inputs.Item<int?>(s.Id, s.Name ?? s.Code ?? $"School {s.Id}"));
        }
        catch (Microsoft.Data.SqlClient.SqlException) { }
        _school.DisplayMember = nameof(Inputs.Item<int?>.Text);
        _school.SelectedIndex = 0;
        _school.Visible = _school.Items.Count > 2 && !Ctx.Session.IsScoped;
        _school.SelectedIndexChanged += (_, _) => { if (_ready) _ = LoadAsync(); };

        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        for (var i = 0; i < 12; i++) _month.Items.Add(new Inputs.Item<DateTime>(month.AddMonths(-i), month.AddMonths(-i).ToString("MMMM yyyy")));
        _month.DisplayMember = nameof(Inputs.Item<DateTime>.Text);
        _month.SelectedIndex = 0;
        _month.SelectedIndexChanged += (_, _) => { if (_ready) _ = LoadAsync(); };
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _updated.StateCommon.ShortText.Color1 = Theme.Muted;
        _facts.ForeColor = _registersInfo.ForeColor = Theme.Text;
        foreach (var t in _tiles) { t.SizeToFont(); t.Invalidate(); }
        _chart.Invalidate();
        _todo.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= OnThemeChanged; _loading?.Cancel(); }
        base.Dispose(disposing);
    }

    // ----- Loading -----

    private async Task LoadAsync()
    {
        _loading?.Cancel();
        var cancel = (_loading = new CancellationTokenSource()).Token;
        var school = (_school.SelectedItem as Inputs.Item<int?>)?.Value;
        var month = (_month.SelectedItem as Inputs.Item<DateTime>)?.Value ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _updated.Text = "Loading…";
        DashData data;
        try
        {
            data = await Task.Run(() => Query(school, month), cancel);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            if (cancel.IsCancellationRequested || IsDisposed) return;
            _updated.Text = "Could not load";
            Program.ShowError("Could not load the dashboard.", ex);
            return;
        }
        if (cancel.IsCancellationRequested || IsDisposed) return;
        Show(data);
        _updated.Text = $"Updated {DateTime.Now:HH:mm}";
    }

    /// <summary>The figures for the parts this user has; the others stay empty.</summary>
    private sealed class DashData
    {
        public int OnRoll, Girls, Boys, NewThisMonth, LeftThisMonth;
        public DateTime Month;
        // Money: only for an Admin and the Accountant.
        public long TodayAmount, TodayCash, MonthCash, Before, PastDueAmount;
        public long[] Days = [];
        public string BeforeText = "";
        public decimal[] Expenses = [];
        public decimal ExpensesToday, ExpensesThisMonth, LastExpenses;
        public DateTime? LastExpenseDay;
        public int ToPost;
        // Counts of challans and receipts.
        public int TodayCount, MonthCount, Unpaid, PastDue, PastDueFamilies, DueSoon;
        public List<ReceiptRow> Receipts = [];
        public string? MissingPeriod;
        public DateTime PeriodMonth;
        public List<VoucherRow> Vouchers = [];
        public bool SchoolDay;
        public List<RegisterRow> Registers = [];
        public int Here, Marks, Absent, OnLeave;
        public List<AbsentRow> AbsentStudents = [];
        public List<StudentRow> NewStudents = [];
        public int StaffOn, StaffMarked, StaffHere, StaffLate, StaffLeave;
        public List<StaffRow> StaffAway = [];
        public string? SalaryNote;
    }

    private sealed class ReceiptRow
    {
        public DateTime? Date { get; init; }
        public int? Receipt { get; init; }
        public int CC { get; init; }
        public string Student { get; init; } = "";
        public string Class { get; init; } = "";
        public int? Amount { get; init; }
        public string Mode { get; init; } = "";
    }

    private sealed class RegisterRow
    {
        public string Class { get; init; } = "";
        public string Section { get; init; } = "";
        public string Present { get; init; } = "—";
        public string Absent { get; init; } = "—";
        public int? Rate { get; init; }
        public string State { get; init; } = "";
        public bool Marked { get; init; }
        public string SortName { get; init; } = "";
    }

    private sealed class VoucherRow
    {
        public int Id { get; init; }
        public DateTime Date { get; init; }
        public int No { get; init; }
        public string Type { get; init; } = "";
        public int Lines { get; init; }
        public decimal Income { get; init; }
        public decimal Expenses { get; init; }
    }

    private sealed class StudentRow
    {
        public DateTime? Date { get; init; }
        public int CC { get; init; }
        public string Student { get; init; } = "";
        public string Father { get; init; } = "";
        public string Class { get; init; } = "";
        public string Section { get; init; } = "";
    }

    private sealed class AbsentRow
    {
        public string Class { get; init; } = "";
        public string Section { get; init; } = "";
        public int CC { get; init; }
        public string Student { get; init; } = "";
        public string Status { get; init; } = "";
    }

    private sealed class StaffRow
    {
        public string Name { get; init; } = "";
        public string Designation { get; init; } = "";
        public string Status { get; init; } = "";
    }

    /// <summary>Cash receipts have codes starting CR (CR, CRB); the rest are bank and online deposits.</summary>
    private static bool IsCash(string? code) => code?.StartsWith("CR", StringComparison.OrdinalIgnoreCase) == true;

    private DashData Query(int? schoolId, DateTime month)
    {
        var today = DateTime.Today;
        var thisMonth = new DateTime(today.Year, today.Month, 1);
        var d = new DashData { Month = month };
        using var db = Ctx.Config.CreateContext(Ctx.Session);

        var classes = db.Classes.AsNoTracking().Select(c => new { c.Id, c.Name, c.SortName, c.DepartmentId }).ToList();
        var schoolOf = db.Departments.AsNoTracking().Select(x => new { x.Id, x.SchoolId }).ToDictionary(x => x.Id, x => x.SchoolId);
        var classIds = schoolId is null ? null
            : classes.Where(c => c.DepartmentId is int dep && schoolOf.GetValueOrDefault(dep) == schoolId).Select(c => c.Id).ToList();
        var className = classes.ToDictionary(c => c.Id, c => c.Name ?? "");
        var department = classes.ToDictionary(c => c.Id, c => c.DepartmentId);
        var sectionName = db.Sections.AsNoTracking().Select(s => new { s.Id, s.Name }).ToDictionary(s => s.Id, s => s.Name ?? "");
        string Class(int? id) => id is int c ? className.GetValueOrDefault(c, "") : "";
        string Section(int? id) => id is int s ? sectionName.GetValueOrDefault(s, "") : "";

        // A coordinator or teacher in charge counts only their own students.
        var students = db.Students.AsNoTracking().Where(s => s.OnRoll);
        if (classIds is not null) students = students.Where(s => s.ClassId != null && classIds.Contains(s.ClassId.Value));
        var roll = students.Select(s => new { s.Id, s.Sex, s.AdmissionDate, s.ClassId, s.SectionId }).ToList();
        if (Ctx.Session.IsScoped)
            roll = roll.Where(s => s.ClassId is int c && s.SectionId is int sec && Ctx.Session.Covers(department.GetValueOrDefault(c), c, sec)).ToList();
        d.OnRoll = roll.Count;
        d.Girls = roll.Count(s => string.Equals(s.Sex?.Trim(), "FEMALE", StringComparison.OrdinalIgnoreCase));
        d.Boys = roll.Count(s => string.Equals(s.Sex?.Trim(), "MALE", StringComparison.OrdinalIgnoreCase));
        d.NewThisMonth = roll.Count(s => s.AdmissionDate >= thisMonth);

        if (_newStudents)
        {
            var left = db.Students.AsNoTracking().Where(s => !s.OnRoll && s.LeavingDate >= thisMonth && s.LeavingDate <= today);
            if (classIds is not null) left = left.Where(s => s.ClassId != null && classIds.Contains(s.ClassId.Value));
            d.LeftThisMonth = left.Count();
            d.NewStudents = students.Where(s => s.AdmissionDate != null && s.AdmissionDate <= today)
                .OrderByDescending(s => s.AdmissionDate).ThenByDescending(s => s.Id).Take(30)
                .Select(s => new { s.AdmissionDate, s.Id, s.Name, Father = s.Family!.FatherName, s.ClassId, s.SectionId }).ToList()
                .Select(s => new StudentRow
                {
                    Date = s.AdmissionDate, CC = s.Id, Student = s.Name ?? "", Father = s.Father ?? "", Class = Class(s.ClassId), Section = Section(s.SectionId),
                }).ToList();
        }

        if (_challans) QueryFees(db, d, classIds, Class);
        // The periodic fee is run by whoever may open that screen (an Admin, the Manager), and matters to the fee clerk too.
        if (_challans || _canOpen.Contains("periodicfee") && Ctx.Session.Role == AppRole.Manager)
        {
            // Challans for this month (or next month from the 20th) should exist. Checked for all schools.
            d.PeriodMonth = today.Day >= 20 ? thisMonth.AddMonths(1) : thisMonth;
            var from = d.PeriodMonth.AddMonths(-2);
            var key = FeeChallanData.PeriodKey(FeeChallanData.Period(d.PeriodMonth));
            var periods = db.FeeChallans.AsNoTracking().Where(c => !c.IsDeleted && c.IssueDate >= from).Select(c => c.Period).Distinct().ToList();
            if (!periods.Any(p => FeeChallanData.PeriodKey(p) == key)) d.MissingPeriod = FeeChallanData.Period(d.PeriodMonth);
        }
        if (_money) QueryExpenses(db, d);
        if (_vouchers) QueryVouchers(db, d);

        d.SchoolDay = today.DayOfWeek != DayOfWeek.Sunday && !db.Calendar.AsNoTracking().Any(c => c.Date == today && c.IsHoliday);
        var statusName = _absent || _staffAway
            ? db.AttendanceStatuses.AsNoTracking().ToDictionary(s => s.Code, s => s.Name) : [];

        if (_attendance)
        {
            var sections = roll.Where(s => s.ClassId != null && s.SectionId != null)
                .Select(s => new { ClassId = s.ClassId!.Value, SectionId = s.SectionId!.Value }).Distinct().ToList();
            var taken = db.AttendanceRegisters.AsNoTracking().Where(r => r.Date == today)
                .Select(r => new
                {
                    r.Id, r.ClassId, r.SectionId, r.IsLocked, Present = r.Marks.Count(m => m.Status == "P" || m.Status == "T"),
                    Leave = r.Marks.Count(m => m.Status == "L"), All = r.Marks.Count(),
                }).ToList();
            var registers = new List<int>();
            foreach (var s in sections)
            {
                var r = taken.FirstOrDefault(t => t.ClassId == s.ClassId && t.SectionId == s.SectionId);
                var marked = r is { All: > 0 };
                if (marked)
                {
                    registers.Add(r!.Id);
                    d.Here += r.Present;
                    d.OnLeave += r.Leave;
                    d.Marks += r.All;
                }
                d.Registers.Add(new RegisterRow
                {
                    Class = Class(s.ClassId),
                    SortName = classes.FirstOrDefault(c => c.Id == s.ClassId)?.SortName ?? "",
                    Section = Section(s.SectionId),
                    Present = marked ? r!.Present.ToString() : "—",
                    Absent = marked ? (r!.All - r.Present).ToString() : "—",
                    Rate = marked ? (int)Math.Round(100.0 * r!.Present / r.All) : null,
                    State = !marked ? "Not marked" : r!.IsLocked ? "Locked" : "Saved",
                    Marked = marked,
                });
            }
            d.Absent = d.Marks - d.Here - d.OnLeave;
            d.Registers = d.Registers.OrderBy(r => r.Marked).ThenBy(r => r.SortName).ThenBy(r => r.Section).ToList();

            if (_absent && registers.Count > 0)
                d.AbsentStudents = (from m in db.StudentAttendance.AsNoTracking()
                                    join r in db.AttendanceRegisters on m.RegisterId equals r.Id
                                    join s in db.Students on m.StudentId equals s.Id
                                    where registers.Contains(m.RegisterId) && m.Status != "P" && m.Status != "T"
                                    select new { r.ClassId, r.SectionId, s.Id, s.Name, m.Status }).ToList()
                    .OrderBy(a => classes.FirstOrDefault(c => c.Id == a.ClassId)?.SortName).ThenBy(a => Section(a.SectionId)).ThenBy(a => a.Name)
                    .Select(a => new AbsentRow
                    {
                        Class = Class(a.ClassId), Section = Section(a.SectionId), CC = a.Id, Student = a.Name ?? "", Status = statusName.GetValueOrDefault(a.Status, a.Status),
                    }).ToList();
        }

        if (_staff)
        {
            d.StaffOn = db.Staff.AsNoTracking().Count(s => (s.LeftOn == null || s.LeftOn > today) && s.Flag != false);
            var marks = (from a in db.StaffAttendance.AsNoTracking()
                         join s in db.Staff on a.StaffId equals s.Id into found
                         from s in found.DefaultIfEmpty()
                         where a.Date == today
                         select new { a.Status, Name = s == null ? null : s.Name, Designation = s == null ? null : s.Designation }).ToList();
            d.StaffMarked = marks.Count;
            d.StaffHere = marks.Count(s => s.Status is "P" or "T");
            d.StaffLate = marks.Count(s => s.Status == "T");
            d.StaffLeave = marks.Count(s => s.Status is "L" or StaffTimes.PaidLeave);
            if (_staffAway)
                d.StaffAway = marks.Where(m => m.Status != "P").OrderBy(m => m.Status).ThenBy(m => m.Name)
                    .Select(m => new StaffRow { Name = m.Name ?? "", Designation = m.Designation ?? "", Status = statusName.GetValueOrDefault(m.Status, m.Status) }).ToList();
        }

        if (_canOpen.Contains("salary") && Ctx.Session.IsAdmin)
        {
            var last = thisMonth.AddMonths(-1);
            var period = Payroll.PeriodKey(last);
            var head = db.SalaryHeads.AsNoTracking().Where(h => h.Period == period).Select(h => new { h.IsFinal }).FirstOrDefault();
            d.SalaryNote = head is null ? $"Salary sheet for {last:MMMM} not made" : !head.IsFinal ? $"Salary sheet for {last:MMMM} is open" : null;
        }
        return d;
    }

    /// <summary>Challans and receipts. The amounts are read only for whoever sees money; the fee clerk gets counts.</summary>
    private void QueryFees(ArqamDbContext db, DashData d, List<int>? classIds, Func<int?, string> className)
    {
        var today = DateTime.Today;
        var month = d.Month;
        var challans = db.FeeChallans.AsNoTracking().Where(c => !c.IsDeleted);
        if (classIds is not null)
            challans = challans.Where(c => db.Students.Any(s => s.Id == c.StudentId && s.ClassId != null && classIds.Contains(s.ClassId.Value)));
        var codes = db.CollectionTypes.AsNoTracking().Select(t => new { t.Id, t.Code }).ToDictionary(t => t.Id, t => t.Code);
        bool Cash(int? type) => type is int t && codes.TryGetValue(t, out var c) && IsCash(c);

        d.TodayCount = challans.Count(c => c.ReceivedOn == today);
        if (_money)
        {
            var todays = challans.Where(c => c.ReceivedOn == today).Select(c => new { c.ReceivedAmount, c.CollectionTypeId }).ToList();
            d.TodayAmount = todays.Sum(c => (long)(c.ReceivedAmount ?? 0));
            d.TodayCash = todays.Where(c => Cash(c.CollectionTypeId)).Sum(c => (long)(c.ReceivedAmount ?? 0));

            d.Days = new long[DateTime.DaysInMonth(month.Year, month.Month)];
            var end = month.AddMonths(1);
            var inMonth = challans.Where(c => c.ReceivedOn >= month && c.ReceivedOn < end)
                .Select(c => new { c.ReceivedOn, c.ReceivedAmount, c.CollectionTypeId }).ToList();
            foreach (var c in inMonth) d.Days[c.ReceivedOn!.Value.Day - 1] += c.ReceivedAmount ?? 0;
            d.MonthCount = inMonth.Count;
            d.MonthCash = inMonth.Where(c => Cash(c.CollectionTypeId)).Sum(c => (long)(c.ReceivedAmount ?? 0));

            // Compare with the month before: up to the same day while the month is still running.
            var previous = month.AddMonths(-1);
            var running = month == new DateTime(today.Year, today.Month, 1);
            var upTo = running ? previous.AddDays(Math.Min(today.Day, DateTime.DaysInMonth(previous.Year, previous.Month))) : month;
            d.Before = challans.Where(c => c.ReceivedOn >= previous && c.ReceivedOn < upTo).Sum(c => (long?)c.ReceivedAmount) ?? 0;
            d.BeforeText = running ? $"{previous:MMMM} to the {today.Day}{Suffix(today.Day)}" : $"{previous:MMMM}";
        }

        var unpaid = challans.Where(c => !c.Paid);
        var soon = today.AddDays(7);
        d.Unpaid = unpaid.Count();
        d.DueSoon = unpaid.Count(c => c.DueDate >= today && c.DueDate <= soon);
        var due = unpaid.Where(c => c.DueDate < today);
        d.PastDue = due.Count();
        d.PastDueFamilies = db.Students.Where(s => s.FamilyId != null && due.Any(c => c.StudentId == s.Id)).Select(s => s.FamilyId).Distinct().Count();
        if (_money)
            d.PastDueAmount = due.Sum(c => (long?)((c.TuitionFee ?? 0) + (c.ExamsFee ?? 0) + (c.RegistrationFee ?? 0) + (c.AdmissionFee ?? 0) + (c.ProspectusFee ?? 0) + (c.Fine ?? 0) + (c.Other ?? 0))) ?? 0;

        var showAmount = _money;
        d.Receipts = challans.Where(c => c.ReceivedOn != null && c.ReceivedOn <= today && c.StudentId != null)
            .OrderByDescending(c => c.ReceivedOn).ThenByDescending(c => c.ReceiptNo).ThenByDescending(c => c.Id).Take(8)
            .Select(c => new
            {
                c.ReceivedOn, c.ReceiptNo, StudentId = c.StudentId!.Value, Amount = showAmount ? c.ReceivedAmount : null, c.CollectionTypeId,
                Student = db.Students.Where(s => s.Id == c.StudentId).Select(s => new { s.Name, s.ClassId }).FirstOrDefault(),
            }).ToList()
            .Select(c => new ReceiptRow
            {
                Date = c.ReceivedOn, Receipt = c.ReceiptNo, CC = c.StudentId, Student = c.Student?.Name ?? "", Amount = c.Amount,
                Class = className(c.Student?.ClassId),
                Mode = c.CollectionTypeId is int t && codes.TryGetValue(t, out var code) ? (IsCash(code) ? "Cash" : "Bank") : "",
            }).ToList();
    }

    /// <summary>
    /// Expenses: the voucher lines on accounts of the type Expenses, less what was given back. The accounts are not kept by school,
    /// so these are always for all schools.
    /// </summary>
    private static void QueryExpenses(ArqamDbContext db, DashData d)
    {
        var today = DateTime.Today;
        var thisMonth = new DateTime(today.Year, today.Month, 1);
        var lines = from l in db.VoucherLines.AsNoTracking()
                    join v in db.Vouchers on l.VoucherId equals (int?)v.Id
                    join a in db.Accounts on l.AccountId equals a.Id
                    join t in db.AccountTypes on a.AccountTypeId equals t.Id
                    where t.Name == "Expenses" && v.VoucherType != "Opening"
                    select new { v.VoucherDate, Amount = l.Debit - l.Credit };
        Dictionary<DateTime, decimal> ByDay(DateTime from) => lines.Where(l => l.VoucherDate >= from && l.VoucherDate < from.AddMonths(1))
            .GroupBy(l => l.VoucherDate).Select(g => new { g.Key, Sum = g.Sum(l => l.Amount) }).ToList()
            .GroupBy(g => g.Key.Date).ToDictionary(g => g.Key, g => g.Sum(x => x.Sum));

        var chosen = ByDay(d.Month);
        d.Expenses = Enumerable.Range(0, DateTime.DaysInMonth(d.Month.Year, d.Month.Month)).Select(i => chosen.GetValueOrDefault(d.Month.AddDays(i))).ToArray();
        var current = d.Month == thisMonth ? chosen : ByDay(thisMonth);
        d.ExpensesThisMonth = current.Values.Sum();
        d.ExpensesToday = current.GetValueOrDefault(today);
        d.LastExpenseDay = lines.Where(l => l.VoucherDate <= today).Max(l => (DateTime?)l.VoucherDate);
        if (d.LastExpenseDay is { } last) d.LastExpenses = lines.Where(l => l.VoucherDate == last).Sum(l => l.Amount);
    }

    private static void QueryVouchers(ArqamDbContext db, DashData d)
    {
        var today = DateTime.Today;
        var vouchers = db.Vouchers.AsNoTracking().Where(v => v.VoucherType != "Opening" && v.VoucherDate <= today)
            .OrderByDescending(v => v.VoucherDate).ThenByDescending(v => v.VoucherNo).Take(30)
            .Select(v => new { v.Id, v.VoucherDate, v.VoucherNo, v.VoucherType }).ToList();
        var ids = vouchers.Select(v => (int?)v.Id).ToList();
        var lines = (from l in db.VoucherLines.AsNoTracking()
                     join a in db.Accounts on l.AccountId equals a.Id
                     join t in db.AccountTypes on a.AccountTypeId equals t.Id
                     where ids.Contains(l.VoucherId)
                     select new { l.VoucherId, Type = t.Name, l.Debit, l.Credit }).ToList().ToLookup(l => l.VoucherId);
        d.Vouchers = vouchers.Select(v => new VoucherRow
        {
            Id = v.Id, Date = v.VoucherDate, No = v.VoucherNo, Type = v.VoucherType, Lines = lines[v.Id].Count(),
            Income = lines[v.Id].Where(l => l.Type == "Income").Sum(l => l.Credit - l.Debit),
            Expenses = lines[v.Id].Where(l => l.Type == "Expenses").Sum(l => l.Debit - l.Credit),
        }).ToList();

        // Receipts still to post into the daily vouchers, once a posting start date is set.
        if (db.FinancialYears.AsNoTracking().Where(y => y.StartDate <= today && y.EndDate >= today).Select(y => y.FeePostingFrom).FirstOrDefault() is { } from)
            d.ToPost = db.FeeChallans.AsNoTracking().Count(c => c.Paid && c.ReceivedOn >= from && c.ReceivedOn <= today
                && (c.TuitionFee ?? 0) + (c.ExamsFee ?? 0) + (c.RegistrationFee ?? 0) + (c.AdmissionFee ?? 0) + (c.ProspectusFee ?? 0) + (c.Fine ?? 0) + (c.Other ?? 0) != 0
                && !db.PostedReceipts.Any(p => p.FeeReceiptId == c.Id));
    }

    private static string Suffix(int d) => d is 11 or 12 or 13 ? "th" : (d % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    // ----- Showing -----

    private void Show(DashData d)
    {
        var running = d.Month == new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _onRoll.SetValue($"{d.OnRoll:N0}", $"Girls {d.Girls:N0} · Boys {d.Boys:N0}" + (d.NewThisMonth > 0 ? $" · {d.NewThisMonth:N0} new" : ""));
        _newTile.SetValue($"{d.NewThisMonth:N0}", $"{d.LeftThisMonth:N0} left this month");
        if (_challans)
        {
            _receiptsToday.SetValue($"{d.TodayCount:N0}", d.TodayCount == 0 ? "No receipts yet today" : "Received today");
            _unpaid.SetValue($"{d.Unpaid:N0}", $"{d.PastDue:N0} past due" + (_money ? $" · Rs {d.PastDueAmount:N0}" : ""), d.PastDue > 0 ? Theme.Warning : null);
            _pastDue.SetValue($"{d.PastDue:N0}", $"{d.PastDueFamilies:N0} families", d.PastDue > 0 ? Theme.Warning : null);
            _dueSoon.SetValue($"{d.DueSoon:N0}", "Unpaid challans");
            BindReceipts(d.Receipts);
        }
        if (_money) ShowMoney(d, running);
        if (_vouchers)
        {
            var last = d.Vouchers.FirstOrDefault();
            _voucherTile.SetValue(last is null ? "None" : $"{last.Date:d MMM}", last is null ? "No vouchers yet" : $"No. {last.No} · {last.Lines:N0} lines");
            _voucherList.Show(d.Vouchers);
        }
        if (_attendance)
        {
            var taken = d.Registers.Count(r => r.Marked);
            _present.SetValue(d.Marks == 0 ? "—" : $"{100.0 * d.Here / d.Marks:N0}%", $"{taken} of {d.Registers.Count} registers marked", d.Marks == 0 ? null : Theme.Good);
            _absentTile.SetValue(d.Marks == 0 ? "—" : $"{d.Absent:N0}", d.Marks == 0 ? "Not marked yet" : $"{d.OnLeave:N0} on leave", d.Absent > 0 ? Theme.Warning : null);
            _registersInfo.Text = d.Registers.Count == 0 ? "No classes to mark." : $"{taken} of {d.Registers.Count} registers marked" +
                (d.Marks > 0 ? $"  ·  {100.0 * d.Here / d.Marks:N0}% present" : "") + (d.SchoolDay ? "" : "  ·  not a school day");
            _registersInfo.ForeColor = Theme.Text;
            BindRegisters(d.Registers);
        }
        _staffTile.SetValue(d.StaffMarked == 0 ? "Not taken" : $"{d.StaffHere:N0} of {d.StaffOn:N0}",
            d.StaffMarked == 0 ? $"{d.StaffOn:N0} on staff" : $"{d.StaffLate:N0} late · {d.StaffLeave:N0} on leave");
        if (_absent) _absentList.Show(d.AbsentStudents);
        if (_staffAway) _staffList.Show(d.StaffAway);
        if (_newStudents) _newList.Show(d.NewStudents);
        _todo.SetItems(Attention(d));
        PerformLayout();
    }

    private void ShowMoney(DashData d, bool running)
    {
        _today.SetValue($"Rs {d.TodayAmount:N0}", d.TodayCount == 0 ? "No receipts yet today" : $"{d.TodayCount:N0} receipts · cash Rs {d.TodayCash:N0}");
        _expenses.SetValue($"Rs {d.ExpensesToday:N0}",
            d.ExpensesToday == 0 && d.LastExpenseDay is { } last ? $"Last {last:d MMM}: Rs {d.LastExpenses:N0}" : $"This month Rs {d.ExpensesThisMonth:N0}");
        var total = d.Days.Sum();
        var change = d.Before > 0 ? (total - d.Before) * 100.0 / d.Before : (double?)null;
        _monthTile.Text = running ? "Received this month" : $"Received in {d.Month:MMMM}";
        _monthTile.SetValue($"Rs {total:N0}", $"{d.MonthCount:N0} receipts" + (change is double c ? $" · {(c >= 0 ? "▲" : "▼")} {Math.Abs(c):N0}% on {d.Month.AddMonths(-1):MMMM}" : ""));

        _chart.SetData(d.Month, d.Days, d.Expenses);
        var facts = new List<string> { $"Received Rs {total:N0} on {d.MonthCount:N0} receipts   ·   cash Rs {d.MonthCash:N0}   ·   bank and online Rs {total - d.MonthCash:N0}" };
        if (change is double ch) facts.Add($"{d.BeforeText}: Rs {d.Before:N0}  ({(ch >= 0 ? "up" : "down")} {Math.Abs(ch):N0}%)");
        facts.Add($"Expenses Rs {d.Expenses.Sum():N0}" + ((_school.SelectedItem as Inputs.Item<int?>)?.Value is null ? "" : " (all schools)")
            + (running && d.LastExpenseDay is { } day && day < DateTime.Today ? $"   ·   vouchers entered up to {day:d MMMM}" : ""));
        _facts.Text = string.Join("\n", facts);
        _facts.Height = 12 + facts.Count * (_facts.Font.Height + 2);
        _facts.ForeColor = Theme.Text;
    }

    private List<AttentionItem> Attention(DashData d)
    {
        var items = new List<AttentionItem>();
        Action? Open(string key) => _canOpen.Contains(key) ? () => Ctx.OpenScreen(key) : null;
        if (_attendance && d.SchoolDay && d.Registers.Count > 0)
        {
            var missing = d.Registers.Where(r => !r.Marked).ToList();
            items.Add(missing.Count > 0
                ? new(AttentionKind.Warning, $"{missing.Count} attendance register{(missing.Count == 1 ? "" : "s")} not marked",
                    string.Join(", ", missing.Take(3).Select(r => $"{r.Class} {r.Section}")) + (missing.Count > 3 ? $" and {missing.Count - 3} more" : ""), "Mark now", Open("attendance"))
                : new(AttentionKind.Done, "All attendance registers marked", $"{d.Registers.Count} registers", "View", Open("attendance")));
        }
        if (d.MissingPeriod is not null)
            items.Add(new(AttentionKind.Warning, $"{d.PeriodMonth:MMMM} periodic fee not generated", $"No challans for {d.MissingPeriod} yet", "Generate", Open("periodicfee")));
        if (d.ToPost > 0)
            items.Add(new(AttentionKind.Warning, $"{d.ToPost:N0} fee receipts not posted", "Not in the daily vouchers yet", "Post", Open("vouchers")));
        if (_vouchers && d.Vouchers.FirstOrDefault() is { } last && (DateTime.Today - last.Date).Days > 2)
            items.Add(new(AttentionKind.Info, $"Last daily voucher is for {last.Date:d MMMM}", $"{(DateTime.Today - last.Date).Days:N0} days ago", "Open", Open("vouchers")));
        if (d.PastDue > 0)
            items.Add(new(AttentionKind.Info, $"{d.PastDue:N0} challans past their due date", $"{d.PastDueFamilies:N0} families" + (_money ? $" · Rs {d.PastDueAmount:N0}" : ""), "Fee ledger", Open("ledger")));
        if (d.SalaryNote is not null)
            items.Add(new(AttentionKind.Info, d.SalaryNote, "Not final yet", "Open", Open("salary")));
        if (_staff && d.SchoolDay)
            items.Add(d.StaffMarked == 0
                ? new(AttentionKind.Warning, "Staff attendance not marked", $"{d.StaffOn:N0} on staff", "Mark now", Open("staffattendance"))
                : new(AttentionKind.Done, "Staff attendance marked", $"{d.StaffHere:N0} present · {d.StaffLate:N0} late · {d.StaffLeave:N0} on leave", "View", Open("staffattendance")));
        return items;
    }

    private static void AddAmount(AccessGrid grid, string property, string header, int width) =>
        grid.AddText(property, header, width, format: "N0").DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

    private static void BindVoucherColumns(AccessGrid g)
    {
        g.AddText(nameof(VoucherRow.Date), "Date", 100, format: "dd/MM/yyyy");
        g.AddText(nameof(VoucherRow.No), "No.", 65);
        g.AddText(nameof(VoucherRow.Type), "Type", 80, fill: true);
        g.AddText(nameof(VoucherRow.Lines), "Lines", 70);
        AddAmount(g, nameof(VoucherRow.Income), "Income", 100);
        AddAmount(g, nameof(VoucherRow.Expenses), "Expenses", 100);
    }

    private static void BindStudentColumns(AccessGrid g)
    {
        g.AddText(nameof(StudentRow.Date), "Admitted", 100, format: "dd/MM/yyyy");
        g.AddText(nameof(StudentRow.CC), "CC", 65);
        g.AddText(nameof(StudentRow.Student), "Student", 130, fill: true);
        g.AddText(nameof(StudentRow.Father), "Father", 130, fill: true);
        g.AddText(nameof(StudentRow.Class), "Class", 90);
        g.AddText(nameof(StudentRow.Section), "Section", 90);
    }

    private static void BindAbsentColumns(AccessGrid g)
    {
        g.AddText(nameof(AbsentRow.Class), "Class", 100);
        g.AddText(nameof(AbsentRow.Section), "Section", 100);
        g.AddText(nameof(AbsentRow.CC), "CC", 70);
        g.AddText(nameof(AbsentRow.Student), "Student", 150, fill: true);
        g.AddText(nameof(AbsentRow.Status), "Status", 90);
    }

    private static void BindStaffColumns(AccessGrid g)
    {
        g.AddText(nameof(StaffRow.Name), "Name", 150, fill: true);
        g.AddText(nameof(StaffRow.Designation), "Designation", 130);
        g.AddText(nameof(StaffRow.Status), "Status", 85);
    }

    private void BindReceipts(List<ReceiptRow> rows)
    {
        _receipts.ResetColumns();
        _receipts.AddText(nameof(ReceiptRow.Date), "Date", 85, format: "dd/MM/yyyy");
        _receipts.AddText(nameof(ReceiptRow.Receipt), "Receipt", 70);
        _receipts.AddText(nameof(ReceiptRow.CC), "CC", 60);
        _receipts.AddText(nameof(ReceiptRow.Student), "Student", 140, fill: true);
        _receipts.AddText(nameof(ReceiptRow.Class), "Class", 80);
        if (_money) _receipts.AddText(nameof(ReceiptRow.Amount), "Amount", 80, format: "N0").DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _receipts.AddText(nameof(ReceiptRow.Mode), "Mode", 60);
        _receipts.Bind(new FilterBindingList<ReceiptRow>(rows));
        _receipts.ClearSelection();
        FitHeight(_receipts, 8);
    }

    private void BindRegisters(List<RegisterRow> rows)
    {
        _registers.ResetColumns();
        _registers.AddText(nameof(RegisterRow.Class), "Class", 100, fill: true);
        _registers.AddText(nameof(RegisterRow.Section), "Section", 90);
        _registers.AddText(nameof(RegisterRow.Present), "Present", 65).DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _registers.AddText(nameof(RegisterRow.Absent), "Absent", 65).DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _registers.AddText(nameof(RegisterRow.Rate), "Present %", 110);
        _registers.AddText(nameof(RegisterRow.State), "Status", 85);
        _registers.Bind(new FilterBindingList<RegisterRow>(rows));
        _registers.ClearSelection();
        FitHeight(_registers, 8);
    }

    /// <summary>Tall enough for the rows (at most <paramref name="max"/>, then it scrolls), so the cards size to their grids.</summary>
    private static void FitHeight(DataGridView grid, int max)
    {
        var rows = Math.Clamp(grid.Rows.Count, 1, max);
        grid.ScrollBars = grid.Rows.Count > max ? ScrollBars.Both : ScrollBars.Horizontal;
        grid.Height = grid.ColumnHeadersHeight + rows * grid.RowTemplate.Height + SystemInformation.HorizontalScrollBarHeight + 4;
    }

    /// <summary>The Present % column: a bar the length of the share present, with the figure beside it.</summary>
    private void PaintRate(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Graphics is null || _registers.Columns[e.ColumnIndex].DataPropertyName != nameof(RegisterRow.Rate)) return;
        if (_registers.Rows[e.RowIndex].DataBoundItem is not RegisterRow { Rate: int value }) return;
        e.PaintBackground(e.ClipBounds, true);
        var font = e.CellStyle?.Font ?? _registers.Font;
        var labelWidth = TextRenderer.MeasureText("100%", font).Width;
        var track = new Rectangle(e.CellBounds.X + 6, e.CellBounds.Y + e.CellBounds.Height / 2 - 3, Math.Max(10, e.CellBounds.Width - labelWidth - 14), 6);
        using (var back = new SolidBrush(Theme.Mix(Theme.CardBorder, Theme.CardBack, 0.3))) e.Graphics.FillRectangle(back, track);
        using (var fill = new SolidBrush(Theme.Good)) e.Graphics.FillRectangle(fill, track with { Width = track.Width * value / 100 });
        TextRenderer.DrawText(e.Graphics, $"{value}%", font, new Rectangle(track.Right + 4, e.CellBounds.Y, labelWidth + 4, e.CellBounds.Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        e.Handled = true;
    }
}
