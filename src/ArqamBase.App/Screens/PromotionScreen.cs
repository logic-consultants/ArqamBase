using System.ComponentModel;
using ArqamBase.App.Controls;
using ArqamBase.App.Core;
using ArqamBase.App.Shell;
using Krypton.Toolkit;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Screens;

/// <summary>
/// Promotes the ticked students of a class to the next one, or marks them as passed out (replaces frmClassPromote).
/// The monthly fee can be kept, raised or set at the same time, and the last promotion can be undone.
/// </summary>
public sealed class PromotionScreen : ScreenBase
{
    private const int PassedOutId = -1;

    private readonly ClassList _classes = new();
    private readonly ComboBox _fromSection = Drop(), _toClass = Drop(), _toSection = Drop(), _fee = Drop(), _who = Bar.Combo(130);
    private readonly KryptonTextBox _from = new() { ReadOnly = true };
    private readonly KryptonDateTimePicker _date = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy" };
    private readonly KryptonNumericUpDown _amount = new() { Maximum = 100000, Minimum = -100000, Increment = 50, ThousandsSeparator = true, Enabled = false };
    private readonly KryptonTextBox _search = Bar.Search("Search name, father or CC");
    private readonly KryptonButton _tickAll = Bar.Button("Tick all shown"), _tickNone = Bar.Button("Untick all"), _clear = Bar.Button("Clear filters");
    private readonly KryptonButton _promote = new() { Dock = DockStyle.Right, Enabled = false }, _undo = new() { Dock = DockStyle.Right, Text = "Undo last…" };
    private readonly KryptonLabel _info = new() { Dock = DockStyle.Fill, AutoSize = false, StateCommon = { ShortText = { Color1 = Theme.Muted } } };
    private readonly AccessGrid _grid = new() { AllowUserToAddRows = false, AllowUserToDeleteRows = false };
    private readonly IReadOnlyList<ScreenCommandGroup> _commands;
    private readonly bool _canPromote, _canChangeFee, _seesFees;
    private List<ClassInfo> _all = [];
    private List<(int Id, string Name)> _sections = [];
    private FilterBindingList<ClassStudent>? _list;
    private int? _classId;
    private int _load;
    private bool _filling;

