using System.Net;
using System.Net.Sockets;
using Krypton.Toolkit;
using Microsoft.Data.SqlClient;

namespace ArqamBase.App.Core;

/// <summary>
/// Before the sign-in window: is the database server reachable at all? (Sign-in itself checks the logins.)
/// Finds the server by name, then knocks on SQL Server's port, each with a short time limit.
/// </summary>
public static class ConnectionCheck
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);

    /// <summary>Null when the server answers, otherwise what is wrong in plain words.</summary>
    public static string? Problem(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
            return "No database is set up for this computer (ConnectionString in appsettings.json is empty).";

        string dataSource;
        try { dataSource = new SqlConnectionStringBuilder(config.ConnectionString).DataSource; }
        catch (ArgumentException) { return "The database settings in appsettings.json are not valid."; }

        var (host, port) = Parse(dataSource);
        if (host is "." or "(local)" or "localhost" or "127.0.0.1") host = "localhost";

        IPAddress[] addresses;
        try
        {
            var lookup = Dns.GetHostAddressesAsync(host);
            if (!lookup.Wait(Limit)) return $"The server {host} could not be found on the network (no answer in time).";
            addresses = lookup.Result;
        }
        catch (AggregateException) { return $"The server {host} could not be found on the network."; }
        if (addresses.Length == 0) return $"The server {host} could not be found on the network.";

        if (port is null) return null; // a named instance without a port: its port is only known to SQL Server Browser; sign-in will tell
        using var client = new TcpClient();
        try
        {
            var connect = client.ConnectAsync(addresses, port.Value);
            if (!connect.Wait(Limit))
                return $"The server {host} was found, but the database service (SQL Server, port {port}) is not answering.";
        }
        catch (AggregateException)
        {
            return $"The server {host} was found, but the database service (SQL Server, port {port}) is not answering.";
        }
        return null;
    }

    /// <summary>"tcp:DAS-SVR,1433" → (DAS-SVR, 1433); "DAS-SVR" → (DAS-SVR, 1433); "DAS-SVR\SQL2" → (DAS-SVR, null).</summary>
    internal static (string Host, int? Port) Parse(string dataSource)
    {
        var s = dataSource.Trim();
        if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        int? port = null;
        var comma = s.IndexOf(',');
        if (comma >= 0)
        {
            if (int.TryParse(s[(comma + 1)..].Trim(), out var p)) port = p;
            s = s[..comma];
        }
        var slash = s.IndexOf('\\');
        if (slash >= 0) s = s[..slash];
        else port ??= 1433;
        return (s.Trim(), port);
    }

    /// <summary>Checks until the server answers; on a problem shows a warning with Retry and Cancel. False: the user gave up.</summary>
    public static bool EnsureReachable(AppConfig config)
    {
        while (true)
        {
            string? problem;
            Cursor.Current = Cursors.WaitCursor;
            try { problem = Problem(config); }
            finally { Cursor.Current = Cursors.Default; }
            if (problem is null) return true;

            var answer = KryptonMessageBox.Show(
                $"ArqamBase cannot connect to the database.\n\n{problem}\n\n" +
                "Please check that:\n" +
                "  •  this computer is connected to the school network,\n" +
                $"  •  the server {config.ServerMachine} is switched on,\n" +
                "  •  the SQL Server service is running on it.\n\n" +
                $"Database: {config.Database} on {config.Server}\n\n" +
                "Click Retry to try again, or Cancel to close ArqamBase.",
                "No database connection",
                KryptonMessageBoxButtons.RetryCancel, KryptonMessageBoxIcon.Warning);
            if (answer != DialogResult.Retry) return false;
        }
    }
}
