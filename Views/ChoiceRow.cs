using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LeanSQL.Views;

/// <summary>A row of a window that writes SQL. It tells the window about each change, so that the window writes the SQL again.</summary>
public abstract class ChoiceRow(Action changed) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string name = "")
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        changed();
    }
}