    public PromotionScreen(ScreenContext ctx) : base(ctx)
    {
        _canPromote = ctx.Session.CanChange("promotion", AppArea.Students);
        _canChangeFee = _canPromote && ctx.Session.CanChange("feedef", AppArea.Fees);
        _seesFees = ScreenCatalog.For(ctx.Session).Any(s => s.Key == "ledger");

        _filling = true;
        _date.Value = DateTime.Today;
        _fee.Items.AddRange(["Keep current fee", "Add to each student's fee", "Set one fee for all"]);
        _fee.SelectedIndex = 0;
        _fee.Enabled = _canChangeFee;
        _who.Items.AddRange(["Boys and girls", "Boys", "Girls"]);
        _who.SelectedIndex = 0;
        _filling = false;

        var fields = new FieldPanel(4);
        fields.Add("From class (pick it on the left)", _from);
        fields.Add("From section", _fromSection);
        fields.Add("To class", _toClass);
        fields.Add("To section", _toSection);
        fields.Add("Promotion date", _date);
        fields.Add("Monthly fee", _fee);
        fields.Add("Amount (Rs)", _amount);
        var card = new Card();
        card.AddTop(fields);

        _grid.ReadOnly = !_canPromote;
        _grid.AddCheck(nameof(ClassStudent.Promote), "Promote", 85);
        _grid.AddText(nameof(ClassStudent.Cc), "CC", 60, readOnly: true);
        _grid.AddText(nameof(ClassStudent.Name), "Name", 170, readOnly: true);
        _grid.AddText(nameof(ClassStudent.FatherName), "Father name", 150, readOnly: true);
        _grid.AddText(nameof(ClassStudent.SectionName), "Section", 95, readOnly: true);
        _grid.AddText(nameof(ClassStudent.Sex), "Boy/Girl", 80, readOnly: true);
        if (_seesFees)
        {
            AlignRight(_grid.AddText(nameof(ClassStudent.Fee), "Monthly fee", 100, readOnly: true, format: "N0"));
            AlignRight(_grid.AddText(nameof(ClassStudent.Balance), "Unpaid", 80, readOnly: true, format: "N0"));
        }
        AlignRight(_grid.AddText(nameof(ClassStudent.Attendance), "Attend. %", 90, readOnly: true));
        _grid.AddText(nameof(ClassStudent.MovesTo), "Moves to", 170, readOnly: true);
        _grid.AddText(nameof(ClassStudent.Note), "Note", 190, readOnly: true);
        _grid.AddText(nameof(ClassStudent.Remarks), "Remarks", 200, readOnly: true);
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += (_, e) => { if (e.RowIndex >= 0) ShowPlan(); };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].DataPropertyName == nameof(ClassStudent.MovesTo) && _grid.Rows[e.RowIndex].DataBoundItem is ClassStudent s)
                e.CellStyle!.ForeColor = s.Promote ? Theme.Good : Theme.Warning;
        };
        _grid.FilterChanged += (_, _) => ShowPlan();

        foreach (var b in new[] { _tickAll, _tickNone }) b.Enabled = _canPromote;
        _undo.Enabled = _canPromote;
        _promote.Size = Bar.SizeFor("Mark 000 students as passed out");
        _undo.Size = Bar.SizeFor(_undo.Text);
        Theme.MainButton(_promote);
        var foot = new Panel { Dock = DockStyle.Bottom, Height = Theme.RowHeight + 18, Padding = new Padding(0, 8, 0, 2), BackColor = Color.Transparent };
        foot.Controls.Add(_info);
        foot.Controls.Add(_undo);
        foot.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Bar.Gap, BackColor = Color.Transparent });
        foot.Controls.Add(_promote);

        var right = new KryptonPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0) };
        right.Controls.Add(_grid);
        right.Controls.Add(foot);
        right.Controls.Add(Bar.Panel(_search, _who, _tickAll, _tickNone, _clear));
        right.Controls.Add(card);
        var left = new KryptonGroupBox { Dock = DockStyle.Left, Width = 250, Text = "Classes · strength" };
        left.Panel.Controls.Add(_classes);
        Controls.Add(right);
        Controls.Add(left);

        _classes.ClassPicked += c => { _classId = c.Id; _ = LoadAsync(newClass: true); };
        _fromSection.SelectedIndexChanged += (_, _) => { if (!_filling) ApplySearch(); };
        _who.SelectedIndexChanged += (_, _) => { if (!_filling) ApplySearch(); };
        _search.TextChanged += (_, _) => ApplySearch();
        _toClass.SelectedIndexChanged += (_, _) => { if (!_filling) ShowPlan(); };
        _toSection.SelectedIndexChanged += (_, _) => { if (!_filling) ShowPlan(); };
        _fee.SelectedIndexChanged += (_, _) => { if (!_filling) ShowPlan(); };
        _tickAll.Click += (_, _) => Tick(true);
        _tickNone.Click += (_, _) => Tick(false);
        _clear.Click += (_, _) => ClearFilters();
        _promote.Click += (_, _) => Promote();
        _undo.Click += (_, _) => UndoLast();

        _commands = _canPromote
            ? [new("Promotion", new ScreenCommand("Promote ticked", Icons.Up, Promote), new ScreenCommand("Undo last", Icons.Undo, UndoLast)),
               new("Class", new ScreenCommand("Class information", Icons.School, () => Ctx.OpenScreen("classes")))]
            : [new("Class", new ScreenCommand("Class information", Icons.School, () => Ctx.OpenScreen("classes")))];
        HandleCreated += (_, _) => _ = LoadAsync(newClass: true);
    }

    private static ComboBox Drop() => new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private static void AlignRight(DataGridViewColumn c) => c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
    private static int? Selected(ComboBox combo) => (combo.SelectedItem as Inputs.Item<int?>)?.Value;

    public override IReadOnlyList<ScreenCommandGroup> Commands => _commands;
    public override string StatusText => _list is null ? "" : $"{_classes.Current?.Name}: {Chosen().Count:N0} of {_list.Count:N0} students shown are ticked  ·  {_grid.RecordText()}";
    public override void Reload() => _ = LoadAsync(newClass: false);
    public override void FocusSearch() => _search.Focus();
    public override void SortAscending() => _grid.SortSelectedColumn(ListSortDirection.Ascending);
    public override void SortDescending() => _grid.SortSelectedColumn(ListSortDirection.Descending);

    public override void ClearFilters()
    {
        _search.Text = "";
        _who.SelectedIndex = 0;
        if (_fromSection.Items.Count > 0) _fromSection.SelectedIndex = 0;
        _grid.ClearAllFilters();
    }

    /// <summary>The students to promote: ticked, and shown. One hidden by a filter is never promoted.</summary>
    private List<ClassStudent> Chosen() => _list?.Where(s => s.Promote).ToList() ?? [];

    private async Task LoadAsync(bool newClass)
    {
        var load = ++_load;
        UseWaitCursor = true;
        _promote.Enabled = false;
        try
        {
            var date = _date.Value.Date;
            var (classes, sections, cls, rows) = await Task.Run(() =>
            {
                using var db = Ctx.Config.CreateContext(Ctx.Session);
                var all = ClassData.Classes(db, Ctx.Session);
                var chosen = all.FirstOrDefault(c => c.Id == _classId) ?? all.FirstOrDefault(c => c.Strength > 0);
                var names = db.Sections.AsNoTracking().OrderBy(s => s.Name).AsEnumerable().Select(s => (s.Id, s.Name?.Trim() ?? "")).ToList();
                var students = chosen is null ? [] : ClassData.Students(db, Ctx.Session, chosen, _seesFees);
                if (chosen is not null) MarkMovedHere(db, chosen.Id, date, students);
                return (all, names, chosen, students);
            });
            if (IsDisposed || load != _load) return;
            _filling = true;
            (_all, _sections, _classId) = (classes, sections, cls?.Id);
            _classes.Set(classes, _classId);
            _from.Text = cls?.Name ?? "";
            var (keepSection, keepTo, keepToSection) = newClass ? (null, cls is null ? null : ClassData.Next(cls, classes)?.Id, null) : (Selected(_fromSection), Selected(_toClass), Selected(_toSection));
            Fill(_fromSection, new(null, "All sections"), rows.Where(r => r.SectionId is not null).GroupBy(r => (r.SectionId, r.SectionName)).OrderBy(g => g.Key.SectionName)
                .Select(g => new Inputs.Item<int?>(g.Key.SectionId, $"{g.Key.SectionName} ({g.Count()})")), keepSection);
            Fill(_toClass, new(null, "Choose the class"), classes.Where(c => c.Id != _classId).OrderBy(c => c.SortName).ThenBy(c => c.Name).Select(c => new Inputs.Item<int?>(c.Id, c.Name))
                .Append(new Inputs.Item<int?>(PassedOutId, "Passed out (leaves the school)")), keepTo);
            Fill(_toSection, new(null, "Same section"), sections.Select(s => new Inputs.Item<int?>(s.Id, s.Item2)), keepToSection);
            _filling = false;
            _list = new FilterBindingList<ClassStudent>(rows);
            _grid.Bind(_list);
            ApplySearch();
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            Program.ShowError("Could not load the class. Has sql/manager_promotion_install.sql been run on this database?", ex);
        }
        finally { _filling = false; if (load == _load) UseWaitCursor = false; }
    }

    /// <summary>Everyone starts ticked, but for students moved into this class within the last six months: promoting them again is usually a mistake.</summary>
    private static void MarkMovedHere(ArqamBase.Data.ArqamDbContext db, int classId, DateTime date, List<ClassStudent> students)
    {
        var since = date.AddMonths(-6);
        var moved = db.ClassPromotions.AsNoTracking().Where(p => p.ToClassId == classId && p.UndoneOn == null && p.PromotionDate >= since)
            .Select(p => new { p.StudentId, p.PromotionDate }).ToList().GroupBy(p => p.StudentId).ToDictionary(g => g.Key, g => g.Max(p => p.PromotionDate));
        foreach (var s in students)
        {
            s.Promote = !moved.TryGetValue(s.Cc, out var on);
            if (!s.Promote) s.Note = $"Moved here on {on:dd/MM/yyyy}";
        }
    }

    private static void Fill(ComboBox combo, Inputs.Item<int?> first, IEnumerable<Inputs.Item<int?>> items, int? select)
    {
        var list = items.Prepend(first).ToList();
        combo.DisplayMember = nameof(Inputs.Item<int?>.Text);
        combo.DataSource = list;
        combo.SelectedItem = list.FirstOrDefault(i => i.Value == select) ?? list[0];
    }

    private void ApplySearch()
    {
        if (_list is null) return;
        var section = Selected(_fromSection);
        var sex = _who.SelectedIndex switch { 1 => "Boy", 2 => "Girl", _ => null };
        var text = _search.Text.Trim();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _list.SetSearch(r => (section is null || r.SectionId == section) && (sex is null || r.Sex == sex)
            && (words.Length == 0 || r.Cc.ToString().StartsWith(text, StringComparison.Ordinal)
                || words.All(w => $"{r.Name} {r.FatherName}".Contains(w, StringComparison.CurrentCultureIgnoreCase))));
        ShowPlan();
    }

    private void Tick(bool on)
    {
        if (_list is null) return;
        _grid.EndEdit();
        foreach (var s in on ? _list.ToList() : _list.AllItems) s.Promote = on;
        ShowPlan();
    }

    /// <summary>Shows where each student goes, and what the button will do.</summary>
    private void ShowPlan()
    {
        if (_list is null) return;
        var to = Selected(_toClass);
        var section = Selected(_toSection);
        _toSection.Enabled = to is not PassedOutId;
        _fee.Enabled = _canChangeFee && to is not PassedOutId;
        _amount.Enabled = _fee.Enabled && _fee.SelectedIndex > 0;
        var toName = _all.FirstOrDefault(c => c.Id == to)?.Name;
        var sectionName = _sections.FirstOrDefault(s => s.Id == section).Name;
        foreach (var s in _list.AllItems)
            s.MovesTo = !s.Promote ? $"Stays in {_from.Text}" : to is PassedOutId ? Promotions.PassedOut : toName is null ? "" : $"{toName} · {sectionName ?? s.SectionName}";
        _grid.Invalidate();
        var count = Chosen().Count;
        var students = count == 1 ? "1 student" : $"{count:N0} students";
        _promote.Text = to is PassedOutId ? $"Mark {students} as passed out" : $"Promote {students}";
        _promote.Enabled = _canPromote && count > 0 && to is not null;
        _info.Text = !_canPromote ? "You can view this screen, but not promote students."
            : to is null ? "Choose the class to promote to."
            : $"{count:N0} of {_list.Count:N0} shown are ticked. Start from the highest class and work down.";
        RaiseStatusChanged();
    }

    private void Promote()
    {
        _grid.EndEdit();
        if (!_canPromote || _classId is not int from) return;
        var chosen = Chosen();
        if (Selected(_toClass) is not int to) { Inform("Choose the class to promote to."); return; }
        if (chosen.Count == 0) { Inform("Tick the students to promote."); return; }
        var fee = _amount.Enabled ? (FeeChange)_fee.SelectedIndex : FeeChange.Keep;
        var amount = (int)_amount.Value;
        if (fee == FeeChange.Add && amount == 0) { Inform("Type the amount to add to each student's monthly fee, or choose Keep current fee."); _amount.Focus(); return; }
        if (fee == FeeChange.Set && amount <= 0) { Inform("Type the new monthly fee, or choose Keep current fee."); _amount.Focus(); return; }
        var passedOut = to == PassedOutId;
        var plan = new PromotionPlan(from, passedOut ? null : to, passedOut ? Promotions.PassedOut : _toClass.Text, Selected(_toSection), _date.Value.Date, fee, amount);
        var question = passedOut
            ? $"Mark {chosen.Count:N0} students of {_from.Text} as passed out on {plan.Date:dd/MM/yyyy}?\n\nThey come off the roll now, with \"Passed out\" as the reason."
            : $"Promote {chosen.Count:N0} students from {_from.Text} to {_toClass.Text} ({_toSection.Text.ToLowerInvariant()})?\n\nPromotion date: {plan.Date:dd/MM/yyyy}. They change class now.\n"
              + fee switch { FeeChange.Add => $"Monthly fee: Rs {amount:N0} added to each.", FeeChange.Set => $"Monthly fee: Rs {amount:N0} for everyone.", _ => "Monthly fee: not changed." };
        if (KryptonMessageBox.Show(this, question, "Promotion", KryptonMessageBoxButtons.YesNo, KryptonMessageBoxIcon.Question) != DialogResult.Yes) return;
        Run(db => Promotions.Promote(db, Ctx.Session.UserName, chosen.Select(s => s.Cc).ToList(), plan), r =>
            (passedOut ? $"{r.Promoted:N0} students were marked as passed out." : $"{r.Promoted:N0} students were promoted to {plan.ToName}.")
            + (r.Skipped > 0 ? $"\n{r.Skipped:N0} were skipped: they are no longer in {_from.Text}." : "")
            + (r.NoFee > 0 ? $"\n{r.NoFee:N0} have no fee definition, so no fee was added. Type their fee in Fee definition." : ""));
    }

    private void UndoLast()
    {
        if (!_canPromote) return;
        List<ArqamBase.Data.ClassPromotion> last;
        try
        {
            using var db = Ctx.Config.CreateContext(Ctx.Session);
            last = Promotions.Last(db);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) { Program.ShowError("Could not read the last promotion.", ex); return; }
        if (last.Count == 0) { Inform("There is no promotion to undo."); return; }
        var p = last[0];
        string Name(int? id) => id is null ? Promotions.PassedOut : _all.FirstOrDefault(c => c.Id == id)?.Name ?? $"class {id}";
        if (last.Any(x => x.NewFee is not null) && !_canChangeFee) { Inform("The last promotion also changed fees, which you may not change. Ask an Admin or a Manager to undo it."); return; }
        if (KryptonMessageBox.Show(this, $"Undo the last promotion?\n\n{last.Count:N0} students, {Name(p.FromClassId)} → {Name(p.ToClassId)}, by {p.PromotedBy} on {p.PromotedOn:dd/MM/yyyy HH:mm}."
                + "\nTheir class, section and monthly fee go back to what they were.", "Promotion", KryptonMessageBoxButtons.YesNo, KryptonMessageBoxIcon.Question) != DialogResult.Yes) return;
        Run(db => Promotions.Undo(db, Ctx.Session.UserName, p.BatchId), r => $"{r.Promoted:N0} students were put back."
            + (r.Skipped > 0 ? $"\n{r.Skipped:N0} were changed since the promotion, so they were left as they are." : "")
            + (r.NoFee > 0 ? $"\nThe fee of {r.NoFee:N0} was changed since, so it was kept." : ""));
    }

    private void Run(Func<ArqamBase.Data.ArqamDbContext, Promotions.Result> work, Func<Promotions.Result, string> done)
    {
        try
        {
            using var db = Ctx.Config.CreateContext(Ctx.Session);
            Inform(done(work(db)));
        }
        catch (DbUpdateConcurrencyException) { Inform("Someone else changed one of these students at the same time. Nothing was saved; try again."); }
        catch (Exception ex) when (ex is DbUpdateException or Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { Program.ShowError("Nothing was saved.", ex); }
        _ = LoadAsync(newClass: false);
    }

    private void Inform(string message) => KryptonMessageBox.Show(this, message, "Promotion", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
}
