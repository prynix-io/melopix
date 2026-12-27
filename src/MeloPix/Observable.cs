using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace MeloPix;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    /// <summary>An empty name refreshes every binding on the object.</summary>
    protected void Notify(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        // Buttons otherwise ask again only after a click or a key, so Send would stay gray when the phone is found.
        if (name.StartsWith("Can", StringComparison.Ordinal)) CommandManager.InvalidateRequerySuggested();
    }
}

/// <summary>A command for the row it is given.</summary>
public sealed class RowCommand<T>(Action<T> run, Func<T, bool> canRun) : ICommand where T : class
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => parameter is T row && canRun(row);

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) run((T)parameter!);
    }
}

public sealed class Command(Action run, Func<bool>? canRun = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canRun?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) run();
    }
}
