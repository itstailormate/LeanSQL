using System.IO;
using System.Text;
using LeanSQL.Views;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>A .sql file: the letters are correct in each encoding, and Save does not replace a change from outside without a question.</summary>
public class SqlFileTests
{
    private const string Sql = "SELECT N'Szűcs őszi' AS x;\r\n";

    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;

    private static byte[] Bytes(Encoding encoding, string text = Sql) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();

    // ───────────────────────────── encoding ─────────────────────────────

    public static TheoryData<string, Encoding> UnicodeEncodings => new()
    {
        { "UTF-8", new UTF8Encoding(false) },
        { "UTF-8 with BOM", new UTF8Encoding(true) },
        { "UTF-16", new UnicodeEncoding(bigEndian: false, byteOrderMark: true) },
        { "UTF-16 big endian", new UnicodeEncoding(bigEndian: true, byteOrderMark: true) }
    };

    [Theory]
    [MemberData(nameof(UnicodeEncodings))]
    public void A_unicode_file_opens_without_a_code_page(string name, Encoding encoding)
    {
        Assert.NotEmpty(name);
        Assert.Equal((Sql, null), SqlFile.Decode(Bytes(encoding), Ansi));
    }

    [Fact]
    public void A_file_that_is_not_utf8_opens_with_the_code_page_of_windows() =>
        Assert.Equal((Sql, Ansi), SqlFile.Decode(Bytes(Ansi), Ansi));

    [Fact]
    public void An_empty_file_opens() => Assert.Equal(("", null), SqlFile.Decode(Array.Empty<byte>(), Ansi));

    [Fact]
    public void Plain_letters_need_no_code_page() => Assert.Null(SqlFile.Decode(Bytes(Ansi, "SELECT 1;"), Ansi).CodePage);

    [Fact]
    public void Windows_has_a_code_page() => Assert.NotEqual(65001, SqlFile.WindowsCodePage.CodePage);

    [Fact]
    public void A_file_opens_with_its_write_time()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Bytes(Ansi, "őű"));
            var read = SqlFile.Read(path);
            Assert.Equal(new SavedFile(path, File.GetLastWriteTimeUtc(path)), read.File);
            Assert.NotNull(read.CodePage);
        }
        finally { File.Delete(path); }
    }

    // ───────────────────────────── a change from outside ─────────────────────────────

    private static readonly DateTime Known = new(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Save_asks_if_the_file_changed()
    {
        Assert.True(SqlFile.MustAsk(Known, Known.AddSeconds(1)));
        Assert.True(SqlFile.MustAsk(Known, Known.AddDays(-1))); // an older copy came back
    }

    [Fact]
    public void Save_does_not_ask_if_nothing_changed() => Assert.False(SqlFile.MustAsk(Known, Known));

    [Fact]
    public void Save_does_not_ask_if_the_file_is_gone() => Assert.False(SqlFile.MustAsk(Known, null));

    [Fact]
    public void Save_does_not_ask_if_the_tab_has_no_file_yet() => Assert.False(SqlFile.MustAsk(null, Known));
}
