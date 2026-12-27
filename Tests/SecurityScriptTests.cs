using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The text after an error of the security script. It must not say "Nothing was changed" if the app cannot know it.</summary>
public class SecurityScriptTests
{
    [Fact]
    public void An_error_of_the_server_changed_nothing() =>
        Assert.Equal("Nothing was changed: no permission", SecurityScript.Failure("no permission", answered: true));

    [Fact]
    public void Without_an_answer_the_change_can_be_saved() =>
        Assert.StartsWith("The change may or may not be saved", SecurityScript.Failure("connection lost", answered: false));
}
