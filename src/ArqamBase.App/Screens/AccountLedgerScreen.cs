using System.ComponentModel;
using ArqamBase.App.Controls;
using ArqamBase.App.Core;
using ArqamBase.App.Shell;
using ArqamBase.Data;
using Krypton.Toolkit;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Screens;

/// <summary>
/// The ledger of one account between two dates: the balance brought forward, every voucher line with a running balance, and
/// OK / Chk ticks for confirming bank entries, post-dated cheques and vendor accounts (saved as soon as they are ticked).
/// Double-clicking a line opens its voucher.
/// </summary>
public sealed class AccountLedgerScreen : ScreenBase
{
    private const string Title = "Account ledger";

    public sealed record AccountItem(int Id, string AccountNo, string Name, bool IsActive)
    {
        public override string ToString() => $"{AccountNo}  {Name}{(IsActive ? "" : " (inactive)")}";
    }

    /// <summary>One ledger line; the first row is the balance brought forward (no line behind it).</summary>
    public sealed class Row
    {
        public VoucherLine? Line { get; init; }
        public int? VoucherId { get; init; }
        public string VoucherType { get; init; } = "";
        public int VoucherNo { get; init; }
        public DateTime? Date { get; init; }
        public string? BillNo { get; init; }
        public string? Description { get; init; }
        public string? ChequeNo { get; init; }
        public DateTime? ChequeDate { get; init; }
        public decimal? Debit { get; init; }
        public decimal? Credit { get; init; }
        public decimal Net { get; set; }
        public string Balance => $"{Math.Abs(Net):#,##0.##} {Side(Net)}".Trim();
        public bool IsOk { get => Line?.IsOk ?? false; set { if (Line is not null) Line.IsOk = value; } }
        public bool IsCleared { get => Line?.IsCleared ?? false; set { if (Line is not null) Line.IsCleared = value; } }
        public bool IsBroughtForward => Line is null;
    }

