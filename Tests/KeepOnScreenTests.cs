using LeanSQL.Views;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>A dialog that becomes higher moves up before its buttons go below the screen.</summary>
public class KeepOnScreenTests
{
    [Theory]
    [InlineData(200, 500, 200)]  // enough space
    [InlineData(200, 700, 140)]  // it moves up
    [InlineData(200, 840, 0)]    // as high as the screen
    [InlineData(-20, 500, 0)]
    public void The_top_of_the_dialog(double top, double height, double expected) =>
        Assert.Equal(expected, KeepOnScreen.Top(top, height, screenTop: 0, screenBottom: 840));
}
