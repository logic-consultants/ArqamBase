using System.ComponentModel;
using ArqamBase.App.Controls;
using ArqamBase.App.Core;
using ArqamBase.App.Shell;
using ArqamBase.Data;
using Krypton.Toolkit;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Screens;

/// <summary>
/// Admin only: which screens each role sees (View) and may change (Change). Rows start from the role's built-in rights,
/// so nothing changes until an Admin saves. The Admin role always has every right; Admin-only screens stay Admin-only.
/// A user gets the new rights the next time they sign in.
/// </summary>
public sealed class PermissionsScreen : ScreenBase
{
    /// <summary>One screen for the chosen role.</summary>
    public sealed class Row
    {
        public required string Key { get; init; }
        public required string Area { get; init; }
        public required string Screen { get; init; }
        public required bool ChangeAllowed { get; init; }
        public required (bool View, bool Change) BuiltIn { get; init; }
        public required string NoChangeReason { get; init; }
        public bool View { get; set; }
        public bool Change { get; set; }
        public string Note => !ChangeAllowed ? NoChangeReason
            : (View, Change) == BuiltIn ? "" : "Changed from the built-in rights";
    }

    private static readonly AppRole[] Roles = Enum.GetValues<AppRole>().Where(r => r != AppRole.Admin).ToArray();

