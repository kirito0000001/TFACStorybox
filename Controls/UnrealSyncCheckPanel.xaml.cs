using System;
using GalExcleTools.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

/// <summary>
/// 同步台的「合规检测」层（三层里的第二层）。只负责显示与绑定：
/// 检测结果在 <c>UnrealSyncViewModel</c>，检测本身在
/// <c>Services/UnrealSync/UnrealSyncPreflightCheck</c>。
///
/// 整行是一颗 <c>SettingRowButton</c>。两个动作都做不了，得交回宿主：
/// - 「开始检测」要读界面上的引擎 / 工程路径、要落状态、要写日志；
/// - 点某一行：引擎 / 工程要弹文件选择器（需要窗口句柄），其余要写剪贴板。
/// 所以各发一个事件，由窗口接过去。
/// </summary>
public sealed partial class UnrealSyncCheckPanel : UserControl
{
    public UnrealSyncCheckPanel()
    {
        InitializeComponent();
    }

    /// <summary>点「开始检测」。没订阅就什么也不发生。</summary>
    public event EventHandler? CheckRequested;

    /// <summary>
    /// 点了某一行（整行按钮）。参数是那一行；怎么处理归窗口 ——
    /// 引擎 / 工程弹选择器，其余复制正确名称。
    ///
    /// 这个事件是 <c>internal</c> 而不是 public：参数类型
    /// <see cref="UnrealSyncCheckRow"/> 本身是 internal，
    /// public 事件用它就是 CS7025（可访问性不一致）。
    /// 订阅方（UnrealSyncPanel 与窗口）都在同一个程序集里，internal 够用。
    /// </summary>
    internal event EventHandler<UnrealSyncCheckRow>? CheckItemClicked;

    // 下面这个方法名必须和 XAML 里的 Click= 完全一致 ——
    // 生成器是按名字找的，名字不对就是 CS1061。
    // （2026-10-12 实际踩过一次：这里叫 RunCheckButton_Click，
    //   而 XAML 里写的是 CheckUnrealSyncButton_Click。）

    private void CheckUnrealSyncButton_Click(object sender, RoutedEventArgs e) =>
        CheckRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 点整行：把这一行交给窗口。
    ///
    /// 【为什么不再弹窗】原来点一下要弹框解释"建在哪、叫什么"，还带「建文件夹」；
    /// 现在行里已经把路径和类型摆在明面上，点击就是零境那套"直接复制正确名称"。
    /// </summary>
    private void CheckItemRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: UnrealSyncCheckRow row })
        {
            CheckItemClicked?.Invoke(this, row);
        }
    }
}
