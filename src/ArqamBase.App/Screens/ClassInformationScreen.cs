using System.ComponentModel;
using ArqamBase.App.Controls;
using ArqamBase.App.Core;
using ArqamBase.App.Printing;
using ArqamBase.App.Shell;
using Krypton.Toolkit;

namespace ArqamBase.App.Screens;

/// <summary>
/// The classes with their strength, and the chosen class's students with fee, attendance and phone numbers (replaces
/// frmClassInformation). Fees show only to those who see the fee ledger. Double-click a student to open them.
/// </summary>
public sealed class ClassInformationScreen : ScreenBase
{
    private readonly ClassList _classes = new();
    private readonly KryptonLabel _title = new() { Dock = DockStyle.Top, LabelStyle = LabelStyle.TitlePanel, AutoSize = true, Text = "Class information" };
    private readonly KryptonTextBox _search = Bar.Search("Search name, father or CC");
    private readonly ComboBox _section = Bar.Combo(170);
    private readonly KryptonButton _clear = Bar.Button("Clear filters");
    private readonly StatCard _students = new("Students"), _boysGirls = new("Boys and girls"), _feeTotal = new("Monthly fee total"), _feeAverage = new("Average fee"), _unpaid = new("Unpaid");
    private readonly AccessGrid _grid = new() { AllowUserToAddRows = false, AllowUserToDeleteRows = false, ReadOnly = true };
    private readonly IReadOnlyList<ScreenCommandGroup> _commands;
    private readonly bool _fees, _ledger, _studentScreen;
    private FilterBindingList<ClassStudent>? _list;
    private int? _classId;
    private int _load;
    private bool _filling;

    public ClassInformationScreen(ScreenContext ctx) : base(ctx)
    {
        var open = ScreenCatalog.For(ctx.Session).Select(s => s.Key).ToHashSet();
        _fees = _ledger = open.Contains("ledger");
        _studentScreen = open.Contains("students");

        _grid.AddText(nameof(ClassStudent.Cc), "CC", 60);
        _grid.AddText(nameof(ClassStudent.Name), "Name", 170);
        _grid.AddText(nameof(ClassStudent.FatherName), "Father name", 160);
        _grid.AddText(nameof(ClassStudent.SectionName), "Section", 95);
        _grid.AddText(nameof(ClassStudent.Sex), "Boy/Girl", 80);
        if (_fees)
        {
            AlignRight(_grid.AddText(nameof(ClassStudent.Fee), "Monthly fee", 100, format: "N0"));
            AlignRight(_grid.AddText(nameof(ClassStudent.Balance), "Unpaid", 80, format: "N0"));
        }
        AlignRight(_grid.AddText(nameof(ClassStudent.Attendance), "Attend. %", 90));
        foreach (var (property, header) in new[] { (nameof(ClassStudent.Mobile), "Father mobile"), (nameof(ClassStudent.MotherMobile), "Mother mobile"), (nameof(ClassStudent.EmergencyNo), "Emergency no.") })
        {
            _grid.AddText(property, header, 125);
            _grid.FormatNumbers(property, NumberFormat.Phone);
        }
        _grid.AddText(nameof(ClassStudent.BirthDate), "Birth date", 95, format: "dd/MM/yyyy");
        _grid.AddText(nameof(ClassStudent.AdmissionDate), "Admitted", 95, format: "dd/MM/yyyy");
        _grid.AddText(nameof(ClassStudent.PromotedOn), "Promoted", 95);
        _grid.AddText(nameof(ClassStudent.Remarks), "Remarks", 220);
        _grid.FilterChanged += (_, _) => ShowTotals();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Open(_studentScreen ? "students" : "ledger"); };

