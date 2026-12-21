using System.Data;
using Microsoft.Data.SqlClient;

namespace LeanSQL.Services;

/// <summary>Server level (logins, server roles) or database level (users, database roles).</summary>
public enum SecurityScope { Server, Database }

/// <summary>A login, user or role.</summary>
public sealed record PrincipalInfo(string Name, string Type, bool IsRole, bool IsFixedRole, bool IsDisabled, DateTime? Created, string? Default);

/// <summary>One permission a principal has: on what, which, GRANT / DENY / GRANT WITH GRANT, and through whom ("direct" or a role).</summary>
public sealed record PermissionRow(string Object, string Permission, string State, string Via);

/// <summary>Reads logins, users, roles, memberships and permissions from the catalog views.</summary>
public static class SecurityCatalog
{
    public static Task<List<PrincipalInfo>> GetLoginsAsync(ServerSession s) => QueryAsync(s, null, """
        SELECT name, type_desc, 0, 0, is_disabled, create_date, default_database_name
        FROM sys.server_principals
        WHERE type IN ('S','U','G','E','X','C','K') AND name NOT LIKE '##%'
        ORDER BY name;
        """, ReadPrincipal);

    public static Task<List<PrincipalInfo>> GetServerRolesAsync(ServerSession s) => QueryAsync(s, null, """
        SELECT name, type_desc, 1, is_fixed_role, 0, create_date, NULL
        FROM sys.server_principals
        WHERE type = 'R'
        ORDER BY is_fixed_role DESC, name;
        """, ReadPrincipal);

    public static Task<List<PrincipalInfo>> GetUsersAsync(ServerSession s, string database) => QueryAsync(s, database, """
        SELECT name, type_desc, 0, 0, 0, create_date, default_schema_name
        FROM sys.database_principals
        WHERE type NOT IN ('R','A') AND name NOT IN ('INFORMATION_SCHEMA','sys')
        ORDER BY name;
        """, ReadPrincipal);

    public static Task<List<PrincipalInfo>> GetDatabaseRolesAsync(ServerSession s, string database) => QueryAsync(s, database, """
        SELECT name, type_desc, 1, is_fixed_role, 0, create_date, NULL
        FROM sys.database_principals
        WHERE type = 'R'
        ORDER BY is_fixed_role DESC, name;
        """, ReadPrincipal);

    /// <summary>Every (role, member) pair of the server or of a database.</summary>
    public static Task<List<(string Role, string Member)>> GetMembershipsAsync(ServerSession s, SecurityScope scope, string? database) =>
        QueryAsync(s, scope == SecurityScope.Server ? null : database, scope == SecurityScope.Server
            ? """
              SELECT r.name, m.name FROM sys.server_role_members rm
              JOIN sys.server_principals r ON r.principal_id = rm.role_principal_id
              JOIN sys.server_principals m ON m.principal_id = rm.member_principal_id;
              """
            : """
              SELECT r.name, m.name FROM sys.database_role_members rm
              JOIN sys.database_principals r ON r.principal_id = rm.role_principal_id
              JOIN sys.database_principals m ON m.principal_id = rm.member_principal_id;
              """,
            r => (r.GetString(0), r.GetString(1)));

    /// <summary>
    /// What a database principal can do: its own permissions, those of every role it's in (through nested
    /// roles) and of public, plus what the fixed roles it's in imply (those aren't stored as permissions).
    /// </summary>
    public static async Task<List<PermissionRow>> GetDatabasePermissionsAsync(ServerSession s, string database, string principal)
    {
        var rows = await QueryAsync(s, database, """
            WITH chain AS (
                SELECT p.principal_id, CAST(N'direct' AS sysname) AS via
                FROM sys.database_principals p WHERE p.name = @name
                UNION ALL
                SELECT p.principal_id, p.name FROM sys.database_principals p WHERE p.name = N'public' AND @name <> N'public'
                UNION ALL
                SELECT rm.role_principal_id, r.name
                FROM chain c
                JOIN sys.database_role_members rm ON rm.member_principal_id = c.principal_id
                JOIN sys.database_principals r ON r.principal_id = rm.role_principal_id
            )
            SELECT DISTINCT
                CASE dp.class
                    WHEN 0 THEN N'(database)'
                    WHEN 1 THEN QUOTENAME(OBJECT_SCHEMA_NAME(dp.major_id)) + N'.' + QUOTENAME(OBJECT_NAME(dp.major_id))
                                + ISNULL(N' (' + COL_NAME(dp.major_id, NULLIF(dp.minor_id, 0)) + N')', N'')
                    WHEN 3 THEN N'SCHEMA::' + QUOTENAME(SCHEMA_NAME(dp.major_id))
                    ELSE dp.class_desc
                END,
                dp.permission_name, dp.state_desc, c.via
            FROM chain c
            JOIN sys.database_permissions dp ON dp.grantee_principal_id = c.principal_id
            WHERE dp.class <> 1 OR OBJECTPROPERTY(dp.major_id, 'IsMSShipped') = 0
            ORDER BY 1, 2
            OPTION (MAXRECURSION 32);
            SELECT DISTINCT r.name
            FROM sys.database_role_members rm
            JOIN sys.database_principals r ON r.principal_id = rm.role_principal_id AND r.is_fixed_role = 1
            JOIN sys.database_principals m ON m.principal_id = rm.member_principal_id
            WHERE m.name = @name;
            """, ReadPermission, ("@name", principal), readFixedRoles: true);
        return rows;
    }

