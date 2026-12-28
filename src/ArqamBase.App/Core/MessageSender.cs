using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArqamBase.App.Core;

/// <summary>A file sent with a message.</summary>
public sealed record MessageFile(string Name, byte[] Content);

/// <summary>A message the provider refused, or could not be reached for.</summary>
public sealed class MessageSendException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Sends one message (a WhatsApp from the Girls or Boys number); returns the provider's id for it, if it gives one.</summary>
public interface IMessageSender
{
    Task<string?> WhatsAppAsync(SchoolSide from, string number, string text, MessageFile? file, CancellationToken cancel);
    Task<string?> EmailAsync(string to, string subject, string text, MessageFile? file, CancellationToken cancel);
    Task<string?> SmsAsync(string number, string text, CancellationToken cancel);
}

/// <summary>Sends through the WhatsApp, email and SMS accounts in the settings.</summary>
public sealed class MessageSender(MessageSettings settings) : IMessageSender
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private static string GreenUrl(WhatsAppAccount account, string kind, string method)
    {
        // The account's host starts with the first four digits of the instance id.
        var id = account.Instance!.Trim();
        return $"https://{id[..Math.Min(4, id.Length)]}.{kind}.greenapi.com/waInstance{id}/{method}/{account.ApiKey!.Trim()}";
    }

    private static string WaApiUrl(WhatsAppAccount account, string action) => $"https://waapi.app/api/v1/instances/{account.Instance!.Trim()}/client/action/{action}";

    public async Task<string?> WhatsAppAsync(SchoolSide from, string number, string text, MessageFile? file, CancellationToken cancel)
    {
        var account = settings.WhatsApp(from);
        if (account.Provider == MessageSettings.WppConnect) return await WppSendAsync(account, number, text, file, cancel);
        var chat = $"{number}@c.us";
        using var request = account.Provider == MessageSettings.WaApi ? WaApiRequest(account, chat, text, file) : GreenRequest(account, chat, text, file);
        var reply = await SendAsync(request, cancel);
        return JsonNode.Parse(reply)?["idMessage"]?.GetValue<string>();
    }

    private static HttpRequestMessage WppRequest(WhatsAppAccount account, HttpMethod method, string action, object? body = null)
    {
        // The address may be given with or without the gateway's /api part.
        var server = account.ServerUrl!.Trim().TrimEnd('/');
        if (server.EndsWith("/api", StringComparison.OrdinalIgnoreCase)) server = server[..^4];
        var url = $"{server}/api/{Uri.EscapeDataString(account.Instance!.Trim())}/{action}";
        var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.ApiKey!.Trim());
        return request;
    }

    /// <summary>
    /// The own WPPConnect gateway. Text goes to its queue (queue/message), which spaces the messages out so WhatsApp
    /// does not block the number; a voucher goes straight out through send-file, since the queue takes text only.
    /// </summary>
    private static async Task<string?> WppSendAsync(WhatsAppAccount account, string number, string text, MessageFile? file, CancellationToken cancel)
    {
        object body = file is null
            ? new { phone = new[] { number }, message = text }
            : new { phone = number, isGroup = false, isNewsletter = false, isLid = false, filename = file.Name, caption = text, base64 = $"data:application/pdf;base64,{Convert.ToBase64String(file.Content)}" };
        using var request = WppRequest(account, HttpMethod.Post, file is null ? "queue/message" : "send-file", body);
        var answer = await SendAsync(request, cancel);
        JsonNode? reply;
        try { reply = JsonNode.Parse(answer); }
        catch (System.Text.Json.JsonException) { return null; }
        // The gateway can answer 200/201 with status "error".
        if (reply?["status"] is JsonValue s && s.ToString() is var status
            && (status.Equals("error", StringComparison.OrdinalIgnoreCase) || status.Equals("failed", StringComparison.OrdinalIgnoreCase)))
            throw new MessageSendException(reply["message"]?.ToString() ?? reply["error"]?.ToString() ?? $"The gateway answered {status}.");
        if (reply?["error"] is JsonValue error) throw new MessageSendException(error.ToString());
        return MessageId(reply);
    }

    /// <summary>The message or queue job id, wherever this gateway version puts it.</summary>
    private static string? MessageId(JsonNode? reply)
    {
        if (reply is JsonArray array) return array.Count > 0 ? MessageId(array[0]) : null;
        if (reply is not JsonObject o) return null;
        foreach (var key in new[] { "id", "jobId", "queueId", "messageId" })
        {
            if (o[key] is JsonValue v) return v.ToString();
            if (o[key]?["_serialized"] is JsonValue serialized) return serialized.ToString();
        }
        foreach (var key in new[] { "response", "data", "job", "jobs", "queued" })
            if (o[key] is { } inner && MessageId(inner) is { } id) return id;
        return null;
    }

    private static HttpRequestMessage GreenRequest(WhatsAppAccount account, string chat, string text, MessageFile? file)
    {
        if (file is null)
            return new HttpRequestMessage(HttpMethod.Post, GreenUrl(account, "api", "sendMessage")) { Content = JsonContent.Create(new { chatId = chat, message = text }) };
        var form = new MultipartFormDataContent
        {
            { new StringContent(chat), "chatId" },
            { new StringContent(file.Name), "fileName" },
            { new StringContent(text), "caption" },
            { new ByteArrayContent(file.Content), "file", file.Name },
        };
        return new HttpRequestMessage(HttpMethod.Post, GreenUrl(account, "media", "sendFileByUpload")) { Content = form };
    }

    private static HttpRequestMessage WaApiRequest(WhatsAppAccount account, string chat, string text, MessageFile? file)
    {
        object body = file is null
            ? new { chatId = chat, message = text }
            : new { chatId = chat, mediaBase64 = Convert.ToBase64String(file.Content), mediaName = file.Name, mediaCaption = text };
        var request = new HttpRequestMessage(HttpMethod.Post, WaApiUrl(account, file is null ? "send-message" : "send-media")) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.ApiKey!.Trim());
        return request;
    }

    /// <summary>Whether the WhatsApp account is connected. Sends no message.</summary>
    public async Task<string> WhatsAppStateAsync(SchoolSide side, CancellationToken cancel)
    {
        var account = settings.WhatsApp(side);
        if (account.Provider == MessageSettings.WaApi) return "Test this provider by sending to your test number.";
        if (account.Provider == MessageSettings.WppConnect)
        {
            using var check = WppRequest(account, HttpMethod.Get, "check-connection-session");
            var state = JsonNode.Parse(await SendAsync(check, cancel));
            return state?["message"]?.ToString() ?? state?["status"]?.ToString() ?? "unknown";
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, GreenUrl(account, "api", "getStateInstance"));
        var reply = await SendAsync(request, cancel);
        return JsonNode.Parse(reply)?["stateInstance"]?.GetValue<string>() ?? "unknown";
    }

    public async Task<string?> EmailAsync(string to, string subject, string text, MessageFile? file, CancellationToken cancel)
    {
        if (settings.EmailSignIn == MessageSettings.Smtp) await SmtpAsync(to, subject, text, file, cancel);
        else await GraphAsync(to, subject, text, file, cancel);
        return null;
    }

    private async Task SmtpAsync(string to, string subject, string text, MessageFile? file, CancellationToken cancel)
    {
        using var mail = new MailMessage(settings.SendFrom!.Trim(), to, subject, text);
        if (!string.IsNullOrWhiteSpace(settings.ReplyTo)) mail.ReplyToList.Add(settings.ReplyTo.Trim());
        using var stream = file is null ? null : new MemoryStream(file.Content);
        if (file is not null) mail.Attachments.Add(new Attachment(stream!, file.Name));
        using var client = new SmtpClient(settings.SmtpServer!.Trim(), settings.SmtpPort) { EnableSsl = true };
        if (!string.IsNullOrWhiteSpace(settings.SmtpUser))
            client.Credentials = new System.Net.NetworkCredential(settings.SmtpUser.Trim(), settings.SmtpPassword);
        try { await client.SendMailAsync(mail, cancel); }
        catch (SmtpException ex) { throw new MessageSendException(ex.Message, ex); }
    }

    private async Task GraphAsync(string to, string subject, string text, MessageFile? file, CancellationToken cancel)
    {
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, $"https://login.microsoftonline.com/{settings.TenantId!.Trim()}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = settings.ClientId!.Trim(), ["client_secret"] = settings.ClientSecret!.Trim(),
                ["scope"] = "https://graph.microsoft.com/.default", ["grant_type"] = "client_credentials",
            }),
        };
        var token = JsonNode.Parse(await SendAsync(tokenRequest, cancel))?["access_token"]?.GetValue<string>()
                    ?? throw new MessageSendException("Microsoft 365 gave no sign-in token.");
        var message = new JsonObject
        {
            ["subject"] = subject,
            ["body"] = new JsonObject { ["contentType"] = "Text", ["content"] = text },
            ["toRecipients"] = Recipients(to),
        };
        if (!string.IsNullOrWhiteSpace(settings.ReplyTo)) message["replyTo"] = Recipients(settings.ReplyTo.Trim());
        if (file is not null)
            message["attachments"] = new JsonArray(new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = file.Name,
                ["contentType"] = "application/pdf", ["contentBytes"] = Convert.ToBase64String(file.Content),
            });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(settings.SendFrom!.Trim())}/sendMail")
        {
            Content = JsonContent.Create(new JsonObject { ["message"] = message }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await SendAsync(request, cancel);
    }

    /// <summary>
    /// An SMS through the SMS Gateway for Android app on the school's phone, which sends it from its SIM and splits long
    /// and Urdu messages itself. Local server: POST {address}/message; cloud server: POST {address}/messages.
    /// </summary>
    public async Task<string?> SmsAsync(string number, string text, CancellationToken cancel)
    {
        var address = settings.SmsServerUrl!.Trim().TrimEnd('/');
        var url = address + (address.Contains("/3rdparty/", StringComparison.OrdinalIgnoreCase) ? "/messages" : "/message");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new { textMessage = new { text }, phoneNumbers = new[] { "+" + number.TrimStart('+') } }),
        };
        var login = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.SmsUser!.Trim()}:{settings.SmsPassword}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", login);
        var answer = await SendAsync(request, cancel);
        JsonNode? reply;
        try { reply = JsonNode.Parse(answer); }
        catch (System.Text.Json.JsonException) { return null; }
        if (reply?["state"]?.ToString() == "Failed") throw new MessageSendException(reply["reason"]?.ToString() ?? "The phone could not send the SMS.");
        return reply?["id"]?.ToString();
    }

    private static JsonArray Recipients(string address) =>
        new(new JsonObject { ["emailAddress"] = new JsonObject { ["address"] = address } });

    private static async Task<string> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        try
        {
            using var response = await Http.SendAsync(request, cancel);
            var body = await response.Content.ReadAsStringAsync(cancel);
            if (response.IsSuccessStatusCode) return body;
            throw new MessageSendException($"{(int)response.StatusCode} {response.ReasonPhrase}: {body[..Math.Min(body.Length, 300)]}");
        }
        catch (HttpRequestException ex) { throw new MessageSendException($"Could not reach the service: {ex.Message}", ex); }
        catch (TaskCanceledException ex) when (!cancel.IsCancellationRequested) { throw new MessageSendException("The service took too long to answer.", ex); }
    }
}
