using System.Text.RegularExpressions;

namespace LeanSQL.Services.History;

/// <summary>
/// Finds passwords and other secrets in SQL, so that the history does not keep that SQL. It reads the plain text and not the parsed
/// script. Thus, it also finds a password in a comment, in dynamic SQL and in a script with a syntax error. If there is a doubt, it says
/// yes: a run without its SQL is better than a password on the disk. It cannot find a password that has no usual name beside it. Pure.
/// </summary>
public static class SqlSecrets
{
    /// <summary>A name for a password, also with a number (Password2), and in Hungarian.</summary>
    private const string Password = @"(?:PASSWORD|PASSWD|PASSPHRASE|PWD|JELSZ[OÓ])\d*";

    /// <summary>Spaces, new lines and comments between two words.</summary>
    private const string Gap = @"(?:\s|/\*.*?\*/|--[^\n]*\n)*";

    /// <summary>The start of a text.</summary>
    private const string Text = @"N?'";

    /// <summary>The start of a value: a text, a binary value, a variable, or a function with a text (HASHBYTES('SHA2_256', N'…')).</summary>
    private const string Value = @"(?:N?['""]|0x|@|[\w.]+\s*\((?:[^();']|\([^()']*\))*N?')";

    /// <summary>A value after a sign.</summary>
    private const string IsValue = Gap + @"(?:=|<>|!=|\+=)" + Gap + Value;

    /// <summary>The usual statements first, because the first rule that agrees gives the text for the user.</summary>
    private static readonly (Regex Pattern, Func<Match, string> Found)[] Rules =
    {
        Rule($@"\b(CREATE|ALTER)\s+(LOGIN|USER|APPLICATION\s+ROLE)\b[^;]*?\b{Password}(?:{IsValue}|\s+{Text})",
            m => $"{Words(m, 1)} {Words(m, 2)} … WITH PASSWORD"),
        Rule(@"\b(ENCRYPTION|DECRYPTION)\s+BY\s+PASSWORD\b", m => $"{Words(m, 1)} BY PASSWORD"),
        Rule($@"\b(SECRET|KEY_SOURCE)\b{IsValue}", m => $"{Words(m, 1)} = …"),
        Rule(@"\b(sp_addlogin|sp_password|sp_addlinkedsrvlogin|sp_addapprole|sp_setapprole|sp_approlepassword|" +
             @"sp_control_dbmasterkey_password|sp_xp_cmdshell_proxy_account)\b", m => m.Groups[1].Value.ToLowerInvariant()),
        Rule(@"\bsp_change_users_login\b[^;]*?'AUTO_FIX'", _ => "sp_change_users_login"),
        Rule(@"\bxp_cmdshell\b[^;]*?(?:\s-P\s*[^\s']|/USER:)", _ => "xp_cmdshell with a password"),
        Rule(@"\b(ENCRYPTBYPASSPHRASE|DECRYPTBYPASSPHRASE|PWDENCRYPT|PWDCOMPARE)\s*\(", m => $"{Words(m, 1)}(…)"),
        Rule($@"['"";]\s*{Password}\s*=\s*[^\s;'""]", _ => "a connection string with a password"),
        Rule(@"\bOPENROWSET\s*\(\s*N?'[^']*'\s*,\s*N?'[^']*'\s*;", _ => "OPENROWSET with a password"),
        Rule(@"\bACCOUNTKEY\s*=|[?&]sig=", _ => "a storage key"),
        Rule($@"{Password}\w*""\s*:\s*""[^""]", _ => "JSON with a password"),
        Rule($@"\bINSERT\b[^;()]*\([^()]*{Password}[""\]]?\s*[,)][^;]*?\bVALUES\b", _ => "INSERT with a password"),
        Rule($@"{Password}[""\]]?(?:{IsValue}|\s+{Text}|\s+(?:NOT\s+)?(?:LIKE\s+|IN\s*\(\s*){Text})", _ => "a value for a password"),
        Rule($@"@(?:\w*{Password}\w*|PASS|PW)\b(?:\s+(?:AS\s+)?[\w.\[\]]+\s*(?:\([^)]*\)\s*)?)?{IsValue}", _ => "a variable with a password")
    };

    /// <summary>What the SQL contains, as text for the user ("CREATE LOGIN … WITH PASSWORD"). Null if it contains no known secret.</summary>
    public static string? Find(string sql)
    {
        foreach (var (pattern, found) in Rules)
            if (pattern.Match(sql) is { Success: true } match) return found(match);
        return null;
    }

    /// <summary>NonBacktracking: the time increases only with the length of the script, whatever the script contains.</summary>
    private static (Regex, Func<Match, string>) Rule(string pattern, Func<Match, string> found) =>
        (new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline), found);

    /// <summary>The words of a group in capitals, with one space between them.</summary>
    private static string Words(Match match, int group) =>
        string.Join(" ", match.Groups[group].Value.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
