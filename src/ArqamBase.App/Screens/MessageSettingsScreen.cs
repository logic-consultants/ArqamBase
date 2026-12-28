using ArqamBase.App.Controls;
using ArqamBase.App.Core;
using Krypton.Toolkit;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Screens;

/// <summary>
/// The Girls and Boys WhatsApp, email and SMS accounts messages go out through, which WhatsApp each section uses, and where test
/// messages go. Kept encrypted in the database, so they are entered once for every computer.
/// </summary>
public sealed class MessageSettingsScreen : ScreenBase
{
    private readonly MessageSettings _settings;
    private readonly List<BindingSource> _whatsApp = [];
    private readonly BindingSource _bs = new();
    private readonly KryptonCheckBox _test = new() { Text = "Test mode: send everything to the test number and email", AutoSize = true };
    private readonly KryptonLabel _state = new() { AutoSize = true, StateCommon = { ShortText = { Color1 = Theme.Muted } } };
    private bool _dirty;

    public MessageSettingsScreen(ScreenContext ctx) : base(ctx)
    {
        _settings = MessageSettings.Load(ctx.Config, ctx.Session);
        _bs.DataSource = _settings;
        var (girlsCard, boysCard) = (WhatsAppCard(SchoolSide.Girls), WhatsAppCard(SchoolSide.Boys));

        var email = new FieldPanel(2);
        email.Add("Send from", Inputs.Text(_bs, nameof(MessageSettings.SendFrom)));
        email.Add("Reply to", Inputs.Text(_bs, nameof(MessageSettings.ReplyTo)));
        email.Add("Sign-in", Inputs.Combo<string>(_bs, nameof(MessageSettings.EmailSignIn), [(MessageSettings.Microsoft365, MessageSettings.Microsoft365), (MessageSettings.Smtp, MessageSettings.Smtp)]), 2);
        email.Add("Microsoft 365 tenant ID", Inputs.Text(_bs, nameof(MessageSettings.TenantId)));
        email.Add("Microsoft 365 client ID", Inputs.Text(_bs, nameof(MessageSettings.ClientId)));
        email.Add("Microsoft 365 client secret", Secret(nameof(MessageSettings.ClientSecret)), 2);
        email.Add("SMTP server", Inputs.Text(_bs, nameof(MessageSettings.SmtpServer)));
        email.Add("SMTP port", Inputs.Text(_bs, nameof(MessageSettings.SmtpPort)));
        email.Add("SMTP user", Inputs.Text(_bs, nameof(MessageSettings.SmtpUser)));
        email.Add("SMTP password", Secret(nameof(MessageSettings.SmtpPassword)));
        var emailCard = new Card("Email");
        emailCard.AddTop(email);

        var sms = new FieldPanel(2);
        sms.Add("SMS phone address (local: http://phone-ip:8080, or the cloud address)", Inputs.Text(_bs, nameof(MessageSettings.SmsServerUrl)), 2);
        sms.Add("Username", Inputs.Text(_bs, nameof(MessageSettings.SmsUser)));
        sms.Add("Password", Secret(nameof(MessageSettings.SmsPassword)));
        var smsCard = new Card("SMS");
        smsCard.AddTop(sms, new KryptonLabel
        {
            AutoSize = true, StateCommon = { ShortText = { Color1 = Theme.Muted } }, Padding = new Padding(0, 4, 0, 0),
            Text = "SMS goes out from the school's Android phone, through the free \"SMS Gateway for Android\" app (sms-gate.app).\n" +
                   "In the app, turn on Local Server and copy the address, username and password shown there. The phone and this computer must be on the same network.",
        });

        var test = new FieldPanel(2);
        test.Add("Test WhatsApp and SMS number", Inputs.Text(_bs, nameof(MessageSettings.TestNumber)));
        test.Add("Test email", Inputs.Text(_bs, nameof(MessageSettings.TestEmail)));
        _test.Checked = _settings.TestMode;
        _test.CheckedChanged += (_, _) => { _settings.TestMode = _test.Checked; _dirty = true; RaiseStatusChanged(); };
        var testCard = new Card("Test messages");
        testCard.AddTop(test, _test, _state);

        var content = new StackPanel();
        if ((_settings.LoadError ?? (_settings.FromComputer ? "Nothing is saved in the database yet. What you see is from this computer: check it, then press Save, and every computer will use it." : null)) is { } notice)
            content.AddTop(new KryptonLabel { Text = notice, AutoSize = true, Padding = new Padding(8, 4, 8, 8), StateCommon = { ShortText = { Color1 = Theme.Warning } } });
        content.AddTop(girlsCard, boysCard, RoutesCard(), emailCard, smsCard, testCard);
        var scroll = new KryptonPanel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(content);
        Controls.Add(scroll);
        _bs.CurrentItemChanged += (_, _) => { _dirty = true; RaiseStatusChanged(); };
        var live = !MessageOut.MustTest(ctx.Config);
        _state.Text = (live ? "" : $"This is the {ctx.Config.Database} database, so messages always go to the test number and email, even with test mode off.\n")
            + "These settings are kept in the database, encrypted, and used by every computer. Test mode is also for every computer.";
        // Settings from before they were kept in the database wait for one Save, so they count as a change.
        _dirty = _settings is { FromComputer: true, Girls.Ready: true };
    }