    private readonly KryptonListBox _roles = new() { Dock = DockStyle.Left, Width = 200 };
    private readonly KryptonLabel _title = new() { Dock = DockStyle.Top, LabelStyle = LabelStyle.TitlePanel, AutoSize = true };
    private readonly KryptonLabel _hint = new()
    {
        Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 8),
        Text = "Tick what this role may see and change, then press Save. Users get the new rights the next time they sign in.\n"
             + "Admins always have every right. Admin-only screens (salaries, advances, messages, Permissions) are not listed.",
        StateCommon = { ShortText = { Color1 = Theme.Muted } }
    };
    private readonly KryptonTextBox _search = new() { Width = 260, CueHint = { CueHintText = "Search area or screen" } };
    private readonly KryptonButton _save = new() { Text = "Save", Width = 90 };
    private readonly KryptonButton _undo = new() { Text = "Undo changes", Width = 110 };
    private readonly KryptonButton _reset = new() { Text = "Reset to built-in", AutoSize = true };
    private readonly KryptonButton _clear = new() { Text = "Clear filters", AutoSize = true };
    private readonly AccessGrid _grid = new()
    {
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.CellSelect,
    };

    private AppRole? _role;
    private List<Row> _rows = [];
    private FilterBindingList<Row>? _list;
    private Dictionary<string, (bool View, bool Change)> _saved = [];

    public PermissionsScreen(ScreenContext ctx) : base(ctx)
    {
        foreach (var r in Roles) _roles.Items.Add(UserSession.RoleLabel(r));
        _roles.SelectedIndexChanged += (_, _) => SwitchTo(Roles[_roles.SelectedIndex]);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, BackColor = Color.Transparent, WrapContents = false };
        bar.Controls.AddRange([_search, _clear, _save, _undo, _reset]);
        _search.TextChanged += (_, _) => ApplySearch();
        _clear.Click += (_, _) => ClearFilters();
        _save.Click += (_, _) => SaveChanges();
        _undo.Click += (_, _) => Reload();
        _reset.Click += (_, _) => ResetToBuiltIn();

        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += (_, e) => TickChanged(e.RowIndex, e.ColumnIndex);
        _grid.CellFormatting += FormatCell;
        _grid.FilterChanged += (_, _) => RaiseStatusChanged();

        var right = new KryptonPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0) };
        right.Controls.Add(_grid);
        right.Controls.Add(bar);
        right.Controls.Add(_hint);
        right.Controls.Add(_title);
        Controls.Add(right);
        Controls.Add(_roles);

        HandleCreated += (_, _) => _roles.SelectedIndex = 0;
    }

    public override bool SupportsRecords => true;
    public override bool HasChanges => _rows.Any(r => !_saved.TryGetValue(r.Key, out var s) || s != (r.View, r.Change));
    public override string StatusText => _role is not { } role ? ""
        : $"{UserSession.RoleLabel(role)}: {_rows.Count(r => r.View)} of {_rows.Count} screens seen, may change {_rows.Count(r => r.Change)}"
          + $"  ·  {_grid.RecordText()}{(HasChanges ? "  ·  unsaved changes" : "")}";

    private void SwitchTo(AppRole role)
    {
        if (role == _role) return;
        if (_role is { } was && !ConfirmLeave())
        {
            _roles.SelectedIndex = Array.IndexOf(Roles, was);
            return;
        }
        _role = role;
        _title.Text = $"Permissions · {UserSession.RoleLabel(role)}";
        Reload();
    }

    public override void Reload()
    {
        if (_role is not { } role) return;
        Dictionary<string, (bool View, bool Change)> stored;
        try
        {
            using var db = Ctx.Config.CreateContext(Ctx.Session);
            var name = role.ToString();
            stored = db.RolePermissions.AsNoTracking().Where(p => p.RoleName == name).ToDictionary(p => p.ScreenKey, p => (p.CanView, p.CanChange));
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            Program.ShowError("Could not load the permissions. Has sql/role_permissions_install.sql been run on this database?", ex);
            stored = [];
        }

        _rows = ScreenCatalog.All.Where(ScreenCatalog.IsGrantable).Select(s =>
        {
            var builtIn = ScreenCatalog.BuiltIn(s, role);
            var now = stored.TryGetValue(s.Key, out var st) ? st : builtIn;
            return new Row
            {
                Key = s.Key, Area = s.Group, Screen = s.Title, ChangeAllowed = ScreenCatalog.HasChangeRight(s), BuiltIn = builtIn,
                NoChangeReason = ScreenCatalog.NoChangeReason(s),
                View = now.View, Change = now.View && now.Change && ScreenCatalog.HasChangeRight(s),
            };
        }).ToList();
        _saved = _rows.ToDictionary(r => r.Key, r => stored.ContainsKey(r.Key) ? (r.View, r.Change) : (default(bool), default(bool)));
        // Rows not stored yet count as saved when they still equal the built-in rights.
        foreach (var r in _rows.Where(r => !stored.ContainsKey(r.Key))) _saved[r.Key] = (r.View, r.Change);

        _grid.ResetColumns();
        _grid.AddText(nameof(Row.Area), "Area", 140, readOnly: true);
        _grid.AddText(nameof(Row.Screen), "Screen", 200, readOnly: true);
        _grid.AddCheck(nameof(Row.View), "View", 80);
        _grid.AddCheck(nameof(Row.Change), "Change", 80);
        _grid.AddText(nameof(Row.Note), "Note", 280, readOnly: true, fill: true);
        _grid.CanEditCell = (row, col) => row >= 0 && _grid.Rows[row].DataBoundItem is Row r
            && (_grid.Columns[col].DataPropertyName == nameof(Row.View) || (_grid.Columns[col].DataPropertyName == nameof(Row.Change) && r.ChangeAllowed));
        _list = new FilterBindingList<Row>(_rows);
        _grid.Bind(_list);
        ApplySearch();
        RaiseStatusChanged();
    }

    /// <summary>No View means no Change; Change needs View.</summary>
    private void TickChanged(int row, int col)
    {
        if (row < 0 || _grid.Rows[row].DataBoundItem is not Row r) return;
        var prop = _grid.Columns[col].DataPropertyName;
        if (prop == nameof(Row.View) && !r.View) r.Change = false;
        if (prop == nameof(Row.Change) && r.Change) r.View = true;
        _grid.InvalidateRow(row);
        RaiseStatusChanged();
    }

    private void FormatCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].DataBoundItem is not Row r || e.CellStyle is null) return;
        var prop = _grid.Columns[e.ColumnIndex].DataPropertyName;
        if (prop == nameof(Row.Change) && !r.ChangeAllowed) e.CellStyle.BackColor = Theme.IsDark ? Color.FromArgb(0x30, 0x30, 0x30) : Color.FromArgb(0xEE, 0xEE, 0xEE);
        if (prop == nameof(Row.Note) && r.ChangeAllowed && r.Note.Length > 0) e.CellStyle.ForeColor = Theme.Accent;
    }

    public override bool SaveChanges()
    {
        if (_role is not { } role) return true;
        _grid.EndEdit();
        try
        {
            using var db = Ctx.Config.CreateContext(Ctx.Session);
            var name = role.ToString();
            var stored = db.RolePermissions.Where(p => p.RoleName == name).ToDictionary(p => p.ScreenKey);
            var now = DateTime.Now;
            foreach (var r in _rows)
            {
                if (!stored.TryGetValue(r.Key, out var p))
                {
                    if ((r.View, r.Change) == r.BuiltIn) continue; // nothing to store: the built-in rights apply
                    p = new RolePermission { RoleName = name, ScreenKey = r.Key };
                    db.RolePermissions.Add(p);
                }
                if (p.CanView == r.View && p.CanChange == r.Change && db.Entry(p).State != EntityState.Added) continue;
                (p.CanView, p.CanChange, p.ChangedBy, p.ChangedOn) = (r.View, r.Change, Ctx.Session.UserName, now);
            }
            db.SaveChanges();
        }
        catch (DbUpdateException ex)
        {
            Program.ShowError("Could not save the permissions.", ex);
            return false;
        }
        Reload();
        return true;
    }

    /// <summary>Removes the role's stored rights, so it goes back to the app's built-in rights.</summary>
    private void ResetToBuiltIn()
    {
        if (_role is not { } role) return;
        var label = UserSession.RoleLabel(role);
        if (KryptonMessageBox.Show(this, $"Put every screen for {label} back to the built-in rights?", "Permissions",
                KryptonMessageBoxButtons.YesNo, KryptonMessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            using var db = Ctx.Config.CreateContext(Ctx.Session);
            var name = role.ToString();
            db.RolePermissions.RemoveRange(db.RolePermissions.Where(p => p.RoleName == name));
            db.SaveChanges();
        }
        catch (DbUpdateException ex)
        {
            Program.ShowError("Could not reset the permissions.", ex);
            return;
        }
        Reload();
    }

    private void ApplySearch()
    {
        if (_list is null) return;
        var term = _search.Text.Trim();
        _list.SetSearch(term.Length == 0 ? null : r =>
            r.Area.Contains(term, StringComparison.CurrentCultureIgnoreCase) || r.Screen.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        RaiseStatusChanged();
    }

    protected override void CommitPendingEdits() => _grid.EndEdit();
    public override void SortAscending() => _grid.SortSelectedColumn(ListSortDirection.Ascending);
    public override void SortDescending() => _grid.SortSelectedColumn(ListSortDirection.Descending);
    public override void ClearFilters() { _search.Text = ""; _grid.ClearAllFilters(); }
    public override void FocusSearch() => _search.Focus();
}
