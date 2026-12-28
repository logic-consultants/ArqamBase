using ArqamBase.Data;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;

namespace ArqamBase.App.Core;

/// <summary>How a message goes out. Stored in tblMessageLog.Channel as WhatsApp, Email or SMS.</summary>
public enum MessageChannel { WhatsApp, Email, Sms }

/// <summary>
/// Sends messages and logs each one (tblMessageLog), for the Messages screen and for single messages from other screens
/// (a fee receipt from the ledger, a message to a student's or family's parents).
/// On any database but the live one, and while test mode is on, messages go to the test number and address instead.
/// </summary>
public static class MessageOut
{
    public const string LiveDatabase = "ArqamBase_be";

    /// <summary>Test messages go to the test number and address on any database but the live one.</summary>
    public static bool MustTest(AppConfig config) => !string.Equals(config.Database, LiveDatabase, StringComparison.OrdinalIgnoreCase);

    public static bool IsTest(AppConfig config, MessageSettings settings) => settings.TestMode || MustTest(config);

    public static string Name(MessageChannel channel) => channel == MessageChannel.Sms ? "SMS" : channel.ToString();

    /// <summary>Why these messages cannot go by these channels, or null when they can.</summary>
    public static string? Problem(AppConfig config, MessageSettings settings, IReadOnlyCollection<MessageChannel> channels, IEnumerable<MessageRow> rows)
    {
        if (settings.LoadError is { } error) return error;
        if (channels.Contains(MessageChannel.WhatsApp))
            foreach (var side in rows.Select(settings.SideOf).Distinct().Order())
                if (!settings.WhatsApp(side).Ready) return $"The {side} WhatsApp is not set up. An Admin adds it in Messages › Message settings.";
        if (channels.Contains(MessageChannel.Email) && !settings.EmailReady) return "Email is not set up. An Admin adds it in Messages › Message settings.";
        if (channels.Contains(MessageChannel.Sms) && !settings.SmsReady) return "SMS is not set up. An Admin adds the SMS phone in Messages › Message settings.";
        if (IsTest(config, settings) && channels.Any(c => To(new MessageRow(), c, test: true, settings) is null))
            return "Messages are in test mode, so they go only to the test number and test email. Add them in Messages › Message settings.";
        return null;
    }

    /// <summary>Where a message goes: the person, or the test number or address in test mode (null when there is none).</summary>
    public static string? To(MessageRow row, MessageChannel channel, bool test, MessageSettings settings) => channel switch
    {
        MessageChannel.Email => test ? settings.TestEmail is { Length: > 0 } t ? t.Trim() : null : row.Email,
        _ => test ? MessageText.WhatsAppNumber(settings.TestNumber) : row.Number,
    };

    /// <summary>Sends one message and logs it, whatever happens. Returns Sent, Test or Failed, and the provider's id or why it failed.</summary>
    public static async Task<(string Status, string? Detail)> SendOneAsync(AppConfig config, UserSession session, IMessageSender sender, SchoolSide from, MessageRow row,
        MessageChannel channel, string to, string subject, string body, MessageFile? file, bool test, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        // WhatsApp shows *bold*; email and SMS do not. An SMS carries no file.
        var text = channel == MessageChannel.WhatsApp ? body : MessageText.ForEmail(body);
        if (channel == MessageChannel.Sms) file = null;
        string status;
        string? detail;
        try
        {
            // Once started it is not stopped half way: it may already have gone out, and must be logged.
            detail = channel switch
            {
                MessageChannel.WhatsApp => await sender.WhatsAppAsync(from, to, text, file, CancellationToken.None),
                MessageChannel.Email => await sender.EmailAsync(to, subject, text, file, CancellationToken.None),
                _ => await sender.SmsAsync(to, text, CancellationToken.None),
            };
            status = test ? "Test" : "Sent";
        }
        catch (Exception ex) { (status, detail) = ("Failed", ex.Message); } // any failure, such as a mistyped email address

        // The log says whose WhatsApp it went from.
        var logged = channel == MessageChannel.WhatsApp ? $"From {from}{(string.IsNullOrEmpty(detail) ? "" : $": {detail}")}" : detail;
        try
        {
            using var db = config.CreateContext(session);
            db.MessageLogs.Add(new MessageLog
            {
                SentOn = DateTime.Now, SentBy = session.UserName, Kind = row.Kind.ToString(), RefKey = row.RefKey[..Math.Min(row.RefKey.Length, 50)], PersonId = row.Id,
                PersonName = row.Name[..Math.Min(row.Name.Length, 150)], Channel = Name(channel), SentTo = to, Body = text, FileName = file?.Name,
                Status = status, Detail = logged?[..Math.Min(logged.Length, 500)],
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException ex) { Program.ShowError("A message went out but could not be logged.", ex); }
        return (status, detail);
    }

    /// <summary>
    /// Sends one message by each of <paramref name="channels"/>, with its file where the channel takes one. Returns what happened,
    /// one line for each channel, e.g. "WhatsApp sent to +923001234567." The caller has checked <see cref="Problem"/>.
    /// </summary>
    public static async Task<(bool Ok, string Result)> SendAsync(AppConfig config, UserSession session, MessageRow row, IReadOnlyCollection<MessageChannel> channels,
        string? subject = null, string? body = null, IMessageSender? sender = null, CancellationToken stop = default)
    {
        var settings = MessageSettings.Load(config, session);
        var test = IsTest(config, settings);
        sender ??= new MessageSender(settings);
        var from = settings.SideOf(row);
        var needsFile = row.Document is not null && channels.Any(c => c != MessageChannel.Sms);
        var file = needsFile ? await Task.Run(() => new MessageFile(row.FileName!, row.Document!().GeneratePdf()), stop) : null;
        var lines = new List<string>();
        var ok = true;
        foreach (var channel in new[] { MessageChannel.WhatsApp, MessageChannel.Email, MessageChannel.Sms }.Where(channels.Contains))
        {
            var name = channel == MessageChannel.WhatsApp ? $"{from} WhatsApp" : Name(channel);
            if (To(row, channel, test, settings) is not { Length: > 0 } to)
            {
                lines.Add($"{name}: no {(channel == MessageChannel.Email ? "email address" : "number")}.");
                ok = false;
                continue;
            }
            var (status, detail) = await SendOneAsync(config, session, sender, from, row, channel, to, subject ?? row.Subject, body ?? row.Body, file, test, stop);
            var where = channel == MessageChannel.Email ? to : $"+{to}";
            lines.Add(status == "Failed" ? $"{name} to {where} failed: {detail}" : $"{name} {(test ? "sent (test) to" : "sent to")} {where}.");
            ok &= status != "Failed";
        }
        return (ok, string.Join("\n", lines));
    }
}
