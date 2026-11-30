using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GalExcleTools.Views;

/// <summary>
/// 卡片外壳的**唯一出处**：两种变体的尺寸、内边距、圆角、描边、字号。
///
/// 【口径来自隔壁零境工具箱（CrossingVoidZDTool）】用户 2026-10-17 定的：
///   · 卡片**就是 Button 自己**，别再套一层 Border —— Button 的内容对齐默认居中不拉伸，
///     套进去那层 Border 只有一行字那么高，卡框的高度落不到内容上；
///   · **底色不要自己设** —— 悬停 / 按下由系统状态色换亮一档、过渡自然；自己铺不透明底
///     会在悬停那一刻被顶掉，卡片反而闪一下；
///   · 描边圆角照零境：1px <c>CardStrokeColorDefaultBrush</c> + 圆角 8 + 内边距 20,0。
///
/// 【两种变体，只用这两种】
///   · <see cref="CreateFlatCard"/>：280×76 小扁平卡（纯文字 / 图标+文字）；
///   · <see cref="CreateImageCard"/>：190×220 带缩略图卡（背景图 / 立绘 / 角色卡）。
/// 迁移时一律换成这两个入口，别在页面里再写死尺寸、圆角、颜色。
/// </summary>
internal static class CardShell
{
    /// <summary>
    /// 扁卡的默认宽度。**优先用 <see cref="ComputeFlatCardWidth"/> 按可用宽度算**，
    /// 这个常量只在拿不到宽度时兜底。
    ///
    /// 2026-11-30：先是从 280 收到 220（为了让一行放下 5 个），
    /// 结果在更宽的窗口里 5 张填不满、右边留一大片空白 —— 用户「有点奇怪」。
    /// 写死宽度治不了这个：不同分辨率/缩放/窗口宽度下可用宽度差很多。
    /// </summary>
    public const double FlatCardWidth = 220;
    public const double FlatCardHeight = 76;
    public const double ImageCardWidth = 190;
    public const double ImageCardHeight = 220;

    /// <summary>背景图卡的默认尺寸：**严格 16:9**（272×153）。
    /// 用户 2026-11-24：改成按可用宽度排 5 列 —— 实际尺寸由调用方算好传进来，
    /// 这两个常量只作为「算不出来时」的兜底。</summary>
    public const double BackgroundCardWidth = 272;
    public const double BackgroundCardHeight = 153;

    /// <summary>卡片间距（零境用 12；卡片自身不带外边距时靠 ItemsWrapGrid 的 ItemWidth 排）。</summary>
    public const double CardGap = 12;

    public const double TitleFontSize = 16;
    public const double SubtitleFontSize = 12;

    private const double CardCornerRadius = 8;
    private const double CardBorderThickness = 1;
    private const double FlatCardPaddingX = 20;

    /// <summary>280×76 小扁平卡：内容横向靠左、纵向居中。</summary>
    public static Button CreateFlatCard(object? tag = null, UIElement? content = null)
    {
        return CreateCardShell(FlatCardWidth, FlatCardHeight, new Thickness(FlatCardPaddingX, 0, FlatCardPaddingX, 0), tag, content);
    }

    /// <summary>指定宽度的扁卡（分类卡按可用宽度算出来的宽度用它）。</summary>
    public static Button CreateFlatCard(object? tag, UIElement? content, double width)
    {
        var safeWidth = double.IsNaN(width) || width <= 0 ? FlatCardWidth : width;
        return CreateCardShell(safeWidth, FlatCardHeight, new Thickness(FlatCardPaddingX, 0, FlatCardPaddingX, 0), tag, content);
    }

    /// <summary>
    /// 按可用宽度算「一行正好 N 个」的扁卡宽度。
    ///
    /// 【为什么不写死】用户 2026-11-30：先是嫌卡片太大要一行 5 个，
    /// 写死 220 之后在宽窗口里 5 张又填不满、右边留一大片空白 ——「有点奇怪」。
    /// 可用宽度随分辨率/缩放/窗口宽度变，只有按它算才既「5 个」又「铺满」。
    /// </summary>
    /// <param name="availableWidth">卡片区的可用宽度（已经扣掉滚动条之前的值）。</param>
    /// <param name="columns">目标列数。</param>
    /// <param name="minWidth">下限，窗口很窄时别把卡压成一条。</param>
    public static double ComputeFlatCardWidth(double availableWidth, int columns = 5, double minWidth = 180)
    {
        if (double.IsNaN(availableWidth) || availableWidth <= 0)
        {
            return FlatCardWidth;
        }

        // 每张卡自带 CardGap 的右边距，换行是按「卡宽 + 边距」算的。
        // 再留一点余量：取整误差 + 滚动条占位，不扣的话"刚好整除"会把第 N+1 张挤到下一行。
        const double wrapSlack = 24;
        var usable = availableWidth - wrapSlack;
        var width = Math.Floor(usable / Math.Max(1, columns)) - CardGap;
        return Math.Max(minWidth, width);
    }

