namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Windows.Input;

public sealed class DelegateCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}