    public override bool SupportsRecords => true;
    public override bool HasChanges => _dirty;
    public override string StatusText => _dirty ? "Unsaved changes" : "Message settings";
    public override IReadOnlyList<ScreenCommandGroup> Commands =>
        [new("Check", new ScreenCommand("Check Girls WhatsApp", Icons.Chat, () => _ = CheckAsync(SchoolSide.Girls)), new ScreenCommand("Check Boys WhatsApp", Icons.Chat, () => _ = CheckAsync(SchoolSide.Boys)), new ScreenCommand("Send test SMS", Icons.Send, () => _ = TestSmsAsync())),
         new("WhatsApp", new ScreenCommand("Swap Girls and Boys", Icons.Refresh, Swap))];

    private KryptonTextBox Secret(string property, BindingSource? source = null)
    {
        var box = Inputs.Text(source ?? _bs, property);
        box.UseSystemPasswordChar = true;
        return box;
    }

    private Card WhatsAppCard(SchoolSide side)
    {
        var source = new BindingSource { DataSource = _settings.WhatsApp(side) };
        _whatsApp.Add(source);
        var fields = new FieldPanel(2);
        fields.Add("Provider", Inputs.Combo<string>(source, nameof(WhatsAppAccount.Provider), [(MessageSettings.WppConnect, MessageSettings.WppConnect), (MessageSettings.GreenApi, MessageSettings.GreenApi), (MessageSettings.WaApi, MessageSettings.WaApi)]));
        fields.Add("Server address (own gateway)", Inputs.Text(source, nameof(WhatsAppAccount.ServerUrl)));
        fields.Add("Instance or session", Inputs.Text(source, nameof(WhatsAppAccount.Instance)));
        fields.Add("API key or token", Secret(nameof(WhatsAppAccount.ApiKey), source));
        source.CurrentItemChanged += (_, _) => { _dirty = true; RaiseStatusChanged(); };
        var card = new Card($"{side} WhatsApp");
        card.AddTop(fields);
        return card;
    }