        var stats = new EqualColumns();
        stats.Controls.AddRange(_fees ? [_students, _boysGirls, _feeTotal, _feeAverage, _unpaid] : [_students, _boysGirls]);
        var right = new KryptonPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0) };
        right.Controls.Add(_grid);
        right.Controls.Add(Bar.Panel(_search, _section, _clear));
        right.Controls.Add(stats);
        right.Controls.Add(_title);
        var left = new KryptonGroupBox { Dock = DockStyle.Left, Width = 250, Text = "Classes · strength" };
        left.Panel.Controls.Add(_classes);
        Controls.Add(right);
        Controls.Add(left);

        _classes.ClassPicked += c => { _classId = c.Id; _ = LoadAsync(keepSection: false); };
        _search.TextChanged += (_, _) => ApplySearch();
        _section.SelectedIndexChanged += (_, _) => { if (!_filling) ApplySearch(); };
        _clear.Click += (_, _) => ClearFilters();

        var student = new List<ScreenCommand>();
        if (_studentScreen) student.Add(new("Open student", Icons.Person, () => Open("students")));
        if (_ledger) student.Add(new("Fee ledger", Icons.Ledger, () => Open("ledger")));
        var groups = new List<ScreenCommandGroup>();
        if (student.Count > 0) groups.Add(new("Student", student.ToArray()));
        groups.Add(new("Class list", new ScreenCommand("Print preview", Icons.Print, Print), new ScreenCommand("Excel", Icons.Excel, Excel)));
        _commands = groups;
        HandleCreated += (_, _) => _ = LoadAsync(keepSection: false);
    }

    private static void AlignRight(DataGridViewColumn c) => c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

    public override IReadOnlyList<ScreenCommandGroup> Commands => _commands;
    public override string StatusText => _list is null ? "" : $"{_classes.Current?.Name}: {_list.Count:N0} of {_list.TotalCount:N0} students  ·  {_grid.RecordText()}";
    public override void Reload() => _ = LoadAsync(keepSection: true);
    public override void FocusSearch() => _search.Focus();
    public override void SortAscending() => _grid.SortSelectedColumn(ListSortDirection.Ascending);
    public override void SortDescending() => _grid.SortSelectedColumn(ListSortDirection.Descending);

    public override void ClearFilters()
    {
        _search.Text = "";
        if (_section.Items.Count > 0) _section.SelectedIndex = 0;
        _grid.ClearAllFilters();
    }

    private async Task LoadAsync(bool keepSection)
    {
        var load = ++_load;
        UseWaitCursor = true;
        try
        {
            var (classes, cls, rows) = await Task.Run(() =>
            {
                using var db = Ctx.Config.CreateContext(Ctx.Session);
                var all = ClassData.Classes(db, Ctx.Session);
                var chosen = all.FirstOrDefault(c => c.Id == _classId) ?? all.FirstOrDefault(c => c.Strength > 0);
                return (all, chosen, chosen is null ? [] : ClassData.Students(db, Ctx.Session, chosen, _fees));
            });
            if (IsDisposed || load != _load) return;
            _classId = cls?.Id;
            _classes.Set(classes, _classId);
            _title.Text = cls is null ? "No class is assigned to you yet. Ask an Admin to assign one in Setup lists." : $"{cls.Name} · {cls.Department}";
            _filling = true;
            var keep = keepSection ? (_section.SelectedItem as Inputs.Item<int?>)?.Value : null;
            var sections = new List<Inputs.Item<int?>> { new(null, "All sections") };
            sections.AddRange(rows.Where(r => r.SectionId is not null).GroupBy(r => (r.SectionId, r.SectionName)).OrderBy(g => g.Key.SectionName)
                .Select(g => new Inputs.Item<int?>(g.Key.SectionId, $"{g.Key.SectionName} ({g.Count()})")));
            _section.DisplayMember = nameof(Inputs.Item<int?>.Text);
            _section.DataSource = sections;
            _section.SelectedItem = sections.FirstOrDefault(s => s.Value == keep) ?? sections[0];
            _filling = false;
            _list = new FilterBindingList<ClassStudent>(rows);
            _grid.Bind(_list);
            ApplySearch();
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { Program.ShowError("Could not load the classes.", ex); }
        finally { _filling = false; if (load == _load) UseWaitCursor = false; }
    }

    private void ApplySearch()
    {
        if (_list is null) return;
        var section = (_section.SelectedItem as Inputs.Item<int?>)?.Value;
        var text = _search.Text.Trim();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _list.SetSearch(r => (section is null || r.SectionId == section) && (words.Length == 0 || r.Cc.ToString().StartsWith(text, StringComparison.Ordinal)
            || words.All(w => $"{r.Name} {r.FatherName}".Contains(w, StringComparison.CurrentCultureIgnoreCase))));
        ShowTotals();
    }

    /// <summary>The cards follow the students shown.</summary>
    private void ShowTotals()
    {
        var rows = _list?.ToList() ?? [];
        _students.SetValue($"{rows.Count:N0}");
        _boysGirls.SetValue($"{rows.Count(r => r.Sex == "Boy"):N0} · {rows.Count(r => r.Sex == "Girl"):N0}");
        var fees = rows.Where(r => r.Fee > 0).Select(r => r.Fee!.Value).ToList();
        _feeTotal.SetValue($"Rs {fees.Sum():N0}");
        _feeAverage.SetValue($"Rs {(fees.Count == 0 ? 0 : fees.Average()):N0}");
        var unpaid = rows.Sum(r => r.Balance ?? 0);
        _unpaid.SetValue($"Rs {unpaid:N0}", unpaid > 0 ? Theme.Warning : null);
        RaiseStatusChanged();
    }

    private void Open(string screen)
    {
        if (_grid.CurrentRow?.DataBoundItem is ClassStudent s && (screen == "students" ? _studentScreen : _ledger)) Ctx.OpenScreenAt(screen, s.Cc);
    }

    private string ListTitle()
    {
        var section = _section.SelectedIndex > 0 ? $" · {_list?.FirstOrDefault()?.SectionName}" : "";
        return $"Class list: {_classes.Current?.Name}{section}";
    }

    private void Print()
    {
        if (_grid.Rows.Count == 0) { Inform("There are no students to print."); return; }
        var title = ListTitle();
        PrintPreviewForm.Show(this, () => ListExport.From(_grid, title).ToPdf(), title, FileName(title));
    }

    private void Excel()
    {
        if (_grid.Rows.Count == 0) { Inform("There are no students to export."); return; }
        var title = ListTitle();
        using var dialog = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = FileName(title) + ".xlsx", AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { ListExport.From(_grid, title).SaveExcel(dialog.FileName); }
        catch (IOException ex) { Program.ShowError("Could not save the Excel file. Is it open in Excel?", ex); }
    }

    private static string FileName(string title) => string.Concat(title.Replace(':', ' ').Replace(" · ", " ").Split(Path.GetInvalidFileNameChars()));

    private void Inform(string message) => KryptonMessageBox.Show(this, message, "Class information", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
}
