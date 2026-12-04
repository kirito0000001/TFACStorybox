using System;
using System.Collections.Generic;
using GalExcleTools.Services;
using GalExcleTools.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 虚幻同步台的三层界面（选项目 / 检测合规 / 同步），从 MainWindow.xaml 整块搬出来。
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
/// 这里没那么做：面板需要的不是"一组服务"，而是"用户点了某个按钮"这六件事，
/// 六行事件比一个几十成员的接口直白得多；而且接口会越长越大，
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

        // 卡片列表不做出现动画：一次刷新几十张卡，动画只会让人觉得卡。
        // 这一行原来在 MainWindow.xaml.cs 里对着一串 GridView 逐个设，
        // 既然卡片归面板管，就归面板自己设。
        UnrealSyncProjectCardsGridView.ItemContainerTransitions = null;

        // 里面那个检测层自己发事件；这里原样转发出去，
        // 让窗口只订阅一个对象就够了（不必知道面板内部还有个子控件）。
        SyncCheckPanel.CheckRequested += (_, _) => CheckRequested?.Invoke(this, EventArgs.Empty);
        SyncCheckPanel.ReplaceRequested += (_, target) => ReplaceCheckRequested?.Invoke(this, target);
        SyncCheckPanel.CheckItemActivated += (_, row) => CheckItemActivated?.Invoke(this, row);
    }

    // ── 用户动作：面板只宣告"点了什么" ──────────────────────────────

    /// <summary>换了工作台项目。</summary>
    public event EventHandler? ProjectSelectionChanged;

    /// <summary>
    /// 点了检测层某一项的「更换」（转发上来的）；参数是换什么：引擎还是工程。
    /// 引擎与工程现在住在检测层里，所以选择动作也从那儿发出来。
    ///
    /// 这个事件是 <c>internal</c> 而不是 public：参数类型
    /// <see cref="UnrealSyncCheckReplaceTarget"/> 本身是 internal，
    /// public 事件用它就是 CS7025（可访问性不一致）。
    /// 订阅方都在同一个程序集里，internal 够用。
    /// </summary>
    internal event EventHandler<UnrealSyncCheckReplaceTarget>? ReplaceCheckRequested;

    /// <summary>
    /// 检测层点了某一项（转发上来的）；参数是那一行。
    /// 窗口拿它弹窗说清"该建在哪"，并给两个动作：建文件夹 / 复制名称。
    /// </summary>
    internal event EventHandler<UnrealSyncCheckRow>? CheckItemActivated;

    /// <summary>点了「开始检测」（检测层转发上来的）。</summary>
    public event EventHandler? CheckRequested;

    /// <summary>点了「全部重新同步」。</summary>
    public event EventHandler? FullSyncRequested;

    /// <summary>点了「确认同步到虚幻」。</summary>
    public event EventHandler? SyncRequested;

    // ── 窗口 → 面板：路径 ──────────────────────────────────────────
    //
    // 三条都是**纯状态**，不对应任何控件：
    // 引擎与工程显示在「同步前检测」那层（点整张卡复制、点「更换」重选），
    // 目标落点显示在第一层的一行说明里。窗口读这三条是要拿去校验的，
    // 所以它们必须是原始值 —— 不能混进界面上的占位句。

    private string _enginePath = string.Empty;
    private string _projectPath = string.Empty;
    private string _targetFolderText = string.Empty;

    /// <summary>虚幻引擎路径（显示与更换都在检测层）。</summary>
    public string EnginePath
    {
        get => _enginePath;
        set => _enginePath = value ?? string.Empty;
    }

    /// <summary>虚幻工程 .uproject 路径（同上）。</summary>
    public string ProjectPath
    {
        get => _projectPath;
        set => _projectPath = value ?? string.Empty;
    }

    /// <summary>目标落点。由 .uproject 推导，只显示、不可选。</summary>
    public string TargetFolderText
    {
        get => _targetFolderText;
        set
        {
            _targetFolderText = value ?? string.Empty;
            UnrealContentFolderText.Text = string.IsNullOrWhiteSpace(_targetFolderText)
                ? "选好 .uproject 之后自动确定"
                : _targetFolderText;
        }
    }

    // ── 窗口 → 面板：立绘形态 ──────────────────────────────────────
    //
    // 形态是**策略**不是路径：它决定这一趟往工程里放贴图还是精灵。
    // 所以它跟着"用户改设置"发事件，窗口负责写设置、刷检测。

    /// <summary>
    /// 界面是否正在被**代码**设置。RadioButton.Checked 分不清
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
    /// <see cref="ReplaceCheckRequested"/> 也是这么处理的。</para>
    /// </summary>
    internal LustrationSyncMode LustrationMode
    {
        get => LustrationModeAtlasRadio.IsChecked == true
            ? LustrationSyncMode.Atlas
            : LustrationSyncMode.ImageOnly;
        set
        {
            _isApplyingLustrationMode = true;
            try
            {
                // 两个都写：只设 true 不把另一个置 false 的话，
                // 从"图集"切回"纯图片"时界面上会两个都不亮。
                LustrationModeAtlasRadio.IsChecked = value == LustrationSyncMode.Atlas;
                LustrationModeImageRadio.IsChecked = value != LustrationSyncMode.Atlas;
            }
            finally
            {
                _isApplyingLustrationMode = false;
            }

            UpdateLustrationModeHint();
        }
    }

    private void LustrationModeRadio_Checked(object sender, RoutedEventArgs e)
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
            ? "只有合集（同组两张以上）会打成图集，单张素材仍然是普通贴图。目标工程需要 Paper2D（引擎默认已启用）。"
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

    // ── 窗口 → 面板：工作台项目 ────────────────────────────────────
    //
    // 有两个东西在存项目：一个**隐藏的 ComboBox**（存 Tag，代码按它取值）和
    // 一排给人看的卡片。所以这里的接口是"两个一起管"，而不是让人各管各的。

    /// <summary>清空项目列表（隐藏的下拉与卡片列表一起）。填之前先调它。</summary>
    public void BeginProjectOptions()
    {
        UnrealSyncProjectComboBox.Items.Clear();
        UnrealSyncProjectCardsGridView.Items.Clear();
    }

    /// <summary>
    /// 加一个工作台项目。<paramref name="card"/> 由窗口造（卡片内容归窗口的业务），
    /// 面板只负责往里放。
    /// </summary>
    public void AddProjectOption(string? folderName, string displayName, UIElement? card)
    {
        UnrealSyncProjectComboBox.Items.Add(new ComboBoxItem
        {
            Content = displayName,
            Tag = folderName
        });

        if (card is not null)
        {
            UnrealSyncProjectCardsGridView.Items.Add(card);
        }
    }

    /// <summary>当前选中的项目目录名；没选就是 null。</summary>
    public string? SelectedProjectTag =>
        (UnrealSyncProjectComboBox.SelectedItem as ComboBoxItem)?.Tag as string;

    /// <summary>按目录名选中项目。找不到就保持原样，返回 false。</summary>
    public bool SelectProjectByTag(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return false;
        }

        foreach (var item in UnrealSyncProjectComboBox.Items)
        {
            if (item is ComboBoxItem comboItem &&
                string.Equals(comboItem.Tag as string, folderName, StringComparison.OrdinalIgnoreCase))
            {
                UnrealSyncProjectComboBox.SelectedItem = comboItem;
                return true;
            }
        }

        return false;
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
    // 引擎 / 工程那两个"选择"处理函数已经不在这里了 ——
    // 它们跟着那两块一起搬进了检测层（检测层发 ReplaceRequested，这里再转发出去）。

    private void UnrealSyncProjectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ProjectSelectionChanged?.Invoke(this, EventArgs.Empty);

    private void CheckUnrealSyncButton_Click(object sender, RoutedEventArgs e) =>
        CheckRequested?.Invoke(this, EventArgs.Empty);

    private void RunFullUnrealSyncButton_Click(object sender, RoutedEventArgs e) =>
        FullSyncRequested?.Invoke(this, EventArgs.Empty);

    private void RunUnrealSyncButton_Click(object sender, RoutedEventArgs e) =>
        SyncRequested?.Invoke(this, EventArgs.Empty);
}
