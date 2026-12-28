using System.ComponentModel;
using ArqamBase.App.Controls;
using ArqamBase.App.Core;
using Krypton.Toolkit;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Screens;

/// <summary>
/// A message of your own to any student's parents or any employee, by WhatsApp, SMS or email. Tick one or more people, write the
/// message, and press Send. Every message is logged (Reports centre › Message log). Who may use it is set on the Permissions screen.
/// </summary>
public sealed class SendToScreen : ScreenBase
{
    private const int PhoneGapMs = 1500;
    private const string StaffFields = "{Name} {ID} {Post} {Date}";
    private const string StaffText = "Dear *{Name}*\n\n\nRegards,\nSchool Administration";

    /// <summary>A student or an employee to send to.</summary>
    public sealed class Person
    {
        public bool Send { get; set; }
        public int Id { get; init; }
        public string Name { get; init; } = "";
        /// <summary>Father's name; empty for staff.</summary>
        public string Father { get; init; } = "";
        /// <summary>Class and section, or post.</summary>
        public string Detail { get; init; } = "";
        public string? Number { get; init; }
        public string? Email { get; init; }
        public bool Active { get; init; }
        public string Status => Active ? "" : "Left";
        public string NumberText => Number is null ? "" : $"+{Number}";
        /// <summary>The department or campus, which decides whose WhatsApp it goes from.</summary>
        public string Route { get; init; } = MessageSettings.OtherRoute;
        /// <summary>Whose WhatsApp it goes from: Girls or Boys.</summary>
        public string From { get; set; } = "";
        public string Result { get; set; } = "";
        /// <summary>What the message fields say for this person.</summary>
        internal Dictionary<string, string> Fields { get; init; } = [];
    }

