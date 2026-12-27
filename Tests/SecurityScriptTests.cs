using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The SQL of the Security tab, and the text after an error. It must not say "Nothing was changed" if the app cannot know it.</summary>
public class SecurityScriptTests
{
    [Fact]
    public void The_scripts_quote_each_name()
    {
        Assert.Equal("ALTER ROLE [db_datareader] ADD MEMBER [CONTOSO\\report_reader];",
            SecurityScript.AddMember(SecurityScope.Database, "db_datareader", "CONTOSO\\report_reader"));
        Assert.Equal("ALTER SERVER ROLE [sysadmin] DROP MEMBER [bob];", SecurityScript.DropMember(SecurityScope.Server, "sysadmin", "bob"));
        Assert.Equal("USE [SalesDb];\nSET XACT_ABORT ON;\nBEGIN TRANSACTION;\n    ALTER LOGIN [bob] DISABLE;\nCOMMIT TRANSACTION;\n",
            SecurityScript.Transaction(new[] { SecurityScript.EnableLogin("bob", false) }, "SalesDb"));
    }

    [Fact]
    public void An_error_of_the_server_changed_nothing() =>
        Assert.Equal("Nothing was changed: no permission", SecurityScript.Failure("no permission", answered: true));

    [Fact]
    public void Without_an_answer_the_change_can_be_saved() =>
        Assert.StartsWith("The change may or may not be saved", SecurityScript.Failure("connection lost", answered: false));
}
