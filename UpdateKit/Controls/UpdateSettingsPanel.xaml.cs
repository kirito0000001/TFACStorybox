// <updatekit file="Controls/UpdateSettingsPanel.xaml.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AxTools.UpdateKit.Controls;

/// <summary>
/// 热更新设置面板（设计 §11.2）。只负责显示与绑定：流程在 <see cref="UpdateViewModel"/> 里。
///
/// 与宿主之间只靠两个依赖属性往来：
/// <code>
/// &lt;controls:UpdateSettingsPanel Update="{Binding Update}" Settings="{Binding Settings}" /&gt;
/// </code>
/// 这样它既不认识宿主的 ApplicationViewModel，也不碰任何宿主的设置类 ——
/// 四个工具箱共用同一份面板的前提就在这儿。
/// </summary>
public sealed partial class UpdateSettingsPanel : UserControl
{
    /// <summary>组件自己的更新状态机。</summary>
    public static readonly DependencyProperty UpdateProperty = DependencyProperty.Register(
        nameof(Update),
        typeof(UpdateViewModel),
        typeof(UpdateSettingsPanel),
        new PropertyMetadata(null));

    /// <summary>宿主设置层（实现 <see cref="IUpdateSettings"/>），面板只读它、写它。</summary>
    public static readonly DependencyProperty SettingsProperty = DependencyProperty.Register(
        nameof(Settings),
        typeof(IUpdateSettings),
        typeof(UpdateSettingsPanel),
        new PropertyMetadata(null));

    public UpdateSettingsPanel()
    {
        InitializeComponent();
    }

    /// <summary>更新状态机；由宿主页面绑定进来。</summary>
    public UpdateViewModel? Update
    {
        get => (UpdateViewModel?)GetValue(UpdateProperty);
        set => SetValue(UpdateProperty, value);
    }

    /// <summary>宿主的设置层（通道 / 自动检查 / 连接超时都从它读写）。</summary>
    public IUpdateSettings? Settings
    {
        get => (IUpdateSettings?)GetValue(SettingsProperty);
        set => SetValue(SettingsProperty, value);
    }

    /// <summary>
    /// 通道选择交回设置层：ComboBox 只负责显示，真正的值写进宿主的设置里，
    /// 于是「更新通道」和别的设置一样会落盘、也就能撤回。
    /// </summary>
    private void UpdateChannelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox combo || combo.SelectedIndex < 0)
        {
            return;
        }

        Settings?.SetUpdateChannelIndex(combo.SelectedIndex);
    }
    /// <summary>切更新源：值写回宿主设置层，界面只负责显示。</summary>
    private void UpdateSourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox combo || combo.SelectedIndex < 0)
        {
            return;
        }

        Settings?.SetUpdateSourceIndex(combo.SelectedIndex);
    }
}