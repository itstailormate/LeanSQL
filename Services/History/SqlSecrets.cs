using System.Text.RegularExpressions;
using LeanSQL.Builder;

namespace LeanSQL.Services.History;

/// <summary>
/// Finds passwords and other secrets in SQL, so that the history does not keep that SQL. It reads the plain text and not the parsed
/// script. Thus, it also finds a password in a comment, in dynamic SQL and in a script with a syntax error. If there is a doubt, it says
/// yes: a run without its SQL is better than a password on the disk. It cannot find a password that has no usual name beside it.
/// </summary>
public static class SqlSecrets
{
    /// <summary>A name for a password, also with a number (Password2), and in Hungarian.</summary>
    private const string Password = @"(?:PASSWORD|PASSWD|PASSPHRASE|PWD|JELSZ[OÓ])\d*";

    /// <summary>The other part of a longer name: PasswordPlain, password_new, JelszoUj. <see cref="IsNoPassword"/> looks at it.</summary>
    private const string Longer = @"(?<longer>\w*)";

    /// <summary>A short name for a password. It is too usual to look for it everywhere.</summary>
    private const string Short = "(?:PASS|PW)";

    /// <summary>Spaces, new lines and comments between two words.</summary>
    private const string Gap = @"(?:\s|/\*.*?\*/|--[^\n]*\n)*";

    /// <summary>The start of a text.</summary>
    private const string Text = @"N?'";

    /// <summary>The start of a value: a text, a binary value, a variable, or a function with a text (HASHBYTES('SHA2_256', N'…')).</summary>
    private const string Value = @"(?:N?['""]|0x|@|[\w.]+\s*\((?:[^();']|\([^()']*\))*N?')";

    /// <summary>A value after a sign.</summary>
    private const string IsValue = Gap + @"(?:=|<>|!=|\+=)" + Gap + Value;

    /// <summary>The usual statements first, because the first rule that agrees gives the text for the user.</summary>
    private static readonly (Regex Pattern, Func<Match, string?> Found)[] Rules =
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
        Rule($@"{Password}[""\]]?(?:{IsValue}|\s+{Text}|\s+(?:NOT\s+)?(?:LIKE\s+|IN\s*\(\s*){Text})", _ => "a value for a password"),
        Rule($@"@(?:\w*{Password}\w*|PASS|PW)\b(?:\s+(?:AS\s+)?[\w.\[\]]+\s*(?:\([^)]*\)\s*)?)?{IsValue}", _ => "a variable with a password"),
        Rule($@"{Password}{Longer}[""\]]?(?:{IsValue}|\s+(?:NOT\s+)?(?:LIKE\s+|IN\s*\(\s*){Text})",
            m => IsNoPassword(m) ? null : "a value for a password"),
        Rule($@"(?:--|/\*)[ \t]*{Short}{InComment}", _ => Comment),
        Rule($@"--[^\n]*?(?:{Password}{Longer}|[,;/|][ \t]*{Short}){InComment}", m => IsNoPassword(m) ? null : Comment),
        Rule($@"/\*(?:[^*]|\*+[^*/])*?(?:{Password}{Longer}|[,;/|\n][ \t]*{Short}){InComment}", m => IsNoPassword(m) ? null : Comment)
    };

    private const string Comment = "a comment with a password";

    /// <summary>In a comment, the value has no quotes: "password: abc".</summary>
    private const string InComment = @"[""\]]?[ \t]*[:=][ \t]*[^\s:=]";

    /// <summary>The columns of an INSERT.</summary>
    private static readonly Regex Insert = Pattern(@"\bINSERT\b(?:\s+TOP\s*\([^()]*\))?[^;()]*\((?<columns>[^()]*)\)");

    private static readonly Regex PasswordColumn = Pattern(Password + Longer);
    private static readonly Regex Values = Pattern(@"\A[^;]*?\bVALUES\b");
    private static readonly Regex SelectList = Pattern($@"(?:\A[^;]*?|\bUNION(?:\s+ALL)?{Gap}\(?{Gap})\bSELECT\b");
    private static readonly Regex EndOfList = Pattern(@"\bFROM\b|;");
    private static readonly Regex Literal = Pattern(@"'|\b0x");

    /// <summary>The end of a name that tells about a password but does not contain one: PasswordChangedOn, password_expires_at.</summary>
    private static readonly Regex NoPassword = Pattern(@"CHANGED|EXPIR|UPDATED|(?:\A|[^P])DATE|STATUS|POLICY|SET_?(?:ON|AT)\z|\A_?ID\z|LEJ[AÁ]R|D[AÁ]TUM");

    /// <summary>What the SQL contains, as text for the user ("CREATE LOGIN … WITH PASSWORD"). Null if it contains no known secret.</summary>
    public static string? Find(string sql)
    {
        foreach (var (pattern, found) in Rules)
            for (var match = pattern.Match(sql); match.Success; match = match.NextMatch())
                if (found(match) is { } text) return text;
        return InsertsPassword(sql) ? "INSERT with a password" : null;
    }

    private static bool IsNoPassword(Match match) => NoPassword.IsMatch(match.Groups["longer"].Value);

    /// <summary>
    /// True if an INSERT has a column for a password, and values. With a SELECT, only a text at the place of that column counts. Thus, a
    /// copy from one table into another one stays in the history.
    /// </summary>
    private static bool InsertsPassword(string sql)
    {
        for (var insert = Insert.Match(sql); insert.Success;)
        {
            var next = insert.NextMatch();
            var columns = insert.Groups["columns"].Value.Split(',');
            var places = Enumerable.Range(0, columns.Length)
                .Where(i => PasswordColumn.Match(columns[i]) is { Success: true } name && !IsNoPassword(name)).ToList();
            if (places.Count > 0)
            {
                var rest = sql[(insert.Index + insert.Length)..(next.Success ? next.Index : sql.Length)];
                if (Values.IsMatch(rest) || SelectList.Split(rest).Skip(1).Any(list => HasText(list, places))) return true;
            }
            insert = next;
        }
        return false;
    }

    private static bool HasText(string selectList, IReadOnlyList<int> places)
    {
        var items = TypedValue.SplitList(selectList);
        return places.Any(i => i < items.Count && Literal.IsMatch(EndOfList.Split(items[i])[0]));
    }

    /// <summary>NonBacktracking: the time increases only with the length of the script, whatever the script contains.</summary>
    private static Regex Pattern(string pattern) =>
        new(pattern, RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>A rule that returns null for a match goes on with the next match.</summary>
    private static (Regex, Func<Match, string?>) Rule(string pattern, Func<Match, string?> found) => (Pattern(pattern), found);

    /// <summary>The words of a group in capitals, with one space between them.</summary>
    private static string Words(Match match, int group) =>
        string.Join(" ", match.Groups[group].Value.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
