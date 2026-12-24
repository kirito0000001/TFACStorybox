using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Controls;

/// <summary>
/// 整行按钮：左边一个标签、右边一个值，整行可点（点了弹窗改）。
///
/// 【可移植】这个文件**不依赖任何 App.xaml 资源键**：
/// 布局与视觉都在控件内部搭，取的是 WinUI 自带的系统画笔
/// （CardStrokeColorDefaultBrush），因此可以直接拷到别的 WinUI 3 项目里用。
/// 之前那版依赖 App.xaml 的 CharacterSettingButtonStyle / SettingRowButtonDisabledStyle，
/// 换个项目就找不到样式 —— 这正是被要求重做的原因。
///
/// 【用法】
/// <code>
/// &lt;controls:SettingRowButton x:Name="NameRow" Label="名称" Click="..." /&gt;
/// </code>
/// 代码里改内容：<c>NameRow.Value = "神秘少女";</c>
/// 只读状态：<c>NameRow.IsReadOnly = true;</c>
/// </summary>
/// <remarks>
/// <para><b>Value 的写法规矩</b>（加新行前先看这一段，别再把「（未设置）」甩到动作行上）：</para>
/// <list type="bullet">
/// <item>
/// <b>动作行的值写「状态 / 后果 / 下一步」，不能留空。</b>
/// 空值会被控件显示成「（未设置）」—— 那是**数据行**缺值时的兜底，不是动作行的文案。
/// </item>
/// <item>
/// <b>有状态的动作：</b>没做写「未检查 / 未规整 / 无初始文件」；做了写「已检查 11-09 / 已规整 11-09」；
/// 还没做但能预告目标时写「目标 −12 LUFS」。日期用 <c>MM-dd</c>，和 BGM 那边统一。
/// </item>
/// <item><b>危险动作写后果</b>：删除统一写「不可撤销」。</item>
/// <item><b>选文件类写下一步</b>：替换素材统一写「选择新文件…」。</item>
/// <item>
/// <b>重命名行写当前显示名</b>：有备注写备注，没备注退到代号（如 <c>MV00</c>），
/// **不要**写「未设置」。
/// </item>
/// <item>
/// <b>数据行的值写「当前值 + 单位」</b>：<c>1920 × 1080</c>、<c>31.0 MB</c>、<c>第 3 / 18 张</c>；
/// 只有真正缺数据时才用「—」或「（无备注）」。
/// </item>
/// <item>
/// <b>实现细节放 ToolTip，不放 Value</b>：抽音轨、转码、备份到哪这类说明写进
/// <c>ToolTipService.ToolTip</c>。值右对齐、单行省略，超过十来个汉字就会被截。
/// </item>
/// <item>
/// <b>长文本 / 列表明细不要塞 Value</b>：像背景图的「引用」列表，用独立的按钮列表
/// （左对齐、两行、省略号）一行一条，摘要再长也只是列表里的副文本；
/// 汇总行才用 Value 写短状态（如「被引用 1421 处」）。别把整句台词、整串文件名塞进 Value。
/// </item>
/// <item>
/// <b>跨分类用同一套词</b>：检查、规整、还原、不可撤销、选择新文件…。
/// </item>
/// </list>
/// <para><b>判定值的颜色规矩</b>（只给“需要用户判断对错”的值染色）：</para>
/// <list type="bullet">
/// <item><b>绿色</b> = 达标 / 正确 / 在容差内（<c>SystemFillColorSuccessBrush</c>）。</item>
/// <item><b>黄色</b> = 警告 / 偏离目标但可救 / 不影响继续使用（<c>SystemFillColorCautionBrush</c>）。</item>
/// <item><b>红色</b> = 超限 / 错误 / 必须处理（<c>SystemFillColorCriticalBrush</c>）。</item>
/// <item><b>不染色</b> = 没有判定 / 不适用 / 还没测（<see cref="ValueForeground"/> 设 null，继承主题色）。</item>
/// <item>
/// 只有**判定值**染色：日期、路径、尺寸、文件名、备注这些事实值一律不染。
/// 没有“及格线”的指标（如峰值、响度范围）只在越线时染黄/红，正常时保持主题色 ——
/// 不要为了“好看”把所有值都染绿（BGM 的响度卡就是只有综合响度会整列变绿）。
/// </item>
/// <item>同一张卡里颜色只标“需要看的那个数”，不要整屏红黄绿。</item>
/// <item>
/// 颜色走 <see cref="ValueForeground"/>，用上面三个系统画笔；**不要写死 RGB**，
/// 也不要把整行文字（Label）染色。
/// </item>
/// </list>
/// <para>
/// 示例（BGM 详情）：重命名 → 当前曲名；检查 → <c>已检查 11-09</c>；
/// 规整 → <c>目标 −12 LUFS</c> / <c>已规整 11-09</c>；
/// 还原 → <c>无初始文件</c> / <c>可还原</c>；删除 → <c>不可撤销</c>。
/// </para>
/// <para>
/// 示例（引用列表）：汇总行 Value 写 <c>1421 处</c>；下面每条用独立按钮
/// （左对齐两行：章节 · 第 n 句 / 台词摘要），不占 Value、不用右对齐。
/// </para>
/// <para>
/// <b>第二行（<see cref="Detail"/>）</b>：左侧标签下面那行小字，用来放**类型标识**或副标题
/// （文件夹 / 文件 / 资产 · WidgetBlueprint）。没有就留空、不占高度；
/// 它**不替代 Value** —— 右边那个仍然是"当前值 / 状态"。
/// 给了第二行时，第一行自动按**标题**样式显示（14px、主题色、半粗），第二行 11px / 60% ——
/// 就是「引用」列表那种"上行标题、下行小字"的层级，避免两行一样淡看不出主次。
/// </para>
/// </remarks>
public sealed class SettingRowButton : Button
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label),
        typeof(string),
        typeof(SettingRowButton),
        new PropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(string),
        typeof(SettingRowButton),
        new PropertyMetadata(string.Empty, OnContentChanged));

    /// <summary>标签下面那行小字（第二行）：类型标识 / 副标题；空着就不显示。</summary>
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail),
        typeof(string),
        typeof(SettingRowButton),
        new PropertyMetadata(string.Empty, OnContentChanged));

    /// <summary>只读 = 不可点（压暗 + 关掉命中测试）。</summary>
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly),
        typeof(bool),
        typeof(SettingRowButton),
        new PropertyMetadata(false, OnReadOnlyChanged));

    private readonly TextBlock _labelText = new()
    {
        FontSize = 12,
        Opacity = 0.72,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly TextBlock _detailText = new()
    {
        FontSize = 11,
        Opacity = 0.6,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };

    private readonly TextBlock _valueText = new()
    {
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Right,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly Border _valueSwatch = new()
    {
        Width = 48,
        Height = 22,
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };

    /// <summary>内容格：多文本模式切换时改它的行列定义（见 <see cref="ApplyMultilineLayout"/>）。</summary>
    private Grid? _contentGrid;

    /// <summary>左列：标签 + 第二行小字（类型标识）。</summary>
    private StackPanel? _labelPanel;

    /// <summary>染红之前的标签/值前景色，用于还原（危险行取消时）。</summary>
    private Brush? _labelForegroundBeforeDanger;

    private Brush? _detailForegroundBeforeDanger;

    private Brush? _valueForegroundBeforeDanger;

    public SettingRowButton()
    {
        // 整行铺满 + 与列表卡片一致的圆角描边。**不设 Background**：
        // 设了会把系统的悬停/按下状态色盖掉。
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Padding = new Thickness(12, 9, 12, 9);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);

        if (Application.Current?.Resources is { } resources &&
            resources.TryGetValue("CardStrokeColorDefaultBrush", out var brush) &&
            brush is Brush stroke)
        {
            BorderBrush = stroke;
            _valueSwatch.BorderBrush = stroke;
        }

        BuildContent();
    }

    /// <summary>左侧标签（12px，次级色）。</summary>
    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>右侧的值（15px 半粗，右对齐）。空值显示「（未设置）」。</summary>
    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>
    /// 标签下面那行小字（第二行）：类型标识 / 副标题。
    /// 留空就不显示、不占高度。**不要拿它当 Value 用** —— 右边那个才是当前值 / 状态。
    ///
    /// 【排版】就是「引用」列表那种左对齐两行按钮的排法（上行标题、下行小字），
    /// 区别是这一颗右边还带着 <see cref="Value"/>；所以左列包了一层 StackPanel。
    /// </summary>
    public string Detail
    {
        get => (string)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>
    /// 值文本的前景色：**只给判定值用**（绿=达标、黄=警告、红=超限）。
    /// 完整规矩见类注释里的「判定值的颜色规矩」；不判定时传 null 继承主题。
    /// </summary>
    public static readonly DependencyProperty ValueForegroundProperty = DependencyProperty.Register(
        nameof(ValueForeground),
        typeof(Brush),
        typeof(SettingRowButton),
        new PropertyMetadata(null, OnValueForegroundChanged));

    /// <summary>
    /// 右侧值改成一块纯色色块（代表色这类值不要显示十六进制文本）。
    /// 设了它就隐藏 <see cref="Value"/> 文本；传 null 恢复文字。
    /// </summary>
    public static readonly DependencyProperty ValueSwatchProperty = DependencyProperty.Register(
        nameof(ValueSwatch),
        typeof(Brush),
        typeof(SettingRowButton),
        new PropertyMetadata(null, OnValueSwatchChanged));

    /// <summary>只读：压暗且不可点。用于"这条信息不能改"的行。</summary>
    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>
    /// **危险操作行**：整行文字染红。用于「删除项目」这类不可撤销的动作。
    ///
    /// 和 <see cref="ValueForeground"/> 的区别：那个只染**值**、给"判定值"用
    /// （绿=达标 / 黄=警告 / 红=超限）；这一行整行都是危险动作，所以连 Label 一起染，
    /// 让人在扫一眼的时候就避开它。
    ///
    /// 颜色取主题里的 <c>SystemFillColorCriticalBrush</c>，不写死 RGB。
    /// </summary>
    public static readonly DependencyProperty IsDestructiveProperty = DependencyProperty.Register(
        nameof(IsDestructive),
        typeof(bool),
        typeof(SettingRowButton),
        new PropertyMetadata(false, OnIsDestructiveChanged));

    /// <summary>见 <see cref="IsDestructiveProperty"/>。</summary>
    public bool IsDestructive
    {
        get => (bool)GetValue(IsDestructiveProperty);
        set => SetValue(IsDestructiveProperty, value);
    }

    /// <summary>
    /// **多文本模式**：值换行显示、整行纵向排（标签在上、内容在下），并用等宽正文样式。
    ///
    /// 【什么时候用】项目介绍、制作人员、平台这类**成段文字**。
    /// 默认的「标签左 / 值右单行省略」是给短事实值用的（尺寸、日期、文件名）——
    /// 整段话塞进去会被截成一行，什么也看不见。
    ///
    /// 类注释里那条「长文本不要塞 Value」说的是不要塞进**默认模式的 Value**；
    /// 打开这个开关就是正规做法。
    /// </summary>
    public static readonly DependencyProperty MultilineProperty = DependencyProperty.Register(
        nameof(Multiline),
        typeof(bool),
        typeof(SettingRowButton),
        new PropertyMetadata(false, OnMultilineChanged));

    /// <summary>见 <see cref="MultilineProperty"/>。</summary>
    public bool Multiline
    {
        get => (bool)GetValue(MultilineProperty);
        set => SetValue(MultilineProperty, value);
    }

    /// <summary>值文本的颜色。传 null 恢复主题默认。</summary>
    public Brush? ValueForeground
    {
        get => GetValue(ValueForegroundProperty) as Brush;
        set => SetValue(ValueForegroundProperty, value);
    }

    /// <summary>右侧色块画刷；非 null 时替代文字值。</summary>
    public Brush? ValueSwatch
    {
        get => GetValue(ValueSwatchProperty) as Brush;
        set => SetValue(ValueSwatchProperty, value);
    }

    private void BuildContent()
    {
        // 左列是「标签 + 第二行小字」，右列是值 / 色块。
        // 之前标签是直接进 Grid 的；现在包一层 StackPanel 才能叠出第二行。
        var labelPanel = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        labelPanel.Children.Add(_labelText);
        labelPanel.Children.Add(_detailText);
        _labelPanel = labelPanel;

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_valueText, 1);
        Grid.SetColumn(_valueSwatch, 1);
        grid.Children.Add(labelPanel);
        grid.Children.Add(_valueText);
        grid.Children.Add(_valueSwatch);
        Content = grid;
        _contentGrid = grid;

        // 构造完成后按当前 Multiline 值落一次布局（XAML 里设了 Multiline 时，
        // 属性可能先于构造函数赋值，所以这里必须再算一遍）。
        ApplyMultilineLayout();
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SettingRowButton button)
        {
            return;
        }

        button._labelText.Text = button.Label ?? string.Empty;
        // 第二行：空串 → 收起来，不占高度（和 Value 的「（未设置）」兜底不一样，那是数据行缺值用的）。
        var detail = button.Detail ?? string.Empty;
        button._detailText.Text = detail;
        button._detailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        // 有第二行时，第一行是"标题"（名称），不是别的行那种"动作小标签"：
        // 放大、恢复主题色（不压暗）、半粗，和第二行的小字拉开层级。
        var hasDetail = !string.IsNullOrWhiteSpace(detail);
        button._labelText.FontSize = hasDetail ? 14 : 12;
        button._labelText.Opacity = hasDetail ? 1 : 0.72;
        button._labelText.FontWeight = hasDetail ? FontWeights.SemiBold : FontWeights.Normal;
        // 空值 → 「（未设置）」是数据行的缺值兜底；动作行请务必赋值（规则见类注释的 remarks）。
        button._valueText.Text = string.IsNullOrWhiteSpace(button.Value) ? "（未设置）" : button.Value;
    }

    private static void OnValueForegroundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingRowButton button)
        {
            button._valueText.Foreground = e.NewValue as Brush;
        }
    }

    private static void OnValueSwatchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SettingRowButton button)
        {
            return;
        }

        var swatch = e.NewValue as Brush;
        button._valueSwatch.Background = swatch;
        button._valueSwatch.Visibility = swatch is null ? Visibility.Collapsed : Visibility.Visible;
        button._valueText.Visibility = swatch is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void OnReadOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SettingRowButton button)
        {
            return;
        }

        // 用 Opacity 压暗而不是 IsEnabled：内容是我们自己建的 TextBlock，
        // 各自带着 Foreground/Opacity，系统对禁用按钮的处理压不灰它们 ——
        // 结果会是"看着能点、点下去没反应"。
        var readOnly = button.IsReadOnly;
        button.Opacity = readOnly ? 0.6 : 1;
        button.IsHitTestVisible = !readOnly;
        button.IsTabStop = !readOnly;
    }

    /// <summary>
    /// 多文本模式切换：改布局（横/纵）+ 改值文本的换行与对齐。
    ///
    /// 布局用「一个 Grid、两套行列定义」而不是两套控件：切换时只改
    /// RowDefinitions/ColumnDefinitions 与 Grid.Row/Column，不动视觉树。
    /// </summary>
    private static void OnMultilineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingRowButton button)
        {
            button.ApplyMultilineLayout();
        }
    }

    /// <summary>
    /// 危险行染红 / 还原。
    ///
    /// 取的是主题里的 <c>SystemFillColorCriticalBrush</c>；
    /// 万一资源缺失（控件被拿到别的项目里用），就保持原样 —— 不写死红色。
    /// </summary>
    private static void OnIsDestructiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SettingRowButton button)
        {
            return;
        }

        if (button.IsDestructive)
        {
            var danger = TryGetThemeBrush("SystemFillColorCriticalBrush");
            if (danger is null)
            {
                return;
            }

            button._labelForegroundBeforeDanger = button._labelText.Foreground;
            button._detailForegroundBeforeDanger = button._detailText.Foreground;
            button._valueForegroundBeforeDanger = button._valueText.Foreground;
            button._labelText.Foreground = danger;
            button._detailText.Foreground = danger;
            button._valueText.Foreground = danger;
            return;
        }

        button._labelText.Foreground = button._labelForegroundBeforeDanger;
        button._detailText.Foreground = button._detailForegroundBeforeDanger;
        button._valueText.Foreground = button._valueForegroundBeforeDanger;
        button._labelForegroundBeforeDanger = null;
        button._detailForegroundBeforeDanger = null;
        button._valueForegroundBeforeDanger = null;
    }

    /// <summary>按 key 取主题画刷；取不到返回 null。</summary>
    private static Brush? TryGetThemeBrush(string key)
    {
        if (Application.Current?.Resources is { } resources &&
            resources.TryGetValue(key, out var value) &&
            value is Brush brush)
        {
            return brush;
        }

        return null;
    }

    private void ApplyMultilineLayout()
    {
        var multiline = Multiline;

        // 值文本：单行省略 ↔ 整段换行
        _valueText.TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _valueText.TextTrimming = multiline ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        _valueText.TextAlignment = multiline ? TextAlignment.Left : TextAlignment.Right;
        _valueText.HorizontalAlignment = multiline ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        _valueText.VerticalAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center;
        _valueText.FontWeight = multiline ? FontWeights.Normal : FontWeights.SemiBold;
        // ⚠️ 成段文字用正文行高，单行时**必须回到 0**。
        // LineHeight 不接受 double.NaN（默认值就是 0 = 自动行高），
        // 给 NaN 会在构造每个 SettingRowButton 时抛 XamlParseException。
        _valueText.LineHeight = multiline ? 20 : 0;

        if (_contentGrid is null)
        {
            return;
        }

        _contentGrid.ColumnDefinitions.Clear();
        _contentGrid.RowDefinitions.Clear();
        _contentGrid.ColumnSpacing = multiline ? 0 : 12;
        _contentGrid.RowSpacing = multiline ? 4 : 0;

        if (multiline)
        {
            _contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _labelPanel!.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(_labelPanel, 0);
            Grid.SetRow(_labelPanel, 0);
            Grid.SetColumn(_valueText, 0);
            Grid.SetRow(_valueText, 1);
            Grid.SetColumn(_valueSwatch, 0);
            Grid.SetRow(_valueSwatch, 1);
            return;
        }

        _contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _labelPanel!.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(_labelPanel, 0);
        Grid.SetRow(_labelPanel, 0);
        Grid.SetColumn(_valueText, 1);
        Grid.SetRow(_valueText, 0);
        Grid.SetColumn(_valueSwatch, 1);
        Grid.SetRow(_valueSwatch, 0);
    }
}
