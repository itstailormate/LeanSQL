using LeanSQL.Services.History;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The SQL that the history does not keep, because it contains a password.</summary>
public class SqlSecretsTests
{
    [Theory]
    [InlineData("CREATE LOGIN report_reader WITH PASSWORD = 'abc';", "CREATE LOGIN … WITH PASSWORD")]
    [InlineData("alter login [x]\n  with password = N'abc', default_database = [Shop]", "ALTER LOGIN … WITH PASSWORD")]
    [InlineData("CREATE LOGIN x WITH PASSWORD = 0x0200AB HASHED", "CREATE LOGIN … WITH PASSWORD")]
    [InlineData("CREATE LOGIN x WITH PASSWORD 'abc'", "CREATE LOGIN … WITH PASSWORD")] // the = is missing: it does not run, but it is a password
    [InlineData("CREATE LOGIN x WITH PASSWORD /* new */ = -- soon\n 'abc'", "CREATE LOGIN … WITH PASSWORD")]
    [InlineData("-- CREATE LOGIN x WITH PASSWORD = 'abc'\nSELECT 1", "CREATE LOGIN … WITH PASSWORD")]
    [InlineData("EXEC('CREATE USER x WITH PASSWORD = ''abc''')", "CREATE USER … WITH PASSWORD")]
    [InlineData("CREATE APPLICATION  ROLE x WITH PASSWORD = 'abc'", "CREATE APPLICATION ROLE … WITH PASSWORD")]
    [InlineData("OPEN MASTER KEY DECRYPTION BY PASSWORD = 'abc'", "DECRYPTION BY PASSWORD")]
    [InlineData("CREATE DATABASE SCOPED CREDENTIAL c WITH IDENTITY = 'x', SECRET = 'abc'", "SECRET = …")]
    [InlineData("EXEC sp_addlogin 'x', 'abc'", "sp_addlogin")]
    [InlineData("SELECT EncryptByPassPhrase('abc', Name) FROM dbo.People", "ENCRYPTBYPASSPHRASE(…)")]
    [InlineData("SELECT * FROM OPENDATASOURCE('MSOLEDBSQL', 'Server=s;User ID=x;Password=abc').a.b.c", "a connection string with a password")]
    [InlineData("SELECT * FROM OPENROWSET('MSOLEDBSQL', 'Server=s;UID=x;PWD=abc;', 'SELECT 1')", "a connection string with a password")]
    [InlineData("SELECT * FROM OPENROWSET('MSOLEDBSQL', 'server'; 'sa'; 'abc', 'SELECT 1')", "OPENROWSET with a password")]
    [InlineData("SELECT 'https://x.blob.core.windows.net/a?sv=1&sig=abc'", "a storage key")]
    [InlineData("EXEC dbo.AddUser @name = 'x', @password = 'abc'", "a value for a password")]
    [InlineData("UPDATE dbo.AppUsers SET [Password] = 'abc' WHERE Id = 1", "a value for a password")]
    [InlineData("DECLARE @pwd nvarchar(50) = N'abc'; SELECT 1", "a variable with a password")]
    [InlineData("INSERT INTO dbo.AppUsers (Name, Password) VALUES ('anna', 'abc')", "INSERT with a password")]
    [InlineData("INSERT dbo.AppUsers ([UserPassword], Name)\nVALUES ('abc', 'anna')", "INSERT with a password")]
    [InlineData("UPDATE dbo.AppUsers SET Password = HASHBYTES('SHA2_256', N'abc') WHERE Id = 1", "a value for a password")]
    [InlineData("UPDATE dbo.AppUsers SET Password = CONVERT(varbinary(64), 'abc') WHERE Id = 1", "a value for a password")]
    [InlineData("SELECT * FROM dbo.AppUsers WHERE Password IN ('abc', 'def')", "a value for a password")]
    [InlineData("SELECT * FROM dbo.AppUsers WHERE Password NOT LIKE 'abc%'", "a value for a password")]
    [InlineData("SELECT * FROM dbo.AppUsers WHERE Password <> 'abc'", "a value for a password")]
    [InlineData("UPDATE dbo.Users SET [Jelszó] = N'abc'", "a value for a password")]
    [InlineData("DECLARE @PasswordNew nvarchar(50); SET @PasswordNew = N'abc'", "a variable with a password")]
    [InlineData("EXEC dbo.Login @user = 'x', @pass = 'abc'", "a variable with a password")]
    [InlineData("DECLARE @pw nvarchar(50) = 'abc'", "a variable with a password")]
    [InlineData("EXEC sp_change_users_login 'Auto_Fix', 'mary', NULL, 'abc'", "sp_change_users_login")]
    [InlineData("EXEC xp_cmdshell 'sqlcmd -S srv -U sa -P abc'", "xp_cmdshell with a password")]
    [InlineData("EXEC dbo.X @json = N'{\"user\":\"x\",\"password\":\"abc\"}'", "JSON with a password")]
    public void A_password_is_found(string sql, string found) => Assert.Equal(found, SqlSecrets.Find(sql));

    [Theory]
    [InlineData("SELECT TOP 100 * FROM dbo.Orders WHERE Country = 'HU'")]
    [InlineData("SELECT * FROM sys.columns WHERE name = 'password'")]
    [InlineData("SELECT * FROM sys.columns WHERE name LIKE '%password%' AND object_id = 5")]
    [InlineData("SELECT a.Id FROM dbo.A AS a JOIN dbo.B AS b ON a.Password = b.Password")]
    [InlineData("SELECT Id, PasswordChangedOn FROM dbo.AppUsers WHERE PasswordChangedOn >= '2026-01-01'")]
    [InlineData("CREATE LOGIN [CORP\\anna] FROM WINDOWS")]
    [InlineData("ALTER LOGIN report_reader DISABLE")]
    [InlineData("INSERT INTO dbo.Copy (Name, Password) SELECT Name, Password FROM dbo.AppUsers")]
    [InlineData("INSERT INTO dbo.Passwords (Id, Name) VALUES (1, 'x')")]
    [InlineData("SELECT * FROM dbo.A WHERE X = @pwd AND Y = 'a'")]
    [InlineData("SELECT @pwCount = 5")]
    [InlineData("EXEC xp_cmdshell 'dir c:\\'")]
    [InlineData("")]
    public void Other_SQL_stays(string sql) => Assert.Null(SqlSecrets.Find(sql));
}
