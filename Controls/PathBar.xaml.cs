using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GalExcleTools.Controls;

/// <summary>
/// 统一路径栏（返回 / 上一层 / 路径 / 打开文件夹）。
///
/// 素材浏览器与角色立绘详情页共用：这两处原来各写一套，按钮尺寸 36 vs 40、
/// 排版也不一样，切页面时看着像两个软件。
/// </summary>
public sealed partial class PathBar : UserControl
{
    public PathBar()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 关掉自带的描边/底色/内边距。
    /// 宿主想把路径栏和别的按钮画进**同一条边框**时用（素材库里 ⚙ 就并在这一行）。
    /// </summary>
    public void SetChromeVisible(bool visible)
    {
        if (Chrome is null)
        {
            return;
        }

        // 临时探针（2026-12-01）：确认这行"关外框"是不是被别的路径栏误调了 ——
        // 表现是无边框 + 高度塌陷。
        Services.ToolboxLog.Info($"[PathBar#{GetHashCode():X8}] SetChromeVisible({visible})");

        if (visible)
        {
            Chrome.Style = (Style)Application.Current.Resources["PanelBorderStyle"];
            return;
        }

        Chrome.Style = null;
        Chrome.BorderThickness = new Thickness(0);
        Chrome.Padding = new Thickness(0);
        Chrome.Background = null;
    }

    public event EventHandler? BackRequested;

    public event EventHandler? UpRequested;

    public event EventHandler? OpenFolderRequested;

    /// <summary>路径栏的「导入」：只在支持导入的分类里显示，按当前分类分发。</summary>
    public event EventHandler? ImportRequested;

    /// <summary>路径栏的「图集」：只在表情图层浏览层显示。</summary>
    public event EventHandler? AtlasRequested;

    /// <summary>点了「查重」。</summary>
    public event EventHandler? FindDuplicateRequested;

    /// <summary>点了「在新窗口打开」（双屏对照用）。</summary>
    public event EventHandler? NewWindowRequested;

    /// <summary>路径栏上那行字。</summary>
    public void SetPath(string path)
    {
        if (PathText is not null)
        {
            PathText.Text = path ?? string.Empty;
            ToolTipService.SetToolTip(PathText, path ?? string.Empty);
        }
    }

    /// <summary>"上一层"是否可用（根分类时置 false，按钮变灰）。</summary>
    public void SetUpEnabled(bool enabled)
    {
        if (UpButton is not null)
        {
            UpButton.IsEnabled = enabled;
        }
    }

    /// <summary>
    /// 「返回」是否可用。
    ///
    /// 源文件分区里 ← 的语义是"回本区第一层"，在第一层就没地方可去（用户 2026-12-01：
    /// 「在一层了就把那个按钮灰掉」）。素材页那边 ← 是"离开这个库"，永远是活的，
    /// 所以这个开关默认 true，只有明确要置灰的地方才调。
    /// </summary>
    public void SetBackEnabled(bool enabled)
    {
        if (BackButton is not null)
        {
            BackButton.IsEnabled = enabled;
        }
    }

    /// <summary>整块隐藏"上一层"（角色详情页没有层级，用不上）。</summary>
    public void SetUpVisible(bool visible)
    {
        if (UpButton is not null)
        {
            UpButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void SetBackToolTip(string toolTip)
    {
        if (BackButton is not null)
        {
            ToolTipService.SetToolTip(BackButton, toolTip);
        }
    }

    public void SetOpenFolderToolTip(string toolTip)
    {
        if (OpenFolderButton is not null)
        {
            ToolTipService.SetToolTip(OpenFolderButton, toolTip);
        }
    }

    /// <summary>没有"打开文件夹"的场景（比如还没定位到具体目录）可以藏掉。</summary>
    public void SetOpenFolderVisible(bool visible)
    {
        if (OpenFolderButton is not null)
        {
            OpenFolderButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>「导入」只在支持拖入的分类里出现（分类层、函数/滤镜/立绘都藏掉）。</summary>
    public void SetImportVisible(bool visible)
    {
        if (ImportButton is not null)
        {
            ImportButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>「图集」只在表情图层浏览层出现。</summary>
    public void SetAtlasVisible(bool visible)
    {
        if (AtlasButton is not null)
        {
            AtlasButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
        => BackRequested?.Invoke(this, EventArgs.Empty);

    private void UpButton_Click(object sender, RoutedEventArgs e)
        => UpRequested?.Invoke(this, EventArgs.Empty);

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        => OpenFolderRequested?.Invoke(this, EventArgs.Empty);

    private void ImportButton_Click(object sender, RoutedEventArgs e)
        => ImportRequested?.Invoke(this, EventArgs.Empty);

    private void AtlasButton_Click(object sender, RoutedEventArgs e)
        => AtlasRequested?.Invoke(this, EventArgs.Empty);

    private void FindDuplicateButton_Click(object sender, RoutedEventArgs e)
        => FindDuplicateRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>「查重」按钮只在源文件分区出现。</summary>
    public void SetFindDuplicateVisible(bool visible)
        => FindDuplicateButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void NewWindowButton_Click(object sender, RoutedEventArgs e)
        => NewWindowRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>「在新窗口打开」只在源文件分区出现。</summary>
    public void SetNewWindowVisible(bool visible)
        => NewWindowButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
}
