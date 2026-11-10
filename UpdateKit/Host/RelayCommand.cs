// 组件自带的 MVVM 三件套（从剧情箱搬来）。
// 不引 CommunityToolkit.Mvvm：四个工具箱各有一套自己的实现，组件要做成"复制进来就能编"，
// 就不能要求消费方先装一个包。
// <updatekit file="Host/RelayCommand.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
using System;
using System.Windows.Input;

namespace AxTools.UpdateKit;

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Predicate<object?>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute())
    {
    }

    public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        return _canExecute?.Invoke(parameter) ?? true;
    }

    public void Execute(object? parameter)
    {
        _execute(parameter);
    }

    public void NotifyCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
