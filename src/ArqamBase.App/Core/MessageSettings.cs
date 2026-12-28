using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArqamBase.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ArqamBase.App.Core;

/// <summary>The two schools, each with its own WhatsApp. The numbers are those of the Branches table.</summary>
public enum SchoolSide { Girls = 1, Boys = 2 }

/// <summary>One WhatsApp number's connection.</summary>
public sealed class WhatsAppAccount
{
    public string Provider { get; set; } = MessageSettings.WppConnect;

    /// <summary>The own gateway's address, for example http://localhost:21465. Only used by the own gateway.</summary>
    public string? ServerUrl { get; set; } = "http://localhost:21465";
    public string? Instance { get; set; }
    public string? ApiKey { get; set; }

    public bool Ready => !string.IsNullOrWhiteSpace(Instance) && !string.IsNullOrWhiteSpace(ApiKey)
                         && (Provider != MessageSettings.WppConnect || Uri.TryCreate(ServerUrl?.Trim(), UriKind.Absolute, out _));
}

/// <summary>
/// The WhatsApp, email and SMS accounts, and which school's WhatsApp each section uses. Entered once by an Admin and kept in the
/// database (tblMessageSettings) for every computer, encrypted by the app. The encryption keeps the keys out of sight in SQL Server
/// and in backups; it does not protect them from someone who has both the database and this program.
/// </summary>
public sealed class MessageSettings
{
    public const string WppConnect = "Own gateway (WPPConnect)", GreenApi = "GreenAPI", WaApi = "waapi.app", Microsoft365 = "Microsoft 365 app registration", Smtp = "SMTP mail server";

    public WhatsAppAccount Girls { get; set; } = new();
    public WhatsAppAccount Boys { get; set; } = new();

    /// <summary>Whose WhatsApp each section uses, by route (see <see cref="DepartmentRoute"/> and <see cref="StaffRoute"/>).</summary>
    public Dictionary<string, SchoolSide> Routes { get; set; } = [];

    public string EmailSignIn { get; set; } = Microsoft365;
    public string? SendFrom { get; set; }
    public string? ReplyTo { get; set; }
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string? SmtpServer { get; set; }
    public int SmtpPort { get; set; } = 587;
    public string? SmtpUser { get; set; }
    public string? SmtpPassword { get; set; }

    /// <summary>
    /// The SMS Gateway for Android app on the school's phone: its local address (e.g. http://192.168.1.50:8080)
    /// or https://api.sms-gate.app/3rdparty/v1 for its cloud server, with the username and password the app shows.
    /// </summary>
    public string? SmsServerUrl { get; set; }
    public string? SmsUser { get; set; }
    public string? SmsPassword { get; set; }

    /// <summary>Everything goes to the test number and address instead. Always on except on the live database.</summary>
    public bool TestMode { get; set; } = true;
    public string? TestNumber { get; set; }
    public string? TestEmail { get; set; }

    /// <summary>These are this computer's own settings from before they were kept in the database; nothing is saved there yet.</summary>
    internal bool FromComputer { get; private set; }

    /// <summary>Why the settings could not be read, or null. They are then empty and must not be saved over the real ones.</summary>
    internal string? LoadError { get; private set; }

    public bool SmsReady => Uri.TryCreate(SmsServerUrl?.Trim(), UriKind.Absolute, out _) && !string.IsNullOrWhiteSpace(SmsUser) && !string.IsNullOrWhiteSpace(SmsPassword);

