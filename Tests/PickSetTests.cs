using LeanSQL.Services;
using Xunit;

namespace LeanSQL.Tests;

/// <summary>Ctrl+click picking, shared by the Servers view and the Table Organizer.</summary>
public class PickSetTests
{
    private sealed class Item(string group) { public string Group = group; public bool Marked; }

    private static PickSet<Item> NewSet(bool sameGroupOnly = false) =>
        new((i, on) => i.Marked = on, sameGroupOnly ? (Item a, Item b) => a.Group == b.Group : null);

    [Fact]
    public void Toggle_AddsAndRemoves_AndMarks()
    {
        var set = NewSet();
        var a = new Item("x");
        var b = new Item("x");
        set.Toggle(a);
        set.Toggle(b);
        Assert.Equal(new[] { a, b }, set.Items);
        Assert.True(a.Marked);
        set.Toggle(a);
        Assert.Equal(new[] { b }, set.Items);
        Assert.False(a.Marked);
    }

    [Fact]
    public void CtrlClick_FirstOneAlsoTakesTheCurrentSelection()
    {
        var set = NewSet();
        var current = new Item("x");
        var clicked = new Item("x");
        set.CtrlClick(clicked, current);
        Assert.Equal(new[] { current, clicked }, set.Items);
        var third = new Item("x");
        set.CtrlClick(third, clicked);
        Assert.Equal(new[] { current, clicked, third }, set.Items);
    }

    [Fact]
    public void CtrlClick_OnTheCurrentSelectionItself_PicksItOnce()
    {
        var set = NewSet();
        var a = new Item("x");
        set.CtrlClick(a, a);
        Assert.Equal(new[] { a }, set.Items);
    }

    [Fact]
    public void Together_OtherGroup_StartsAgain()
    {
        var set = NewSet(sameGroupOnly: true);
        var a = new Item("SalesDb");
        var b = new Item("Billing");
        set.Toggle(a);
        set.Toggle(b);
        Assert.Equal(new[] { b }, set.Items);
        Assert.False(a.Marked);
    }

    [Fact]
    public void Clear_And_Keep()
    {
        var set = NewSet();
        var a = new Item("x");
        var b = new Item("x");
        set.Toggle(a);
        set.Toggle(b);
        set.KeepOnly(i => i == b);
        Assert.Equal(new[] { b }, set.Items);
        set.Clear();
        Assert.Empty(set.Items);
        Assert.False(b.Marked);
    }
}