    private readonly ComboBox _who = Bar.Combo(120), _group = Bar.Combo(190), _from = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly KryptonTextBox _search = Bar.Search("Search name or ID", 200);
    private readonly KryptonCheckBox _left = new() { Text = "Show left", AutoSize = true, Margin = new Padding(0, 6, Bar.Gap, 3) };
    private readonly KryptonButton _tickAll = Bar.Button("Tick all shown"), _tickNone = Bar.Button("Untick all"), _clear = Bar.Button("Clear filters");
    private readonly AccessGrid _grid = new() { AllowUserToAddRows = false, AllowUserToDeleteRows = false };
    private readonly KryptonCheckBox _byWhatsApp = new() { Text = "WhatsApp", AutoSize = true, Checked = true }, _bySms = new() { Text = "SMS", AutoSize = true }, _byEmail = new() { Text = "Email", AutoSize = true };
    private readonly KryptonTextBox _subject = new() { Dock = DockStyle.Top, Text = "Message from the school" };
    private readonly KryptonTextBox _body = new() { Dock = DockStyle.Top, Height = 170, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical };
    private readonly KryptonTextBox _preview = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly FieldPicker _fields;
    private readonly bool _fees;
    private readonly KryptonLabel _banner = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6), StateCommon = { ShortText = { Color1 = Theme.Warning } } };
    private readonly KryptonButton _send = new() { Dock = DockStyle.Right, Enabled = false }, _stopButton = new() { Dock = DockStyle.Right, Text = "Stop", Enabled = false };
    private readonly KryptonLabel _progress = new() { Dock = DockStyle.Fill, AutoSize = false, Text = "" };
    private readonly IReadOnlyList<ScreenCommandGroup> _commands;
    private readonly IMessageSender? _sender;
    private FilterBindingList<Person>? _list;
    private MessageSettings? _settings;
    private CancellationTokenSource? _stop;
    private string _standard = "";
    private int _load;
    private bool _filling;

    /// <param name="sender">Used in place of the real WhatsApp, SMS and email services, for testing.</param>
    public SendToScreen(ScreenContext ctx, IMessageSender? sender = null) : base(ctx)
    {
        _sender = sender;
        _fees = Shell.ScreenCatalog.SeesFees(ctx.Session);
        _fields = new FieldPicker(_body.TextBox) { Dock = DockStyle.Right };
        _filling = true;
        _who.Items.AddRange(["Students", "Staff"]);
        _who.SelectedIndex = 0;
        _from.Items.AddRange(["By section (automatic)", "Girls WhatsApp", "Boys WhatsApp"]);
        _from.SelectedIndex = 0;
        _filling = false;

        _grid.AddCheck(nameof(Person.Send), "Send", 65);
        _grid.AddText(nameof(Person.Id), "CC/ID", 70, readOnly: true);
        _grid.AddText(nameof(Person.Name), "Name", 165, readOnly: true);
        _grid.AddText(nameof(Person.Father), "Father name", 150, readOnly: true);
        _grid.AddText(nameof(Person.Detail), "Class or post", 140, readOnly: true);
        _grid.AddText(nameof(Person.NumberText), "Number", 125, readOnly: true);
        _grid.AddText(nameof(Person.From), "Sent from", 85, readOnly: true);
        _grid.AddText(nameof(Person.Result), "Result", 200, readOnly: true);
        _grid.AddText(nameof(Person.Email), "Email", 160, readOnly: true);
        _grid.AddText(nameof(Person.Status), "Status", 75, readOnly: true);
        _grid.CurrentCellDirtyStateChanged += (_, _) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _grid.CellValueChanged += (_, e) => { if (e.RowIndex >= 0) ShowState(); };
        _grid.SelectionChanged += (_, _) => ShowPreview();
        _grid.FilterChanged += (_, _) => RaiseStatusChanged();

        var write = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 0, 0), BackColor = Color.Transparent };
        var by = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = Color.Transparent };
        by.Controls.AddRange([_byWhatsApp, _bySms, _byEmail]);
        _send.Size = Bar.SizeFor("Send to 0,000 people");
        _stopButton.Size = Bar.SizeFor(_stopButton.Text);
        Theme.MainButton(_send);
        var foot = new Panel { Dock = DockStyle.Bottom, Height = Theme.RowHeight + 16, Padding = new Padding(0, 8, 0, 0), BackColor = Color.Transparent };
        foot.Controls.Add(_progress);
        foot.Controls.Add(_stopButton);
        foot.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Bar.Gap, BackColor = Color.Transparent });
        foot.Controls.Add(_send);
        var words = new Panel { Dock = DockStyle.Top, Height = Theme.RowHeight + 6, Padding = new Padding(0, 4, 0, 2), BackColor = Color.Transparent };
        words.Controls.AddRange([new KryptonLabel { Text = "Message", Dock = DockStyle.Left, AutoSize = true, LabelStyle = LabelStyle.BoldControl }, _fields]);
        // Docked from the top, so added last to first.
        write.Controls.AddRange([_preview, Caption("What the selected person gets"), _body, words, _subject, Caption("Email subject"), _from, Caption("Send WhatsApp from"), by, Caption("Send by"), foot]);

        var people = new KryptonPanel { Dock = DockStyle.Fill };
        people.Controls.Add(_grid);
        people.Controls.Add(Bar.Panel(_tickAll, _tickNone, _clear, _left));
        people.Controls.Add(Bar.Panel(_who, _group, _search));
        var split = new KryptonSplitContainer { Dock = DockStyle.Fill };
        split.Panel1.Controls.Add(people);
        split.Panel2.Controls.Add(write);
        WhenSized(split, () => split.SplitterDistance = Math.Max(300, split.Width - 420));
        Controls.Add(split);
        Controls.Add(_banner);

        _who.SelectedIndexChanged += (_, _) => { if (!_filling) _ = LoadAsync(); };
        _group.SelectedIndexChanged += (_, _) => { if (!_filling) ApplySearch(); };
        _search.TextChanged += (_, _) => ApplySearch();
        _left.CheckedChanged += (_, _) => ApplySearch();
        _tickAll.Click += (_, _) => Tick(true);
        _tickNone.Click += (_, _) => Tick(false);
        _clear.Click += (_, _) => ClearFilters();
        _from.SelectedIndexChanged += (_, _) => ShowFrom();
        foreach (var c in new[] { _byWhatsApp, _bySms, _byEmail }) c.CheckedChanged += (_, _) => { ShowState(); ShowPreview(); };
        _body.TextChanged += (_, _) => ShowPreview();
        _send.Click += (_, _) => _ = SendAsync();
        _stopButton.Click += (_, _) => _stop?.Cancel();

        _commands = [new("Send", new ScreenCommand("Send ticked", Icons.Send, () => _ = SendAsync()), new ScreenCommand("Stop sending", Icons.Cross, () => _stop?.Cancel()))];
        HandleCreated += (_, _) => _ = LoadAsync();
    }

    private static KryptonLabel Caption(string text) => new() { Text = text, Dock = DockStyle.Top, AutoSize = true, LabelStyle = LabelStyle.BoldControl, Padding = new Padding(0, 6, 0, 0) };

    private bool Staff => _who.SelectedIndex == 1;
    /// <summary>The WhatsApp chosen for everyone, or null for each section's own.</summary>
    private SchoolSide? ChosenSide => _from.SelectedIndex switch { 1 => SchoolSide.Girls, 2 => SchoolSide.Boys, _ => null };
    private List<Person> Ticked => _list?.AllItems.Where(p => p.Send).ToList() ?? [];
    private List<MessageChannel> Channels =>
        [.. new[] { (_byWhatsApp, MessageChannel.WhatsApp), (_byEmail, MessageChannel.Email), (_bySms, MessageChannel.Sms) }.Where(c => c.Item1.Checked).Select(c => c.Item2)];

    private static bool Reaches(Person p, MessageChannel c) => c == MessageChannel.Email ? p.Email is not null : p.Number is not null;

    public override IReadOnlyList<ScreenCommandGroup> Commands => _commands;
    public override string StatusText => _list is null ? "Loading…" : $"{_list.Count:N0} people shown  ·  {Ticked.Count:N0} ticked  ·  {_grid.RecordText()}";
    public override void Reload() { if (_stop is null) _ = LoadAsync(); }
    public override void FocusSearch() => _search.Focus();
    public override void SortAscending() => _grid.SortSelectedColumn(ListSortDirection.Ascending);
    public override void SortDescending() => _grid.SortSelectedColumn(ListSortDirection.Descending);

    public override void ClearFilters()
    {
        _search.Text = "";
        _left.Checked = false;
        if (_group.Items.Count > 0) _group.SelectedIndex = 0;
        _grid.ClearAllFilters();
    }

    private async Task LoadAsync()
    {
        var (staff, load) = (Staff, ++_load);
        UseWaitCursor = true;
        try
        {
            var ((people, groups, text), settings) = await Task.Run(() =>
            {
                using var db = Ctx.Config.CreateContext(Ctx.Session);
                return (staff ? ReadStaff(db) : ReadStudents(db, _fees), MessageSettings.Load(Ctx.Config, Ctx.Session));
            });
            if (IsDisposed || load != _load) return;
            _filling = true;
            _group.DataSource = groups.Prepend(staff ? "All posts" : "All classes").ToList();
            _group.SelectedIndex = 0;
            _filling = false;
            _grid.Columns[nameof(Person.Father)]!.Visible = !staff;
            // The message starts from the usual wording; what the user has typed is kept.
            var standard = text.ReplaceLineEndings("\r\n");
            if (_body.Text.Trim().Length == 0 || _body.Text == _standard) _body.Text = standard;
            _standard = standard;
            _fields.Show(FieldNames(staff));
            _settings = settings;
            foreach (var p in people) p.From = $"{ChosenSide ?? settings.SideOf(p.Route)}";
            _list = new FilterBindingList<Person>(people);
            _grid.Bind(_list);
            ApplySearch();
            ShowBanner(settings);
            ShowState();
            ShowPreview();
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException) { Program.ShowError("Could not load the list of people.", ex); }
        finally { _filling = false; if (load == _load) UseWaitCursor = false; }
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static (List<Person>, List<string>, string) ReadStudents(ArqamBase.Data.ArqamDbContext db, bool fees)
    {
        var fields = MessageData.OwnFields(db, fees);
        var routes = MessageData.ClassRoutes(db);
        var classes = db.Classes.AsNoTracking().OrderBy(c => c.SortName).ThenBy(c => c.Name).ToList();
        var className = classes.ToDictionary(c => c.Id, c => c.Name?.Trim() ?? "");
        var sections = db.Sections.AsNoTracking().ToDictionary(s => s.Id, s => s.Name?.Trim() ?? "");
        var people = db.Students.AsNoTracking()
            .Select(s => new { s.Id, s.Name, s.OnRoll, s.ClassId, s.SectionId, s.WhatsApp, s.Email, Father = s.Family!.FatherName, Mobile = s.Family!.Mobile }).ToList()
            .Select(s => new Person
            {
                Id = s.Id, Name = s.Name?.Trim() ?? "", Father = s.Father?.Trim() ?? "", Active = s.OnRoll, Route = MessageData.RouteOf(routes, s.ClassId),
                Detail = $"{(s.ClassId is int c ? className.GetValueOrDefault(c, "") : "")} · {(s.SectionId is int x ? sections.GetValueOrDefault(x, "") : "")}".Trim(' ', '·'),
                Number = MessageText.WhatsAppNumber(Clean(s.WhatsApp) ?? s.Mobile), Email = Clean(s.Email), Fields = fields.GetValueOrDefault(s.Id) ?? [],
            }).OrderBy(p => p.Name).ToList();
        return (people, classes.Select(c => c.Name?.Trim() ?? "").Distinct().ToList(), MessageText.Wording(db)[MessageKind.Message].Body);
    }

    private static (List<Person>, List<string>, string) ReadStaff(ArqamBase.Data.ArqamDbContext db)
    {
        var posts = db.StaffTypes.AsNoTracking().ToDictionary(t => t.Id, t => t.Name?.Trim() ?? "");
        var people = db.Staff.AsNoTracking().ToList().Select(s => (Staff: s, Post: (s.TypeId is int t ? Clean(posts.GetValueOrDefault(t)) : null) ?? s.Designation?.Trim() ?? "")).Select(x => new Person
        {
            Id = x.Staff.Id, Name = x.Staff.Name?.Trim() ?? "", Active = x.Staff.LeftOn is null, Detail = x.Post, Route = MessageSettings.StaffRoute(x.Staff.BranchId),
            Number = MessageText.WhatsAppNumber(x.Staff.CellNo), Email = Clean(x.Staff.Email),
            Fields = new() { ["Name"] = x.Staff.Name?.Trim() ?? "", ["ID"] = $"{x.Staff.Id}", ["Post"] = x.Post, ["Date"] = DateTime.Today.ToString("dd/MM/yyyy") },
        }).OrderBy(p => p.Name).ToList();
        return (people, people.Where(p => p.Detail.Length > 0).Select(p => p.Detail).Distinct().Order().ToList(), StaffText);
    }

    private void ApplySearch()
    {
        if (_list is null) return;
        var group = _group.SelectedIndex > 0 ? _group.SelectedItem as string : null;
        var (left, staff, text) = (_left.Checked, Staff, _search.Text.Trim());
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Someone ticked stays in the list, so nobody hidden is sent to by mistake.
        _list.SetSearch(p => (left || p.Active || p.Send) && (group is null || p.Detail == group || (!staff && p.Detail.StartsWith(group + " ·", StringComparison.Ordinal)))
            && (words.Length == 0 || p.Id.ToString().StartsWith(text, StringComparison.Ordinal) || words.All(w => $"{p.Name} {p.Father}".Contains(w, StringComparison.CurrentCultureIgnoreCase))));
        RaiseStatusChanged();
    }

    private void Tick(bool on)
    {
        if (_list is null || _stop is not null) return;
        _grid.EndEdit();
        foreach (var p in on ? _list.ToList() : _list.AllItems) p.Send = on;
        _grid.Invalidate();
        ShowState();
    }

    private void ShowBanner(MessageSettings settings)
    {
        var test = MessageOut.IsTest(Ctx.Config, settings);
        _banner.Visible = test;
        _banner.Text = $"TEST MODE: messages go to {settings.TestNumber ?? "(no test number)"} and {settings.TestEmail ?? "(no test email)"}, not to the people ticked.";
    }

    private void ShowState()
    {
        var count = Ticked.Count;
        _send.Text = count == 1 ? "Send to 1 person" : $"Send to {count:N0} people";
        _send.Enabled = _stop is null && count > 0 && Channels.Count > 0;
        _stopButton.Enabled = _stop is not null;
        RaiseStatusChanged();
    }

    /// <summary>The fields that can be used: not the fee fields for a user who may not see fees.</summary>
    private string FieldNames(bool staff) => staff ? StaffFields
        : _fees ? MessageType.Of(MessageKind.Message).Fields : System.Text.RegularExpressions.Regex.Replace(MessageType.Of(MessageKind.Message).Fields, @"\{(Fee|Pending \w+)\} ", "");

    /// <summary>Shows whose WhatsApp each person's message goes from.</summary>
    private void ShowFrom()
    {
        if (_list is null || _settings is null) return;
        foreach (var p in _list.AllItems) p.From = $"{ChosenSide ?? _settings.SideOf(p.Route)}";
        _grid.Invalidate();
    }

    private MessageRow Row(Person p, bool staff)
    {
        return new MessageRow
        {
            Kind = MessageKind.Message, Id = p.Id, Name = p.Name, Detail = p.Detail, RefKey = staff ? "Staff" : "Students", Number = p.Number, Email = p.Email, Route = p.Route, ChosenSide = ChosenSide,
            Subject = MessageText.Fill(_subject.Text.Trim(), p.Fields), Body = MessageText.Fill(_body.Text.ReplaceLineEndings("\n").Trim(), p.Fields),
        };
    }

    private void ShowPreview()
    {
        if (_grid.CurrentRow?.DataBoundItem is not Person p) { _preview.Text = ""; return; }
        var body = Row(p, Staff).Body;
        _preview.Text = (_byWhatsApp.Checked ? body : MessageText.ForEmail(body)).ReplaceLineEndings("\r\n");
    }

    private async Task SendAsync()
    {
        _grid.EndEdit();
        if (_stop is not null) return;
        var (staff, channels, ticked) = (Staff, Channels, Ticked);
        if (ticked.Count == 0) { Inform("Tick the people to send to."); return; }
        if (channels.Count == 0) { Inform("Tick WhatsApp, SMS or email."); return; }
        if (_body.Text.Trim().Length == 0 || _body.Text == _standard) { Inform("Write the message first."); _body.Focus(); return; }
        var settings = MessageSettings.Load(Ctx.Config, Ctx.Session);
        var test = MessageOut.IsTest(Ctx.Config, settings);
        // Written out now, so that typing while it sends changes nothing.
        var rows = ticked.ToDictionary(p => p, p => Row(p, staff));
        if (_sender is null && MessageOut.Problem(Ctx.Config, settings, channels, rows.Values.Where(r => r.Number is not null)) is { } problem) { Inform(problem); return; }
        if (rows.Values.Select(r => MessageText.Unfilled($"{(channels.Contains(MessageChannel.Email) ? r.Subject : "")} {r.Body}")).FirstOrDefault(f => f is not null) is { } unknown)
        {
            Inform($"{unknown} cannot be filled in here. You can use: {FieldNames(staff)}.");
            return;
        }
        var work = ticked.SelectMany(p => channels.Where(c => Reaches(p, c)).Select(c => (Person: p, Channel: c))).ToList();
        var missing = ticked.Count(p => !channels.Any(c => Reaches(p, c)));
        if (work.Count == 0) { Inform("Nobody ticked has a number or email for this."); return; }
        var names = string.Join(", ", ticked.Take(5).Select(p => p.Name)) + (ticked.Count > 5 ? $" and {ticked.Count - 5:N0} more" : "");
        var sides = channels.Contains(MessageChannel.WhatsApp) ? string.Join(" and ", rows.Values.Where(r => r.Number is not null).Select(settings.SideOf).Distinct().Order()) : "";
        if (KryptonMessageBox.Show(this, $"Send {work.Count:N0} {(work.Count == 1 ? "message" : "messages")} by {string.Join(" and ", channels.Select(MessageOut.Name))}?\n\nTo: {names}" + (sides.Length > 0 ? $"\nFrom: {sides} WhatsApp" : "")
                + (missing > 0 ? $"\n{missing:N0} have no number or email and are left out." : "") + (test ? "\n\nTEST MODE: they go to the test number and address." : "\n\nThis cannot be undone."),
                "Send message", KryptonMessageBoxButtons.YesNo, KryptonMessageBoxIcon.Question) != DialogResult.Yes) return;

        var sender = _sender ?? new MessageSender(settings);
        using var stop = _stop = new CancellationTokenSource();
        _who.Enabled = _from.Enabled = _grid.Enabled = false;
        ShowState();
        var (done, failed) = (0, 0);
        try
        {
            foreach (var group in work.GroupBy(w => w.Person))
            {
                var p = group.Key;
                var results = new List<string>();
                var ok = true;
                foreach (var (_, channel) in group)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    if (done > 0 && channel != MessageChannel.Email && _sender is null) await Task.Delay(PhoneGapMs, stop.Token);
                    _progress.Text = $"Sending {done + 1:N0} of {work.Count:N0}: {p.Name}…";
                    var to = MessageOut.To(rows[p], channel, test, settings) ?? "";
                    var (status, detail) = await MessageOut.SendOneAsync(Ctx.Config, Ctx.Session, sender, settings.SideOf(rows[p]), rows[p], channel, to, rows[p].Subject, rows[p].Body, null, test, stop.Token);
                    done++;
                    if (status == "Failed") { failed++; ok = false; }
                    results.Add($"{MessageOut.Name(channel)} {status.ToLowerInvariant()}{(status == "Failed" ? $": {detail}" : "")}");
                }
                p.Result = string.Join("; ", results);
                p.Send = !ok; // those that failed stay ticked
                if (IsDisposed) return;
                _grid.Invalidate();
            }
            _progress.Text = failed == 0 ? $"Done. {done:N0} sent." : $"{done - failed:N0} sent, {failed:N0} failed.";
            Inform(failed == 0 ? $"Done. {done:N0} {(done == 1 ? "message" : "messages")} sent." : $"{done - failed:N0} sent and {failed:N0} failed. Those that failed are still ticked; see the Result column.");
        }
        catch (OperationCanceledException) { if (!IsDisposed) _progress.Text = $"Stopped after {done:N0} of {work.Count:N0}."; }
        finally
        {
            _stop = null;
            if (!IsDisposed) { _who.Enabled = _from.Enabled = _grid.Enabled = true; ShowState(); }
        }
    }

    private void Inform(string message) => KryptonMessageBox.Show(this, message, "Send message", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _stop?.Cancel();
        base.Dispose(disposing);
    }
}
