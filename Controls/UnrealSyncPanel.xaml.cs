using System;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 虚幻同步台的界面（同步台配置 / 立绘形态 / 同步），从 MainWindow.xaml 整块搬出来。
///
/// 【它和窗口的分工】
/// 面板对窗口**零依赖**：
/// - 窗口要更新界面，走下面那些属性 / 方法（EnginePath、SetPlanItems 之类）；
/// - 用户点了什么，面板发事件（SyncRequested 之类），**怎么做事是窗口的**。
/// 所以这个文件里不会出现 _unrealSyncService、_dialogService 这些名字 ——
/// 那些是窗口的编排，不是界面的。
///
/// 【为什么用事件，而不是宿主接口】
/// 参考项目里同类面板走 IVoiceMaterialManagerHost 那种宿主接口。
/// 这里没那么做：面板需要的不是"一组服务"，而是"用户点了某个按钮"这几件事，
/// 一行事件比一个几十成员的接口直白得多；而且接口会越长越大，
/// 面板慢慢就长成第二个窗口了。
/// </summary>
public sealed partial class UnrealSyncPanel : UserControl
{
    /// <summary>变更对比表的列宽。改这里要同时改 XAML 里那行表头的列宽。</summary>
    private const double DiffCategoryWidth = 150;
    private const double DiffChangeWidth = 220;

    public UnrealSyncPanel()
    {
        InitializeComponent();

        // 里面那个检测层自己发事件；这里原样转发出去，
        // 让窗口只订阅一个对象就够了（不必知道面板内部还有个子控件）。
        //
        // ⚠️ 配置层的「重新检测」和同步区的「重新检测差异」是两件事，不能接在同一个事件上：
        //     · 配置层：只重扫磁盘（UnrealSyncPreflightCheck），刷新那一列检查项；
        //     · 同步区：重算变更计划（RunUnrealSyncDetectionAsync）。
        // 1fed984 时两者共用了 CheckRequested，于是点配置层的按钮跑的其实是差异检测，
        // 改好目录 / 资产后配置表一行都不会变 —— 这就是它必须拆开的原因。
        SyncCheckPanel.CheckRequested += (_, _) => ConfigCheckRequested?.Invoke(this, EventArgs.Empty);
        SyncCheckPanel.CheckItemClicked += (_, row) => CheckItemClicked?.Invoke(this, row);
    }

    // ── 用户动作：面板只宣告"点了什么" ──────────────────────────────

    /// <summary>
    /// 检测层点了某一行（转发上来的）；参数是那一行。
    /// 怎么处理归窗口：引擎 / 工程重选文件，其余复制正确名称。
    /// </summary>
    internal event EventHandler<UnrealSyncCheckRow>? CheckItemClicked;

    /// <summary>点了「同步台配置」里的「重新检测」：只重扫磁盘、刷新配置检查项。</summary>
    public event EventHandler? ConfigCheckRequested;

    /// <summary>点了同步区的「重新检测差异」：重算变更计划（差异检测）。</summary>
    public event EventHandler? CheckRequested;

    /// <summary>点了「全部重新同步」。</summary>
    public event EventHandler? FullSyncRequested;

    /// <summary>点了「确认同步到虚幻」。</summary>
    public event EventHandler? SyncRequested;

    // ── 窗口 → 面板：路径 ──────────────────────────────────────────
    //
    // 引擎与工程都显示在「同步台配置」那层（点整行重选）。
    // 窗口读这两条是要拿去校验的，所以它们必须是原始值 —— 不能混进界面上的占位句。

    private string _enginePath = string.Empty;
    private string _projectPath = string.Empty;

    /// <summary>虚幻引擎路径（显示与更换都在检测层）。</summary>
    public string EnginePath
    {
        get => _enginePath;
        set => _enginePath = value ?? string.Empty;
    }

    /// <summary>虚幻工程 .uproject 路径（显示与更换都在检测层）。</summary>
    public string ProjectPath
    {
        get => _projectPath;
        set => _projectPath = value ?? string.Empty;
    }

    // ── 窗口 → 面板：立绘形态 ──────────────────────────────────────
    //
    // 形态是**策略**不是路径：它决定这一趟往工程里放贴图还是精灵。
    // 所以它跟着"用户改设置"发事件，窗口负责写设置、刷检测。

    /// <summary>
    /// 界面是否正在被**代码**设置。ToggleSwitch.Toggled 分不清
    /// "用户点的"和"代码设的"：不加这个标记，窗口铺设置时就会被当成用户切换，
    /// 于是再写一次设置、再刷一轮检测，白跑一遍。
    /// </summary>
    private bool _isApplyingLustrationMode;

    /// <summary>用户真的切换了立绘形态（代码设置时不发）。</summary>
    public event EventHandler? LustrationModeChanged;

