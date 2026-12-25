using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>When LeanSQL asks the server for open transactions. Each question changes @@ROWCOUNT, so a normal script must not cause one.</summary>
public class OpenTransactionTests
{
    [Theory]
    [InlineData("BEGIN TRAN")]
    [InlineData("begin transaction;")]
    [InlineData("BEGIN\r\n    TRANSACTION change1")]
    [InlineData("BEGIN /* first */ TRAN")]
    [InlineData("BEGIN DISTRIBUTED TRAN")]
    [InlineData("BEGIN TRY BEGIN TRAN; COMMIT END TRY BEGIN CATCH ROLLBACK END CATCH")]
    [InlineData("SET IMPLICIT_TRANSACTIONS ON")]
    [InlineData("set nocount, implicit_transactions on")]
    [InlineData("SET ANSI_DEFAULTS ON")] // it switches IMPLICIT_TRANSACTIONS on too
    public void A_script_that_starts_a_transaction_needs_a_check(string script) => Assert.True(new OpenTransactions().MustCheck(script));

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("-- BEGIN TRAN\r\nSELECT 1")]
    [InlineData("/* BEGIN TRAN */ SELECT 1")]
    [InlineData("SELECT 'BEGIN TRAN'")]
    [InlineData("SELECT [BEGIN TRAN] FROM dbo.Orders")]
    [InlineData("COMMIT TRAN")]
    [InlineData("BEGIN SELECT 1 END")]
    [InlineData("SET IMPLICIT_TRANSACTIONS OFF")]
    [InlineData("SELECT TransactionDate FROM dbo.Orders")]
    [InlineData("")]
    public void Other_scripts_need_no_check(string script) => Assert.False(new OpenTransactions().MustCheck(script));

    [Fact]
    public void While_a_transaction_is_open_each_run_needs_a_check()
    {
        var open = new OpenTransactions { Count = 1 };
        Assert.True(open.MustCheck("COMMIT"));
        open.Count = 0;
        Assert.False(open.MustCheck("SELECT 1"));
    }

    /// <summary>After a COMMIT, the next SELECT opens a new transaction, and its text does not show it.</summary>
    [Fact]
    public void After_implicit_transactions_each_run_needs_a_check()
    {
        var open = new OpenTransactions();
        open.MustCheck("SET IMPLICIT_TRANSACTIONS ON");
        open.Count = 0;
        Assert.True(open.MustCheck("SELECT Id FROM dbo.Orders"));
    }

    [Fact]
    public void A_new_connection_has_no_transaction()
    {
        var open = new OpenTransactions();
        open.MustCheck("SET IMPLICIT_TRANSACTIONS ON");
        open.Count = 2;
        open.Reset();
        Assert.Equal(0, open.Count);
        Assert.False(open.MustCheck("SELECT 1"));
    }
}