    public static Task<List<PermissionRow>> GetServerPermissionsAsync(ServerSession s, string principal) => QueryAsync(s, null, """
        SELECT CASE sp.class WHEN 100 THEN N'(server)' ELSE sp.class_desc END, sp.permission_name, sp.state_desc, N'direct'
        FROM sys.server_permissions sp
        JOIN sys.server_principals p ON p.principal_id = sp.grantee_principal_id
        WHERE p.name = @name
        ORDER BY 1, 2;
        """, ReadPermission, ("@name", principal));

    /// <summary>What membership of a fixed database role means (SQL Server doesn't store it as permissions).</summary>
    public static IReadOnlyList<PermissionRow> FixedRolePermissions(string role) => role switch
    {
        "db_owner" => new[] { new PermissionRow("(database)", "everything (CONTROL)", "GRANT", role) },
        "db_datareader" => new[] { new PermissionRow("(all tables and views)", "SELECT", "GRANT", role) },
        "db_datawriter" => new[] { new PermissionRow("(all tables and views)", "INSERT, UPDATE, DELETE", "GRANT", role) },
        "db_denydatareader" => new[] { new PermissionRow("(all tables and views)", "SELECT", "DENY", role) },
        "db_denydatawriter" => new[] { new PermissionRow("(all tables and views)", "INSERT, UPDATE, DELETE", "DENY", role) },
        "db_ddladmin" => new[] { new PermissionRow("(database)", "create, alter and drop objects", "GRANT", role) },
        "db_securityadmin" => new[] { new PermissionRow("(database)", "manage roles and permissions", "GRANT", role) },
        "db_accessadmin" => new[] { new PermissionRow("(database)", "add and remove users", "GRANT", role) },
        "db_backupoperator" => new[] { new PermissionRow("(database)", "BACKUP DATABASE, BACKUP LOG", "GRANT", role) },
        _ => Array.Empty<PermissionRow>()
    };

    // ───────────────────────────── plumbing ─────────────────────────────

    private static PrincipalInfo ReadPrincipal(SqlDataReader r) => new(
        r.GetString(0),
        Friendly(r.GetString(1)),
        Convert.ToBoolean(r.GetValue(2)),
        Convert.ToBoolean(r.GetValue(3)),
        Convert.ToBoolean(r.GetValue(4)),
        r.IsDBNull(5) ? null : r.GetDateTime(5),
        r.IsDBNull(6) ? null : r.GetString(6));

    private static PermissionRow ReadPermission(SqlDataReader r) =>
        new(r.IsDBNull(0) ? "" : r.GetString(0), r.GetString(1), r.GetString(2).Replace('_', ' '), r.GetString(3));

    /// <summary>SQL_LOGIN → SQL login, EXTERNAL_USER → Entra user, …</summary>
    private static string Friendly(string typeDesc) => typeDesc switch
    {
        "SQL_LOGIN" => "SQL login",
        "WINDOWS_LOGIN" => "Windows login",
        "WINDOWS_GROUP" => "Windows group",
        "SQL_USER" => "SQL user",
        "WINDOWS_USER" => "Windows user",
        "EXTERNAL_LOGIN" => "Entra login",
        "EXTERNAL_USER" => "Entra user",
        "EXTERNAL_GROUPS" => "Entra group",
        "SERVER_ROLE" => "server role",
        "DATABASE_ROLE" => "database role",
        "CERTIFICATE_MAPPED_LOGIN" or "CERTIFICATE_MAPPED_USER" => "certificate",
        "ASYMMETRIC_KEY_MAPPED_LOGIN" or "ASYMMETRIC_KEY_MAPPED_USER" => "asymmetric key",
        _ => typeDesc.ToLowerInvariant().Replace('_', ' ')
    };

    private static async Task<List<T>> QueryAsync<T>(ServerSession s, string? database, string sql, Func<SqlDataReader, T> read,
        (string Name, string Value)? parameter = null, bool readFixedRoles = false)
    {
        var list = new List<T>();
        await using var conn = s.CreateConnection(database);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn);
        if (parameter is { } p) cmd.Parameters.Add(p.Name, SqlDbType.NVarChar, 128).Value = p.Value;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(read(r));
        if (readFixedRoles && list is List<PermissionRow> permissions && await r.NextResultAsync())
            while (await r.ReadAsync())
                permissions.AddRange(FixedRolePermissions(r.GetString(0)));
        return list;
    }
}

/// <summary>The T-SQL for security changes. Every change is shown to the user as this script before it runs.</summary>
public static class SecurityScript
{
    public static string AddMember(SecurityScope scope, string role, string member) =>
        $"ALTER {(scope == SecurityScope.Server ? "SERVER ROLE" : "ROLE")} {Metadata.Quote(role)} ADD MEMBER {Metadata.Quote(member)};";

    public static string DropMember(SecurityScope scope, string role, string member) =>
        $"ALTER {(scope == SecurityScope.Server ? "SERVER ROLE" : "ROLE")} {Metadata.Quote(role)} DROP MEMBER {Metadata.Quote(member)};";

    public static string EnableLogin(string login, bool enabled) =>
        $"ALTER LOGIN {Metadata.Quote(login)} {(enabled ? "ENABLE" : "DISABLE")};";

    /// <summary>The statements in one transaction (all or nothing), in the right database.</summary>
    public static string Transaction(IEnumerable<string> statements, string? database) =>
        (database != null ? $"USE {Metadata.Quote(database)};\n" : "") +
        "SET XACT_ABORT ON;\nBEGIN TRANSACTION;\n" +
        string.Concat(statements.Select(s => "    " + s + "\n")) +
        "COMMIT TRANSACTION;\n";
}
