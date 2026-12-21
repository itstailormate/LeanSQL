using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Which reader a result column gets from its .NET type.</summary>
public class ValueFormatTests
{
    [Fact]
    public void CommonTypes_GetATypedReader() => Assert.NotNull(ValueFormat.TypedReader(typeof(int)));

    [Fact]
    public void NoType_GetsTheGeneralReader()
    {
        // geography / hierarchyid: SqlClient can't name a .NET type without Microsoft.SqlServer.Types and reports null.
        // That used to be looked up as a dictionary key and failed the whole run (ArgumentNullException 'key').
        Assert.Null(ValueFormat.TypedReader(null));
    }

    [Fact]
    public void UnknownType_GetsTheGeneralReader() => Assert.Null(ValueFormat.TypedReader(typeof(Uri)));
}