    /// <summary>Which WhatsApp each department's students, each campus's staff and everyone else use.</summary>
    private Card RoutesCard()
    {
        var fields = new FieldPanel(4);
        var routes = new List<(string Route, string Name)>();
        try
        {
            using var db = Ctx.Config.CreateContext(Ctx.Session);
            routes.AddRange(db.Departments.AsNoTracking().OrderBy(d => d.Id).ToList().Select(d => (MessageSettings.DepartmentRoute(d.Id), d.Name?.Trim() ?? $"Department {d.Id}")));
            routes.AddRange(db.Schools.AsNoTracking().OrderBy(s => s.Id).ToList().Select(s => (MessageSettings.StaffRoute(s.Id), $"Staff: {((SchoolSide)s.Id is SchoolSide.Girls or SchoolSide.Boys ? $"{(SchoolSide)s.Id} campus" : s.Name?.Trim())}")));
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) { Program.ShowError("Could not read the departments.", ex); }
        routes.Add((MessageSettings.OtherRoute, "No class or campus"));
        foreach (var (route, name) in routes)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            box.Items.AddRange([SchoolSide.Girls, SchoolSide.Boys]);
            box.SelectedItem = _settings.Routes.GetValueOrDefault(route, SchoolSide.Girls);
            box.SelectedIndexChanged += (_, _) => { _settings.Routes[route] = (SchoolSide)box.SelectedItem!; _dirty = true; RaiseStatusChanged(); };
            fields.Add(name, box);
        }
        var card = new Card("Which WhatsApp each section uses");
        card.AddTop(fields, new KryptonLabel
        {
            AutoSize = true, StateCommon = { ShortText = { Color1 = Theme.Muted } }, Padding = new Padding(0, 4, 0, 0),
            Text = "A family with children in both schools gets messages from the WhatsApp of the first child on roll. The sender can choose the other one.",
        });
        return card;
    }

    /// <summary>Exchanges the two accounts, for when they were entered the wrong way round.</summary>
    private void Swap()
    {
        CommitPendingEdits();
        (_settings.Girls, _settings.Boys) = (_settings.Boys, _settings.Girls);
        _whatsApp[0].DataSource = _settings.Girls;
        _whatsApp[1].DataSource = _settings.Boys;
        _dirty = true;
        RaiseStatusChanged();
    }

    protected override void CommitPendingEdits()
    {
        FindForm()?.Validate();
        _bs.EndEdit();
        foreach (var source in _whatsApp) source.EndEdit();
    }

    public override bool SaveChanges()
    {
        CommitPendingEdits();
        try { _settings.Save(Ctx.Config, Ctx.Session); }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.SqlClient.SqlException or Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            Program.ShowError("Could not save the settings. Has sql/message_settings_install.sql been run on this database?", ex);
            return false;
        }
        _dirty = false;
        RaiseStatusChanged();
        return true;
    }

    /// <summary>Asks the provider whether the WhatsApp account is connected. Sends no message.</summary>
    private async Task CheckAsync(SchoolSide side)
    {
        CommitPendingEdits();
        if (!_settings.WhatsApp(side).Ready) { Inform($"Enter the {side} server address, instance and API key first."); return; }
        try { Inform($"{side} WhatsApp: {await new MessageSender(_settings).WhatsAppStateAsync(side, CancellationToken.None)}"); }
        catch (MessageSendException ex) { Inform(ex.Message); }
    }

    /// <summary>Sends one SMS to the test number through the phone. Not logged.</summary>
    private async Task TestSmsAsync()
    {
        CommitPendingEdits();
        if (!_settings.SmsReady) { Inform("Enter the SMS phone address, username and password first."); return; }
        if (MessageText.WhatsAppNumber(_settings.TestNumber) is not { } number) { Inform("Enter the test number first."); return; }
        try
        {
            var id = await new MessageSender(_settings).SmsAsync(number, "Test SMS from ArqamBase.", CancellationToken.None);
            Inform($"The phone accepted the SMS to +{number}{(id is null ? "" : $" (id {id})")}. Check that it arrives.");
        }
        catch (MessageSendException ex) { Inform(ex.Message); }
    }

    private void Inform(string message) =>
        KryptonMessageBox.Show(this, message, "Message settings", KryptonMessageBoxButtons.OK, KryptonMessageBoxIcon.Information);
}