    /// <summary>190×220 带缩略图卡。</summary>
    public static Button CreateImageCard(object? tag = null, UIElement? content = null)
    {
        var button = CreateCardShell(ImageCardWidth, ImageCardHeight, new Thickness(12), tag, content);
        // 卡片样式默认 HorizontalContentAlignment=Left；带图卡的内容（图 + 居中文件名）
        // 需要撑满内容区才能左右对称，否则整块会贴在左边、右边留一大截（2026-11-24 用户截图）。
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return button;
    }

    /// <summary>背景图卡：**16:9**（默认 272×153）、内边距 8（图要占满，别留大白边）。</summary>
    public static Button CreateBackgroundCard(object? tag = null, UIElement? content = null)
    {
        return CreateBackgroundCard(BackgroundCardWidth, BackgroundCardHeight, tag, content);
    }

    /// <summary>
    /// 指定尺寸的背景图卡。用户 2026-11-24 要求「标准屏幕上排 5 列」——
    /// 列宽得随窗口宽度算（见 <c>FillAssetBrowserWithBackgroundsAsync</c>），
    /// 所以尺寸不能再写死在这里。高宽比由调用方保证 16:9。
    /// </summary>
    public static Button CreateBackgroundCard(double width, double height, object? tag, UIElement? content)
    {
        return CreateCardShell(width, height, new Thickness(8), tag, content);
    }

    /// <summary>
    /// 造一张卡片外壳：Button 形态、固定尺寸、圆角 8、1px 主题描边、**不设底色**。
    /// </summary>
    public static Button CreateCardShell(
        double width,
        double height,
        Thickness padding,
        object? tag = null,
        UIElement? content = null,
        bool canDrag = false)
    {
        var button = new Button
        {
            Width = width,
            Height = height,
            Padding = padding,
            Margin = new Thickness(0, 0, CardGap, CardGap),
            HorizontalAlignment = HorizontalAlignment.Left,
            Tag = tag,
            // CanDrag = true：框架会把"按住后移动"识别成拖拽手势（自己写重排要用），
            // 而"按住不动再松手"仍然是点击 —— 不需要长按阈值那套。
            CanDrag = canDrag
        };

        // 外观走 App 级样式（和零境同构：描边 / 圆角 / 对齐都在 XAML 里用 {ThemeResource} 定）。
        // ⚠️ 这里**只取 Style，不取画笔**：代码里 Application.Current.Resources[…] 拿到的是
        // **应用级主题**那套画笔，而本工具的夜间模式切的是元素的 RequestedTheme ——
        // 代码取画笔就会拿错（用户 2026-10-17 报的"黑底黑字"就是这个）。
        if (Application.Current?.Resources is { } resources &&
            resources.TryGetValue("CardButtonStyle", out var style) &&
            style is Style cardStyle)
        {
            button.Style = cardStyle;
        }

        if (content is not null)
        {
            button.Content = content;
        }

        return button;
    }

    /// <summary>
    /// 卡片主标题（默认 16 SemiBold、超长省略）。
    /// <paramref name="color"/> 传 null 就继承主题前景色 —— 角色卡用它上角色主题色。
    /// <paramref name="fontSize"/> 给缩小的卡用（背景图排 5 列后卡变窄，16 号字会挤掉太多画面）。
    /// </summary>
    public static TextBlock CreateTitle(string text, Windows.UI.Color? color = null, double fontSize = TitleFontSize)
    {
        var title = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };

        if (color is { } value)
        {
            title.Foreground = new SolidColorBrush(value);
        }

        return title;
    }

    /// <summary>卡片副标题 / 说明。用**不透明度**压暗，而不是取主题画笔 ——
    /// 见上面那段说明：代码里取画笔不跟夜间模式，继承主文字色 + 降透明度才是主题安全的。</summary>
    public static TextBlock CreateSubtitle(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = SubtitleFontSize,
            Opacity = 0.72,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
    }

    /// <summary>
    /// 主题画笔按 key 取（和零境一个规矩：**不自造颜色**，能用系统主题键就用）。
    /// 取不到返回 null —— 保持控件默认外观，绝不写死一个灰色顶上去。
    /// </summary>
}