    public bool EmailReady => !string.IsNullOrWhiteSpace(SendFrom) && (EmailSignIn == Smtp
        ? !string.IsNullOrWhiteSpace(SmtpServer)
        : !string.IsNullOrWhiteSpace(TenantId) && !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret));

    // ----- Which WhatsApp -----

    /// <summary>The route of people with no class or campus.</summary>
    public const string OtherRoute = "";

    /// <summary>The route of a student, by the department of the class.</summary>
    public static string DepartmentRoute(int? departmentId) => departmentId is int d ? $"D{d}" : OtherRoute;

    /// <summary>The route of a staff member, by campus.</summary>
    public static string StaffRoute(int? schoolId) => schoolId is int s ? $"S{s}" : OtherRoute;

    public WhatsAppAccount WhatsApp(SchoolSide side) => side == SchoolSide.Boys ? Boys : Girls;

    /// <summary>Whose WhatsApp a route uses. A computer's own earlier settings have one account, which everything uses.</summary>
    public SchoolSide SideOf(string route) => FromComputer ? SchoolSide.Girls : Routes.GetValueOrDefault(route, SchoolSide.Girls);

    /// <summary>Whose WhatsApp a message goes from: the one the user chose, else its section's.</summary>
    public SchoolSide SideOf(MessageRow row) => row.ChosenSide ?? SideOf(row.Route);

    // ----- Reading and saving -----

    /// <summary>
    /// Reads the settings from the database. Until an Admin has saved them there, this computer's own earlier settings are used.
    /// Never throws for a database that cannot be read: see <see cref="LoadError"/>.
    /// </summary>
    public static MessageSettings Load(AppConfig config, UserSession session)
    {
        try
        {
            using var db = config.CreateContext(session);
            byte[]? data = null;
            try { data = db.MessageSettings.AsNoTracking().Where(x => x.Id == 1).Select(x => x.Data).FirstOrDefault(); }
            catch (SqlException ex) when (ex.Number == 208) { } // the table is not installed on this database yet
            var settings = data is null ? LoadFromComputer() : Decrypt(data);
            // A section nobody has set uses the WhatsApp of the school it belongs to.
            foreach (var d in db.Departments.AsNoTracking().Select(d => new { d.Id, d.SchoolId }).ToList())
                settings.Routes.TryAdd(DepartmentRoute(d.Id), Side(d.SchoolId));
            foreach (var id in db.Schools.AsNoTracking().Select(s => s.Id).ToList())
                settings.Routes.TryAdd(StaffRoute(id), Side(id));
            return settings;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or CryptographicException or JsonException)
        {
            return new MessageSettings { LoadError = $"The message settings could not be read: {ex.GetBaseException().Message}" };
        }
    }

    private static SchoolSide Side(int? schoolId) => schoolId == (int)SchoolSide.Boys ? SchoolSide.Boys : SchoolSide.Girls;

    public void Save(AppConfig config, UserSession session)
    {
        if (LoadError is not null) throw new InvalidOperationException(LoadError);
        using var db = config.CreateContext(session);
        var row = db.MessageSettings.FirstOrDefault(x => x.Id == 1);
        if (row is null) db.MessageSettings.Add(row = new MessageSettingsRow { Id = 1 });
        row.Data = Encrypt(this);
        row.UpdatedBy = session.UserName;
        row.UpdatedOn = DateTime.Now;
        db.SaveChanges();
        FromComputer = false;
    }

    // Version byte, nonce, tag, then the encrypted JSON.
    private const byte Version = 1;
    private const int NonceSize = 12, TagSize = 16;
    private static readonly byte[] Key = SHA256.HashData(Encoding.UTF8.GetBytes("ArqamBase.MessageSettings.v1:9c1f5f0e-6a41-4f0b-9d5e-2b7c8e3a4d16"));

    private static byte[] Encrypt(MessageSettings settings)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(settings);
        var data = new byte[1 + NonceSize + TagSize + plain.Length];
        data[0] = Version;
        var nonce = data.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key, TagSize);
        aes.Encrypt(nonce, plain, data.AsSpan(1 + NonceSize + TagSize), data.AsSpan(1 + NonceSize, TagSize));
        return data;
    }

    private static MessageSettings Decrypt(byte[] data)
    {
        if (data.Length <= 1 + NonceSize + TagSize || data[0] != Version) throw new CryptographicException("they were saved by a newer version of the program.");
        var plain = new byte[data.Length - 1 - NonceSize - TagSize];
        using var aes = new AesGcm(Key, TagSize);
        aes.Decrypt(data.AsSpan(1, NonceSize), data.AsSpan(1 + NonceSize + TagSize), data.AsSpan(1 + NonceSize, TagSize), plain);
        return JsonSerializer.Deserialize<MessageSettings>(plain) ?? new MessageSettings();
    }

    // ----- This computer's own settings, from before they were kept in the database -----

    /// <summary>The one WhatsApp account of the earlier settings.</summary>
    private sealed record OldWhatsApp(string? WhatsAppProvider, string? ServerUrl, string? Instance, string? ApiKey);

    private static MessageSettings LoadFromComputer()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArqamBase", "messaging.bin");
        try
        {
            if (!File.Exists(path)) return new MessageSettings { FromComputer = true };
            var json = ProtectedData.Unprotect(File.ReadAllBytes(path), Encoding.UTF8.GetBytes("ArqamBase.Messages"), DataProtectionScope.CurrentUser);
            var settings = JsonSerializer.Deserialize<MessageSettings>(json) ?? new MessageSettings();
            if (JsonSerializer.Deserialize<OldWhatsApp>(json) is { } old)
                settings.Girls = new WhatsAppAccount { Provider = old.WhatsAppProvider ?? WppConnect, ServerUrl = old.ServerUrl, Instance = old.Instance, ApiKey = old.ApiKey };
            settings.FromComputer = true;
            return settings;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            return new MessageSettings { FromComputer = true };
        }
    }
}
