using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

/// <summary>
/// 全项目唯一的路径栏：←回根 / ↑上一层 / 路径 / 在资源管理器打开 / 页面功能 / ⚙ 设置。
/// 根层（素材库分类卡首页、章节卡页、源文件根目录）两个导航按钮都置灰，
/// 离开分区走左栏导航；具体状态由宿主每次铺完当前层后设置。
///
/// 【为什么收成一个控件】以前这一行是"半截控件 + 宿主补料"拼出来的：
/// ← ↑ 路径在 <see cref="PathBar"/> 里，⚙ 和筛选按钮写死在 MainWindow.xaml，
/// 源文件视图又自己画一条。三处各写一遍的结果是尺寸、外框、按钮顺序全对不齐
/// （2026-11-30、2026-12-01 连着两次截图都是这个）。现在整行归这一个控件，
/// 主窗口和独立窗口用的就是同一份。
///
/// 【页面怎么接】控件不认识任何业务：
/// <list type="bullet">
/// <item>导航：<c>RootRequested</c> 回本区根、<c>BackRequested</c> 上一层；</item>
/// <item>固定功能：<c>OpenFolderRequested</c>；</item>
/// <item>分区功能：<c>ImportRequested</c> / <c>AtlasRequested</c> /
/// <c>FindDuplicateRequested</c> / <c>NewWindowRequested</c>，默认藏着，页面按位置显隐；</item>
/// <item>页面自定义按钮：<see cref="Commands"/>（塞一个横向 StackPanel 进去就行）；</item>
/// <item>设置面板：<see cref="SettingsContent"/>，不给就是空的。</item>
/// </list>
/// </summary>
public sealed partial class PathBar : UserControl
{
    public PathBar()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 页面自定义的功能区（例如素材库的「筛选」）。
    ///
    /// 位置固定在「在资源管理器中打开」之后、「设置」之前 —— 用户 2026-12-01：
    /// 「右侧的第一个永远是在资源管理器中打开，最后一个永远是设置」。
    /// 里面每个按钮自己带 <c>Margin="8,0,0,0"</c>，藏起来时连边距一起消失。
    /// </summary>
    public static readonly DependencyProperty CommandsProperty =
        DependencyProperty.Register(
            nameof(Commands),
            typeof(UIElement),
            typeof(PathBar),
            new PropertyMetadata(null, OnCommandsChanged));

    /// <summary>
    /// ⚙ 里的内容。不设置 = 这个页面没有专属设置（弹窗里就一句提示）。
    ///
    /// 一个控件只服务一个页面，内容归页面自己维护，路径栏不猜
    /// （用户 2026-12-01：「设置也会根据当前页面来改变，默认就是空的」）。
    /// </summary>
    public static readonly DependencyProperty SettingsContentProperty =
        DependencyProperty.Register(
            nameof(SettingsContent),
            typeof(UIElement),
            typeof(PathBar),
            new PropertyMetadata(null, OnSettingsContentChanged));

    public UIElement? Commands
    {
        get => (UIElement?)GetValue(CommandsProperty);
        set => SetValue(CommandsProperty, value);
    }

    public UIElement? SettingsContent
    {
        get => (UIElement?)GetValue(SettingsContentProperty);
        set => SetValue(SettingsContentProperty, value);
    }

    /// <summary>点了 ← 回本分区根路径。</summary>
    public event EventHandler? RootRequested;

    /// <summary>点了 ↑ 返回上一层。</summary>
    public event EventHandler? BackRequested;

    /// <summary>点了「在资源管理器中打开」。</summary>
    public event EventHandler? OpenFolderRequested;

    /// <summary>点了「导入」。</summary>
    public event EventHandler? ImportRequested;

    /// <summary>点了「图集」。</summary>
    public event EventHandler? AtlasRequested;

    /// <summary>点了「查重」。</summary>
    public event EventHandler? FindDuplicateRequested;

    /// <summary>点了「在新窗口打开」。</summary>
    public event EventHandler? NewWindowRequested;

    /// <summary>⚙ 弹出来了（宿主在这里把面板刷成"当前位置该显示的内容"）。</summary>
    public event EventHandler? SettingsOpened;

    private static void OnCommandsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PathBar bar && bar.CommandsHost is not null)
        {
            bar.CommandsHost.Content = e.NewValue;
        }
    }

    private static void OnSettingsContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PathBar bar || bar.SettingsPresenter is null)
        {
            return;
        }

        bar.SettingsPresenter.Content = e.NewValue;
        // 空的时候别弹一个空白框。
        var hasContent = e.NewValue is not null;
        bar.SettingsPresenter.Visibility = hasContent ? Visibility.Visible : Visibility.Collapsed;
        bar.SettingsEmptyText.Visibility = hasContent ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>路径栏上那行字（面包屑）。</summary>
    /// <summary>关掉齿轮弹窗（页面里的按钮点完要收起来，别挡着进度条）。</summary>
    public void HideSettings() => SettingsFlyout?.Hide();

    public void SetPath(string path)
    {
        PathText.Text = path ?? string.Empty;
        ToolTipService.SetToolTip(PathText, path ?? string.Empty);
    }

    /// <summary>← 回根：已经在根路径上就没有地方可回，置灰。</summary>
    public void SetRootEnabled(bool enabled) => RootButton.IsEnabled = enabled;

    /// <summary>↑ 上一层：在第一层置灰。</summary>
    public void SetBackEnabled(bool enabled) => BackButton.IsEnabled = enabled;

    public void SetRootToolTip(string toolTip) => ToolTipService.SetToolTip(RootButton, toolTip);

    public void SetOpenFolderToolTip(string toolTip) => ToolTipService.SetToolTip(OpenFolderButton, toolTip);

    /// <summary>「导入」只在支持拖入的分类里出现（分类层、函数/滤镜/立绘都藏掉）。</summary>
    public void SetImportVisible(bool visible)
        => ImportButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>「图集」只在表情图层浏览层出现。</summary>
    public void SetAtlasVisible(bool visible)
        => AtlasButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>「查重」只在源文件分区出现。</summary>
    public void SetFindDuplicateVisible(bool visible)
        => FindDuplicateButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>「在新窗口打开」只在源文件分区出现。</summary>
    public void SetNewWindowVisible(bool visible)
        => NewWindowButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void RootButton_Click(object sender, RoutedEventArgs e)
        => RootRequested?.Invoke(this, EventArgs.Empty);

    private void BackButton_Click(object sender, RoutedEventArgs e)
        => BackRequested?.Invoke(this, EventArgs.Empty);

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        => OpenFolderRequested?.Invoke(this, EventArgs.Empty);

    private void ImportButton_Click(object sender, RoutedEventArgs e)
        => ImportRequested?.Invoke(this, EventArgs.Empty);

    private void AtlasButton_Click(object sender, RoutedEventArgs e)
        => AtlasRequested?.Invoke(this, EventArgs.Empty);

    private void FindDuplicateButton_Click(object sender, RoutedEventArgs e)
        => FindDuplicateRequested?.Invoke(this, EventArgs.Empty);

    private void NewWindowButton_Click(object sender, RoutedEventArgs e)
        => NewWindowRequested?.Invoke(this, EventArgs.Empty);

    private void SettingsFlyout_Opened(object? sender, object e)
        => SettingsOpened?.Invoke(this, EventArgs.Empty);
}
