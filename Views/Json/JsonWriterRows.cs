using System.ComponentModel;
using System.Runtime.CompilerServices;
using LeanSQL.Builder.JsonWriter;

namespace LeanSQL.Views.Json;

/// <summary>A row of the JSON writer. It tells the window about each change, so that the window writes the SQL again.</summary>
public abstract class ChoiceRow(Action changed) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string name = "")
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        changed();
    }
}

/// <summary>A column of the result of the user, with its checkbox.</summary>
public sealed class KeptRow(KeptColumn column, Action changed) : ChoiceRow(changed)
{
    public string Name => column.Name;

    public bool Keep
    {
        get => column.Keep;
        set
        {
            if (column.Keep == value) return;
            column.Keep = value;
            Changed();
        }
    }
}

/// <summary>A key, with its checkbox, column name and type.</summary>
public sealed class KeyRow(KeyColumn column, Action changed) : ChoiceRow(changed)
{
    public string Path => column.Path;
    public string FullPath => column.FullPath;
    public string Sample => column.Sample;
    public bool IsAlwaysThere => column.Found == column.Items;

    /// <summary>The items that have a value for the key: "100%", or "71%, else NULL".</summary>
    public string Share => IsAlwaysThere ? "100%" : column.Found * 100L < column.Items ? "<1%, else NULL" : $"{column.Found * 100L / column.Items}%, else NULL";

    public IReadOnlyList<string> Types => column.Types;

    public bool Take
    {
        get => column.Take;
        set
        {
            if (column.Take == value) return;
            column.Take = value;
            Changed();
        }
    }

    public string Name
    {
        get => column.Name;
        set
        {
            if (column.Name == value) return;
            column.Name = value;
            Changed();
        }
    }

    /// <summary>The type list sets null when its row goes away. That is not a selection of the user.</summary>
    public string? Type
    {
        get => column.Type;
        set
        {
            if (value == null || column.Type == value) return;
            column.Type = value;
            Changed();
        }
    }

    /// <summary>The user left the name box. An empty name goes back to the default name.</summary>
    public void EndName()
    {
        if (string.IsNullOrWhiteSpace(Name)) Name = column.DefaultName;
    }
}

/// <summary>The keys of one array or object, with a heading.</summary>
public sealed record LevelRows(string Heading, IReadOnlyList<KeyRow> Keys);