    /// <summary>
    /// 当前选的立绘形态。没铺过界面时读到的就是纯图片 ——
    /// 和设置里认不出值时的回落口径一致。
    ///
    /// <para><b>internal 而不是 public</b>：<see cref="LustrationSyncMode"/> 本身是 internal
    /// （它是工具箱内部的口径，不该成为对外契约），面板类是 public —— 拿 internal 类型当
    /// public 成员的类型就是 CS0053。同一个文件里的
    /// <see cref="CheckItemClicked"/> 也是这么处理的。</para>
    /// </summary>
    internal LustrationSyncMode LustrationMode
    {
        get => LustrationModeAtlasSwitch.IsOn
            ? LustrationSyncMode.Atlas
            : LustrationSyncMode.ImageOnly;
        set
        {
            _isApplyingLustrationMode = true;
            try
            {
                // 开关只有一颗：开 = 图集，关 = 纯图片。
                LustrationModeAtlasSwitch.IsOn = value == LustrationSyncMode.Atlas;
            }
            finally
            {
                _isApplyingLustrationMode = false;
            }

            UpdateLustrationModeHint();
        }
    }

    private void LustrationModeSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        UpdateLustrationModeHint();
        if (_isApplyingLustrationMode)
        {
            return;
        }

        LustrationModeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 形态下面那句说明。
    ///
    /// 图集模式必须写清"只有合集打"：不然第一次用的人会以为单张素材也应该变，
    /// 然后在工程里找不到变化，回来问"图集是不是没生效"。
    /// </summary>
    private void UpdateLustrationModeHint()
    {
        if (LustrationModeHintText is null)
        {
            return;
        }

        LustrationModeHintText.Text = LustrationMode == LustrationSyncMode.Atlas
            ? "合集（同组两张以上）打成一张图，成员是图集里的一格；单张素材仍然是普通贴图。目标工程需要 Paper2D（引擎默认已启用）。"
            : "每张素材各导入成一张贴图，引擎里不会出现图集资产。";
    }

    // ── 窗口 → 面板：按钮与状态 ────────────────────────────────────

    public bool SyncButtonEnabled
    {
        get => RunUnrealSyncButton.IsEnabled;
        set => RunUnrealSyncButton.IsEnabled = value;
    }

    public bool CheckButtonEnabled
    {
        get => CheckUnrealSyncButton.IsEnabled;
        set => CheckUnrealSyncButton.IsEnabled = value;
    }

    public bool FullSyncButtonEnabled
    {
        get => RunFullUnrealSyncButton.IsEnabled;
        set => RunFullUnrealSyncButton.IsEnabled = value;
    }

    public string SummaryText
    {
        get => UnrealSyncSummaryText.Text;
        set => UnrealSyncSummaryText.Text = value ?? string.Empty;
    }

    /// <summary>状态条。原来窗口里要连设四个属性，现在一句话。</summary>
    public void SetStatus(InfoBarSeverity severity, string title, string message)
    {
        UnrealSyncStatusInfoBar.IsOpen = true;
        UnrealSyncStatusInfoBar.Severity = severity;
        UnrealSyncStatusInfoBar.Title = title;
        UnrealSyncStatusInfoBar.Message = message;
    }

    // ── 窗口 → 面板：变更对比表 ────────────────────────────────────
    //
    // 一行 = 一个类别变了多少。列宽**必须和 XAML 里那行表头一致**，
    // 否则表头和内容会错位 —— 这也是原来那版"一坨文字"的问题之一。

    public void ClearDiffRows() => UnrealSyncDiffItemsControl.Items.Clear();

    public void AddDiffRow(string category, string change, string note)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DiffCategoryWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DiffChangeWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        row.Children.Add(BuildDiffCell(category, 0, primary: true));
        row.Children.Add(BuildDiffCell(change, 1, primary: false));
        row.Children.Add(BuildDiffCell(note, 2, primary: false));

        UnrealSyncDiffItemsControl.Items.Add(new Border
        {
            BorderBrush = Application.Current.Resources["DividerStrokeColorDefaultBrush"] as Brush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = row
        });
    }

    private static TextBlock BuildDiffCell(string? text, int column, bool primary)
    {
        var cell = new TextBlock
        {
            Text = text ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = primary ? 14 : 13,
            Foreground = Application.Current.Resources[
                primary ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"] as Brush
        };
        Grid.SetColumn(cell, column);
        return cell;
    }

    // ── 窗口 → 面板：滚动位置 ──────────────────────────────────────
    //
    // 切页面时窗口会记住 / 恢复滚动位置。ScrollViewer 在面板里面，
    // 所以把这个位置做成一个属性，让窗口不用去翻面板内部。

    public double ScrollOffset
    {
        get => PageScrollViewer.VerticalOffset;
        set => PageScrollViewer.ChangeView(null, value, null, disableAnimation: true);
    }

    // ── 按钮的处理函数：只转发，不做事 ────────────────────────────
    //
    // 引擎 / 工程的"选择"处理函数不在这里：它们在检测层那两行上
    // （检测层发 CheckItemClicked，这里再转发出去）。

    private void CheckUnrealSyncButton_Click(object sender, RoutedEventArgs e) =>
        CheckRequested?.Invoke(this, EventArgs.Empty);

    private void RunFullUnrealSyncButton_Click(object sender, RoutedEventArgs e) =>
        FullSyncRequested?.Invoke(this, EventArgs.Empty);

    private void RunUnrealSyncButton_Click(object sender, RoutedEventArgs e) =>
        SyncRequested?.Invoke(this, EventArgs.Empty);
}
