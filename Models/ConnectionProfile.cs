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

/// <summary>TLS for the connection: Optional (the server selects), Mandatory, or Strict (TDS 8, always validates the certificate).</summary>
public enum EncryptMode
{
    Optional,
    Mandatory,
    Strict
}

/// <summary>
/// All data necessary to open a connection, but not the password.
/// The app saves it without a change for favourites. Passwords go to Windows Credential Manager.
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

    /// <summary>
    /// The network packet size in bytes. 0 = the driver default (8,000). Larger packets can make large results faster
    /// on slow links.
    /// </summary>
    public int PacketSize { get; set; }

    /// <summary>Always Encrypted: decrypt the protected columns. This needs access to the column master key.</summary>
    public bool AlwaysEncrypted { get; set; }

    /// <summary>Reads the on/off "Encrypt" flag of favourites that v1.0–1.1 saved. The app does not write this flag.</summary>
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
    /// The same server with the same login. Different text can name the same server (case, tcp:, the default
    /// port, localhost / . / (local)). The sign-in type is the same. For all sign-in types but Windows, the user is the same.
    /// The same server with a different user is a different connection, because it sees different data.
    /// </summary>
    public bool SameConnectionAs(ConnectionProfile other) =>
        NormalizeServer(Server) == NormalizeServer(other.Server) &&
        Auth == other.Auth &&
        (Auth == AuthKind.Windows || string.Equals(UserName.Trim(), other.UserName.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The name for a second favourite that the user made from <paramref name="original"/>. If the user did not change the name, two
    /// favourites would have the same one, and "Sales (prod)" would open the wrong server.
    /// </summary>
    public string NameBeside(ConnectionProfile original) =>
        !string.Equals(DisplayName, original.DisplayName, StringComparison.OrdinalIgnoreCase) ? DisplayName
        : NormalizeServer(Server) != NormalizeServer(original.Server) ? Server
        : $"{DisplayName} ({(UserName.Length > 0 ? UserName : AuthLabel)})";

    internal static string NormalizeServer(string server)
    {
        var s = server.Trim().ToLowerInvariant();
        if (s.StartsWith("tcp:")) s = s[4..];
        if (s.EndsWith(",1433")) s = s[..^5];
        var slash = s.IndexOf('\\');
        var (host, instance) = slash < 0 ? (s, "") : (s[..slash], s[slash..]);
        if (host is "." or "(local)" or "127.0.0.1" or "::1") host = "localhost";
        return host + instance;
    }

    /// <param name="pooled">False: the connection really closes when the app closes it. The pool would keep it for some minutes.</param>
    public string BuildConnectionString(string? password, string? database = null, bool pooled = true)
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
            Pooling = pooled,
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
                // There is no Authentication keyword. The token comes from EntraAuth through AccessTokenCallback
                // (refer to ServerSession). Give time for the browser sign-in on the first connection.
                b.ConnectTimeout = 120;
                break;
            case AuthKind.EntraPassword:
#pragma warning disable CS0618 // Microsoft deprecated this flow. It is still supported, and users ask for it.
                b.Authentication = SqlAuthenticationMethod.ActiveDirectoryPassword;
#pragma warning restore CS0618
                b.UserID = UserName;
                b.Password = password ?? "";
                break;
        }

        return b.ConnectionString;
    }
}