    private readonly bool _canTick;
    private readonly ComboBox _account = new()
    {
        DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems,
        Width = 300, MaxDropDownItems = 25, Margin = new Padding(0, 5, 10, 3),
    };
    private readonly KryptonDateTimePicker _from = Picker(), _to = Picker();
    private readonly KryptonTextBox _search = new() { Width = 240, CueHint = { CueHintText = "Search VR#, description or cheque" }, Margin = new Padding(10, 3, 3, 3) };
    private readonly KryptonButton _clear = new() { Text = "Clear filters", AutoSize = true, Margin = new Padding(8, 2, 3, 3) };
    private readonly AccessGrid _grid = new()
    {
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
    };
    private readonly Label _totals = new() { AutoSize = true, BackColor = Color.Transparent, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 2) };
    private readonly IReadOnlyList<ScreenCommandGroup> _commands;

    private ArqamDbContext? _db;
    private List<AccountItem> _accounts = [];
    private List<FinancialYear> _years = [];
    private FilterBindingList<Row>? _list;
    private AccountItem? _shown;
    private decimal _opening, _closing;
    private bool _loading;
    private object? _pendingNavigation;

    private static KryptonDateTimePicker Picker() => new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", Width = 110, Margin = new Padding(0, 3, 10, 3) };

    public AccountLedgerScreen(ScreenContext ctx) : base(ctx)
    {
        _canTick = ctx.Session.CanChange("accledger", AppArea.Accounts);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, BackColor = Color.Transparent, WrapContents = false };
        bar.Controls.AddRange([Caption("Account"), _account, Caption("From"), _from, Caption("To"), _to, _search, _clear]);
        _account.SelectionChangeCommitted += (_, _) => ShowLedger();
        _account.Leave += (_, _) => { if (_account.SelectedItem is null && Match(_account.Text) is { } a) { _account.SelectedItem = a; ShowLedger(); } };
        _account.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (_account.SelectedItem is null && Match(_account.Text) is { } a) _account.SelectedItem = a;
            ShowLedger();
        };
        _from.ValueChanged += (_, _) => { if (!_loading) ShowLedger(); };
        _to.ValueChanged += (_, _) => { if (!_loading) ShowLedger(); };
        _search.TextChanged += (_, _) => ApplySearch();
        _clear.Click += (_, _) => ClearFilters();

        _grid.AddText(nameof(Row.Date), "Date", 85, readOnly: true, format: "dd/MM/yyyy");
        _grid.AddText(nameof(Row.BillNo), "VR#", 60, readOnly: true);
        _grid.AddText(nameof(Row.Description), "Description", 260, readOnly: true, fill: true);
        _grid.AddText(nameof(Row.ChequeNo), "Chq no.", 85, readOnly: true);
        _grid.AddText(nameof(Row.ChequeDate), "Chq date", 85, readOnly: true, format: "dd/MM/yyyy");
        _grid.AddText(nameof(Row.Debit), "Debit (Dr)", 100, readOnly: true, format: "#,##0.##").DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.AddText(nameof(Row.Credit), "Credit (Cr)", 100, readOnly: true, format: "#,##0.##").DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.AddText(nameof(Row.Balance), "Balance", 120, readOnly: true).DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.AddCheck(nameof(Row.IsOk), "OK", 45);
        _grid.AddCheck(nameof(Row.IsCleared), "Chk", 45);
        foreach (DataGridViewColumn c in _grid.Columns) c.DefaultCellStyle.ForeColor = Color.Empty; // read-only, but not greyed: it is the ledger itself
        _grid.CanEditCell = (row, _) => _canTick && row >= 0 && row < _grid.Rows.Count && _grid.Rows[row].DataBoundItem is Row { IsBroughtForward: false };
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.CurrentCell is DataGridViewCheckBoxCell) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += (_, e) => { if (!_loading && e.RowIndex >= 0) SaveTick(e.RowIndex); };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < _grid.Rows.Count && _grid.Rows[e.RowIndex].DataBoundItem is Row { IsBroughtForward: true } && e.CellStyle is not null)
            {
                e.CellStyle.BackColor = Theme.Mix(Theme.Primary, Theme.CardBack, 0.92);
                e.CellStyle.Font = Theme.Scaled(1f, FontStyle.Bold);
            }
        };
        _grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < _grid.Rows.Count && _grid.Rows[e.RowIndex].DataBoundItem is Row { Line: not null } r)
                e.ToolTipText = $"{r.VoucherType} voucher {r.VoucherNo} · double-click to open it";
        };
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count || _grid.Columns[e.ColumnIndex] is DataGridViewCheckBoxColumn) return;
            if (_grid.Rows[e.RowIndex].DataBoundItem is Row { VoucherId: int id }) Ctx.OpenScreenAt("vouchers", id);
        };
        _grid.FilterChanged += (_, _) => ShowTotals();

        Controls.Add(_grid);
        Controls.Add(_totals);
        Controls.Add(bar);
        Controls.Add(Heading(Title));

        _commands =
        [
            new("Ledger", new ScreenCommand("Show", Icons.Refresh, ShowLedger), new ScreenCommand("Print", Icons.Print, Print), new ScreenCommand("Excel", Icons.Excel, ExportExcel)),
        ];
        HandleCreated += (_, _) => Reload();
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 8, 4, 3) };

    public override IReadOnlyList<ScreenCommandGroup> Commands => _commands;
    public override string StatusText => _shown is null ? "Choose an account"
        : $"{_shown.AccountNo} {_shown.Name}  ·  {_from.Value:dd/MM/yyyy} to {_to.Value:dd/MM/yyyy}  ·  {(_list?.Count ?? 1) - 1:N0} of {(_list?.TotalCount ?? 1) - 1:N0} lines";

    // ----- Loading -----

    public override void Reload()
    {
        _loading = true;
        try
        {
            _db?.Dispose();
            _db = Ctx.Config.CreateContext(Ctx.Session);
            _years = _db.FinancialYears.AsNoTracking().OrderBy(y => y.StartDate).ToList();
            _accounts = _db.Accounts.AsNoTracking().OrderBy(a => a.IsActive ? 0 : 1).ThenBy(a => a.AccountNo)
                .Select(a => new AccountItem(a.Id, a.AccountNo, a.Name, a.IsActive)).ToList();
            var keep = (_account.SelectedItem as AccountItem)?.Id;
            _account.Items.Clear();
            _account.Items.AddRange(_accounts.ToArray<object>());
            if (keep is int k) _account.SelectedItem = _accounts.FirstOrDefault(a => a.Id == k);
            if (_list is null)
            {
                var year = _years.FirstOrDefault(y => y.StartDate <= DateTime.Today && DateTime.Today <= y.EndDate) ?? _years.LastOrDefault();
                _from.Value = year?.StartDate ?? new DateTime(DateTime.Today.Year, 1, 1);
                _to.Value = year is null || DateTime.Today <= year.EndDate ? DateTime.Today : year.EndDate;
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            Program.ShowError("Could not load the accounts. Has sql/accounts_install.sql been run on this database?", ex);
        }
        finally { _loading = false; }

        if (_pendingNavigation is { } target) { _pendingNavigation = null; Navigate(target); }
        else ShowLedger();
    }

    /// <summary>Opens the ledger of an account (its ID), e.g. from the chart of accounts.</summary>
    public override void Navigate(object target)
    {
        if (_db is null) { _pendingNavigation = target; return; }
        if (target is int id && _accounts.FirstOrDefault(a => a.Id == id) is { } account)
        {
            _account.SelectedItem = account;
            ShowLedger();
        }
    }

    /// <summary>The account typed as its number or the start of its name.</summary>
    private AccountItem? Match(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        return _accounts.FirstOrDefault(a => a.AccountNo == text || a.AccountNo.TrimStart('0') == text.TrimStart('0') && text.TrimStart('0').Length > 0)
               ?? _accounts.FirstOrDefault(a => a.ToString().StartsWith(text, StringComparison.CurrentCultureIgnoreCase))
               ?? _accounts.FirstOrDefault(a => a.Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase));
    }

    private void ShowLedger()
    {
        if (_loading || _db is null) return;
        var account = _account.SelectedItem as AccountItem;
        _shown = account;
        if (account is null)
        {
            Bind([]);
            return;
        }
        var (start, end) = (_from.Value.Date, _to.Value.Date);
        if (end < start) (start, end) = (end, start);
        try
        {
            _db.ChangeTracker.Clear();
            // Brought forward: everything before the From date, and opening vouchers up to and including it.
            _opening = (from v in _db.Vouchers
                        join l in _db.VoucherLines on v.Id equals l.VoucherId
                        where l.AccountId == account.Id && (v.VoucherDate < start || v.VoucherType == "Opening" && v.VoucherDate <= start)
                        select (decimal?)(l.Debit - l.Credit)).Sum() ?? 0;
            var lines = (from v in _db.Vouchers
                         join l in _db.VoucherLines on v.Id equals l.VoucherId
                         where l.AccountId == account.Id && v.VoucherDate >= start && v.VoucherDate <= end
                               && !(v.VoucherType == "Opening" && v.VoucherDate <= start)
                         orderby v.VoucherDate, v.VoucherType == "Opening" ? 0 : 1, v.VoucherNo, l.LineNumber
                         select new { v.Id, v.VoucherType, v.VoucherNo, v.VoucherDate, Line = l }).ToList();

            var rows = new List<Row>(lines.Count + 1)
            {
                new() { Date = start, Description = "Balance brought forward", Net = _opening },
            };
            var net = _opening;
            foreach (var x in lines)
            {
                net += x.Line.Debit - x.Line.Credit;
                rows.Add(new Row
                {
                    Line = x.Line, VoucherId = x.Id, VoucherType = x.VoucherType, VoucherNo = x.VoucherNo, Date = x.VoucherDate,
                    BillNo = x.Line.BillNo, Description = x.Line.Description, ChequeNo = x.Line.ChequeNo, ChequeDate = x.Line.ChequeDate,
                    Debit = x.Line.Debit == 0 ? null : x.Line.Debit, Credit = x.Line.Credit == 0 ? null : x.Line.Credit, Net = net,
                });
            }
            _closing = net;
            Bind(rows);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            Program.ShowError("Could not load the ledger.", ex);
        }
    }

    private void Bind(List<Row> rows)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            _list = new FilterBindingList<Row>(rows);
            _grid.Bind(_list);
            ApplySearch();
        }
        finally { _loading = wasLoading; }
        if (rows.Count == 0) { _opening = _closing = 0; }
        ShowTotals();
    }

    private void ApplySearch()
    {
        if (_list is null) return;
        var term = _search.Text.Trim();
        _list.SetSearch(term.Length == 0 ? null : r => r.IsBroughtForward
            || r.BillNo?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true
            || r.Description?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true
            || r.ChequeNo?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true);
        ShowTotals();
    }

    private void ShowTotals()
    {
        if (_list is null || _shown is null) { _totals.Text = ""; RaiseStatusChanged(); return; }
        var all = _list.AllItems.Where(r => !r.IsBroughtForward).ToList();
        var text = $"Brought forward {Amount(_opening)}     Debits {all.Sum(r => r.Debit ?? 0):#,##0.##}     Credits {all.Sum(r => r.Credit ?? 0):#,##0.##}     " +
                   $"Closing balance {Amount(_closing)}     ·     {all.Count(r => r.IsOk):N0} OK, {all.Count(r => r.IsCleared):N0} Chk of {all.Count:N0} lines";
        var shown = _list.Where(r => !r.IsBroughtForward).ToList();
        if (shown.Count != all.Count)
            text += $"\nShown: {shown.Count:N0} lines · debits {shown.Sum(r => r.Debit ?? 0):#,##0.##} · credits {shown.Sum(r => r.Credit ?? 0):#,##0.##}";
        _totals.Text = text;
        RaiseStatusChanged();
    }

    private static string Side(decimal net) => net > 0 ? "Dr" : net < 0 ? "Cr" : "";
    private static string Amount(decimal net) => $"{Math.Abs(net):#,##0.##} {Side(net)}".Trim();

    // ----- Ticks -----

    /// <summary>OK or Chk was ticked: saved straight away, with who changed it.</summary>
    private void SaveTick(int rowIndex)
    {
        if (_db is null || _grid.Rows[rowIndex].DataBoundItem is not Row { Line: { } line }) return;
        try
        {
            var entry = _db.Entry(line);
            if (entry.State == EntityState.Detached) { _db.Attach(line); entry = _db.Entry(line); }
            entry.Property(l => l.IsOk).IsModified = true;
            entry.Property(l => l.IsCleared).IsModified = true;
            (line.ChangedBy, line.ChangedOn) = (Ctx.Session.UserName, DateTime.Now);
            entry.Property(l => l.ChangedBy).IsModified = true;
            entry.Property(l => l.ChangedOn).IsModified = true;
            _db.SaveChanges();
        }
        catch (DbUpdateException ex)
        {
            Program.ShowError("Could not save the tick. The ledger will be loaded again.", ex);
            ShowLedger();
            return;
        }
        ShowTotals();
    }

    // ----- Output -----

    private void Print()
    {
        if (_shown is not { } account || _list is null) return;
        var lines = _list.Select(r => new Printing.LedgerPrintLine(r.Date, r.BillNo, r.Description, r.ChequeNo, r.ChequeDate, r.Debit ?? 0, r.Credit ?? 0,
            r.Net, r.IsOk, r.IsCleared, r.IsBroughtForward)).ToList();
        var (from, to, opening, closing) = (_from.Value.Date, _to.Value.Date, _opening, _closing);
        var school = SchoolDetails();
        var name = $"Ledger {account.AccountNo} {from:yyyy-MM-dd} to {to:yyyy-MM-dd}";
        PrintPreviewForm.Show(this, () => Printing.LedgerPrints.Create(account.AccountNo, account.Name, from, to, opening, closing, lines,
            Printing.PrintKit.DefaultSchoolName, school), name, name);
    }

    private void ExportExcel()
    {
        if (_shown is not { } account) return;
        var title = $"Ledger {account.AccountNo} {account.Name}";
        using var dialog = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = $"{title} {_to.Value:yyyy-MM-dd}.xlsx".Replace('/', '-'), AddExtension = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { Printing.ListExport.From(_grid, title).SaveExcel(dialog.FileName); }
        catch (IOException ex) { Program.ShowError("Could not save the Excel file. Is it open in Excel?", ex); }
    }

    public override void SortAscending() => _grid.SortSelectedColumn(ListSortDirection.Ascending);
    public override void SortDescending() => _grid.SortSelectedColumn(ListSortDirection.Descending);
    public override void FocusSearch() => _search.Focus();

    public override void ClearFilters()
    {
        _search.Text = "";
        _grid.ClearAllFilters();
        ApplySearch();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _db?.Dispose();
        base.Dispose(disposing);
    }
}
