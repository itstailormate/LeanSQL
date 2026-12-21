using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Models;

public enum AuthKind
{
    Windows,
    SqlLogin,
    EntraMfa,
    EntraPassword
}

/// <summary>TLS for the connection: Optional (server decides), Mandatory, or Strict (TDS 8, always validates the certificate).</summary>
public enum EncryptMode
{
    Optional,
    Mandatory,
    Strict
}

/// <summary>
/// Everything needed to open a connection, except the password.
/// Saved as-is for favourites; passwords go to Windows Credential Manager.
/// </summary>
public sealed class ConnectionProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Server { get; set; } = "";
    public AuthKind Auth { get; set; } = AuthKind.Windows;
    public string UserName { get; set; } = "";
    public string Database { get; set; } = "";
    public EncryptMode Encryption { get; set; } = EncryptMode.Mandatory;
    public bool TrustServerCertificate { get; set; }

    /// <summary>Network packet size in bytes; 0 = driver default (8,000). Larger packets can help big results on slow links.</summary>
    public int PacketSize { get; set; }

    /// <summary>Always Encrypted: decrypt protected columns (needs access to the column master key).</summary>
    public bool AlwaysEncrypted { get; set; }

    /// <summary>Reads the on/off "Encrypt" flag of favourites saved by v1.0–1.1; never written.</summary>
    [JsonPropertyName("Encrypt"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyEncrypt
    {
        get => null;
        set { if (value is bool on) Encryption = on ? EncryptMode.Mandatory : EncryptMode.Optional; }
    }
    public bool RememberPassword { get; set; }

    [JsonIgnore]
    public bool NeedsPassword => Auth is AuthKind.SqlLogin or AuthKind.EntraPassword;

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Server : Name;

    [JsonIgnore]
    public string AuthLabel => Auth switch
    {
        AuthKind.Windows => "Windows",
        AuthKind.SqlLogin => RememberPassword ? "SQL login · password saved" : "SQL login",
        AuthKind.EntraMfa => "Entra MFA",
        AuthKind.EntraPassword => RememberPassword ? "Entra password · saved" : "Entra password",
        _ => ""
    };

    [JsonIgnore]
    public string Description
    {
        get
        {
            var parts = new List<string> { Server };
            if (!string.IsNullOrWhiteSpace(Database)) parts.Add(Database);
            if (Auth != AuthKind.Windows && !string.IsNullOrWhiteSpace(UserName)) parts.Add(UserName);
            if (AlwaysEncrypted) parts.Add("Always Encrypted");
            if (PacketSize > 0) parts.Add($"{PacketSize / 1024} KB packets");
            return string.Join(" · ", parts);
        }
    }

    public ConnectionProfile Clone() => (ConnectionProfile)MemberwiseClone();

    /// <summary>
    /// The same server reached as the same login: same server (however it's written: case, tcp:, the default
    /// port, localhost / . / (local)), same sign-in type and, except for Windows sign-in, the same user.
    /// The same server as another user is a different connection (it sees different things).
    /// </summary>
    public bool SameConnectionAs(ConnectionProfile other) =>
        NormalizeServer(Server) == NormalizeServer(other.Server) &&
        Auth == other.Auth &&
        (Auth == AuthKind.Windows || string.Equals(UserName.Trim(), other.UserName.Trim(), StringComparison.OrdinalIgnoreCase));

    internal static string NormalizeServer(string server)
    {
        var s = server.Trim().ToLowerInvariant();
        if (s.StartsWith("tcp:")) s = s[4..];
        if (s.EndsWith(",1433")) s = s[..^5];
        var slash = s.IndexOf('\\');
        var (host, instance) = slash < 0 ? (s, "") : (s[..slash], s[slash..]);
        if (host is "." or "(local)" or "127.0.0.1" or "::1" or "(localdb)") host = host == "(localdb)" ? host : "localhost";
        return host + instance;
    }

    public string BuildConnectionString(string? password, string? database = null)
    {
        var b = new SqlConnectionStringBuilder
        {
            DataSource = Server,
            Encrypt = Encryption switch
            {
                EncryptMode.Optional => SqlConnectionEncryptOption.Optional,
                EncryptMode.Strict => SqlConnectionEncryptOption.Strict,
                _ => SqlConnectionEncryptOption.Mandatory
            },
            TrustServerCertificate = TrustServerCertificate,
            ColumnEncryptionSetting = AlwaysEncrypted
                ? SqlConnectionColumnEncryptionSetting.Enabled
                : SqlConnectionColumnEncryptionSetting.Disabled,
            ApplicationName = "LeanSQL",
            ConnectTimeout = 15
        };

        if (PacketSize > 0) b.PacketSize = Math.Clamp(PacketSize, 512, 32_767);

        var db = string.IsNullOrWhiteSpace(database) ? Database : database;
        if (!string.IsNullOrWhiteSpace(db)) b.InitialCatalog = db;

        switch (Auth)
        {
            case AuthKind.Windows:
                b.IntegratedSecurity = true;
                break;
            case AuthKind.SqlLogin:
                b.UserID = UserName;
                b.Password = password ?? "";
                break;
            case AuthKind.EntraMfa:
                // No Authentication keyword: the token comes from EntraAuth via AccessTokenCallback
                // (see ServerSession). Allow time for the browser sign-in on the first connection.
                b.ConnectTimeout = 120;
                break;
            case AuthKind.EntraPassword:
#pragma warning disable CS0618 // Microsoft deprecated this flow; still supported and requested.
                b.Authentication = SqlAuthenticationMethod.ActiveDirectoryPassword;
#pragma warning restore CS0618
                b.UserID = UserName;
                b.Password = password ?? "";
                break;
        }

        return b.ConnectionString;
    }
}
