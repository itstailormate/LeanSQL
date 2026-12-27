using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>One sign-in is for all servers, but an account that a server refused must not stay. No test opens the browser.</summary>
public class EntraAuthTests
{
    [Fact]
    public void An_account_that_the_server_refused_is_not_used_again()
    {
        var first = EntraAuth.CredentialFor("reader@example.com");
        Assert.Same(first, EntraAuth.CredentialFor("READER@example.com"));
        EntraAuth.Forget(" reader@example.com ");
        Assert.NotSame(first, EntraAuth.CredentialFor("reader@example.com"));
    }
}
