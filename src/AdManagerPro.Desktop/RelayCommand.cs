using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace AdManagerPro.Desktop;

public sealed class RelayCommand : ICommand
{
    private readonly Func<object?, Task> _execAsync;

    // 构造函数 1：支持异步方法（返回 Task）
    public RelayCommand(Func<object?, Task> exec) => _execAsync = exec;

    // 构造函数 2：支持同步方法（返回 void）
    public RelayCommand(Action<object?> exec)
    {
        _execAsync = p => { exec(p); return Task.CompletedTask; };
    }

    public bool CanExecute(object? p) => true;

    public async void Execute(object? p)
    {
        try { await _execAsync(p); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    public event EventHandler? CanExecuteChanged { add { } remove { } }
}