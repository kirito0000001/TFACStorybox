// 组件自带的 MVVM 三件套（从剧情箱搬来）。
// 不引 CommunityToolkit.Mvvm：四个工具箱各有一套自己的实现，组件要做成"复制进来就能编"，
// 就不能要求消费方先装一个包。
// <updatekit file="Host/ObservableObject.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AxTools.UpdateKit;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
