using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>The reader that a result column gets from its .NET type.</summary>
public class ValueFormatTests
{
    [Fact]
    public void CommonTypes_GetATypedReader() => Assert.NotNull(ValueFormat.TypedReader(typeof(int)));

    [Fact]
    public void NoType_GetsTheGeneralReader()
    {
        // geography / hierarchyid: without Microsoft.SqlServer.Types, SqlClient cannot name a .NET type and gives null.
        // Before, the app used this value as a dictionary key, and the full run failed (ArgumentNullException 'key').
        Assert.Null(ValueFormat.TypedReader(null));
    }

    [Fact]
    public void UnknownType_GetsTheGeneralReader() => Assert.Null(ValueFormat.TypedReader(typeof(Uri)));
}
