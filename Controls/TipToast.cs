using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;

namespace GalExcleTools.Controls;

/// <summary>
/// 提示等级。刻意不复用 <c>InfoBarSeverity</c>：这个文件要能整体搬到别的项目，
/// 少一个对 WinUI 具体控件类型的依赖，就少一处要跟着改的地方。
/// </summary>
internal enum TipToastSeverity
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>
/// 顶部居中的轻提示（toast）。
///
/// 【为什么是「单文件、无 XAML」】
/// 目标就是「一个地方改好，拷到别的项目还能用」。UserControl 得配 .xaml + x:Class +
/// csproj 里的 Page 项，换个项目要同步改命名空间、资源字典、工程文件 ——
/// 复制成本比重写还高。这里整个视觉树都在代码里搭，而且**不引用任何 ThemeResource**：
/// 拷走这一个文件、改掉 namespace 就能跑，长相不随目标项目的主题资源漂移。
///
/// 【用法】
///   TipToast.Attach(RootGrid);                                   // 每个窗口一次（第二个窗口也调）
///   TipToast.Show(TipToastSeverity.Warning, "标题", "说明文字");
///   TipToast.Show(TipToastSeverity.Error, "失败", ex.Message, TimeSpan.FromSeconds(6));
///   // 多窗口：让提示落在自己窗口里，传 owner（任意一个窗口内的元素）
///   TipToast.ShowPersistent(TipToastSeverity.Info, "正在移动", "…", owner: this);
///
/// 【配色（用户 2026-11-04 定）】
///   普通 / 成功 → 白字；警告 → 黄字；报错 → 红字。
///   背景统一是深色半透明块 —— 深浅两套主题下都读得清，不用为两套主题各写一份。
/// </summary>
internal static class TipToast
{
    /// <summary>屏幕上同时最多几条。超出时挤掉最旧的那条（报错优先保留，见 <see cref="Trim"/>）。</summary>
    private const int MaxVisible = 2;

    /// <summary>
    /// 距窗口顶端的距离。参考 AX 工具箱那个提示：上沿大约落在顶端往下 30px，
    /// 也就是**贴着标题栏下沿**，而不是躲进内容区里。
    /// </summary>
    private const double TopMargin = 28;
    private const double CornerRadiusValue = 8;

    private static readonly List<ToastEntry> Live = new();
    /// <summary>
    /// 挂过的宿主：一层 = 一个窗口。
    ///
    /// 【为什么不是单个宿主】源文件区能拆出独立窗口（2026-12-01 双屏用）——
    /// 在第二个窗口里点「移动到此处」，提示要是飘到另一个屏幕上，人根本看不见。
    /// 现在按窗口各挂一层，<c>Show</c> 传 owner 就能落到对应的那个窗口。
    /// 不传 owner 的老调用仍落到第一个挂的宿主（主窗口）。
    /// </summary>
    private static readonly List<(Panel Layer, StackPanel Host)> Hosts = new();

    /// <summary>
    /// 把提示层挂到某个容器上（一般就是窗口根 Grid）。**每个窗口调一次**。
    /// 重复对同一个容器调用是安全的：已经挂过就直接返回。
    /// </summary>
    public static void Attach(Panel layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (Hosts.Any(item => ReferenceEquals(item.Layer, layer)))
        {
            return;
        }

        var host = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, TopMargin, 0, 0),
            Spacing = 8,
            MaxWidth = 720,
            // 容器不吃点击：提示是"看"的，挡在页面上会拦住下面的按钮。
            IsHitTestVisible = false
        };

        // ⚠️ 从**第 0 行**开始跨行，配上面那个 28px 边距 —— 让提示贴住标题栏下沿。
        //
        // 2026-11-04 试过挂第 1 行（内容区），结果整体低了 48px（标题栏高度），
        // 用户一眼看出"太下方"：AX 那个 TeachingTip 是没有 Target 的，
        // 它相对**窗口**定位，不认同内容区的排版。
        // 这里同理：`IsHitTestVisible=false`，压在标题栏上也不会挡住拖动和按钮。
        if (layer is Grid grid && grid.RowDefinitions.Count > 1)
        {
            Grid.SetRow(host, 0);
            Grid.SetRowSpan(host, grid.RowDefinitions.Count);
        }

        // UWP/WinUI 里 Canvas.ZIndex 对任意 Panel 的子元素都生效，不限于 Canvas。
        Canvas.SetZIndex(host, 9000);
        layer.Children.Add(host);
        Hosts.Add((layer, host));
    }

    /// <summary>
    /// 挑一个宿主：给了 owner 就按**同一个 XamlRoot**（同一个窗口）找，否则用主窗口那个。
    /// 找不到对应的就退回主窗口 —— 提示掉到隔壁屏也比彻底没有强。
    /// </summary>
    private static StackPanel? ResolveHost(FrameworkElement? owner)
    {
        if (Hosts.Count == 0)
        {
            return null;
        }

        if (owner?.XamlRoot is { } root)
        {
            foreach (var (_, host) in Hosts)
            {
                if (ReferenceEquals(host.XamlRoot, root))
                {
                    return host;
                }
            }
        }

        return Hosts[0].Host;
    }

    /// <summary>
    /// 拆掉某个窗口的提示层（窗口关掉时调）。
    ///
    /// 【为什么必须调】宿主是静态表里的引用：窗口关了不摘，那张表会越攒越长，
    /// 里面还挂着已经死掉的 XamlRoot。顺手把住在这个宿主里的提示一起收掉，
    /// 免得它们在没人看的树里等到超时。
    /// </summary>
    public static void Detach(Panel layer)
    {
        ArgumentNullException.ThrowIfNull(layer);

        var index = Hosts.FindIndex(item => ReferenceEquals(item.Layer, layer));
        if (index < 0)
        {
            return;
        }

        var host = Hosts[index].Host;
        foreach (var entry in Live.Where(item => ReferenceEquals(item.Host, host)).ToArray())
        {
            Dismiss(entry, immediate: true);
        }

        layer.Children.Remove(host);
        Hosts.RemoveAt(index);
    }

    /// <summary>弹一条提示。可以从任意线程调用。</summary>
    /// <param name="owner">
    /// 想让它出现在哪个窗口里（传窗口里的任意元素）。不传 = 主窗口。
    /// </param>
    public static void Show(
        TipToastSeverity severity,
        string title,
        string? message = null,
        TimeSpan? duration = null,
        FrameworkElement? owner = null)
    {
        ShowCore(severity, title, message, duration, persistent: false, owner);
    }

    /// <summary>
    /// 弹一条**常驻**提示：不自动消失，等你显式关掉。
    ///
    /// 【什么时候用】用户 2026-12-01：「需要给 tips 组件加一个常驻状态模式，
    /// 一直显示正在移动-谁谁谁」—— 拖着一个东西等目标的时候，界面必须一直告诉他
    /// "我在等什么"，不能三秒就没了。
    ///
    /// 【返回值】拿它去调 <see cref="DismissHandle"/> 关掉。
    /// 句柄是**幂等**的：重复关不会炸，提前关也不会留下幽灵提示。
    /// </summary>
    /// <param name="owner">想让它出现在哪个窗口里（传窗口里的任意元素）。不传 = 主窗口。</param>
    public static TipToastHandle ShowPersistent(
        TipToastSeverity severity,
        string title,
        string? message = null,
        FrameworkElement? owner = null)
    {
        return ShowCore(severity, title, message, duration: null, persistent: true, owner)
            ?? TipToastHandle.None;
    }

    /// <summary>关掉一条常驻提示。句柄已失效时什么也不做（幂等）。</summary>
    public static void DismissHandle(TipToastHandle? handle)
    {
        if (handle is null || !handle.IsValid)
        {
            return;
        }

        var host = handle.Entry?.Host;
        if (host is null || host.DispatcherQueue is not { } dispatcher)
        {
            handle.IsValid = false;
            return;
        }

        if (!dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => DismissHandle(handle));
            return;
        }

        handle.IsValid = false;
        if (handle.Entry is { } entry && !entry.Removed)
        {
            entry.Timer?.Stop();
            Dismiss(entry);
        }
    }

    /// <summary>
    /// 改一条**常驻**提示的文案（不重建、不闪）。
    ///
    /// 【为什么需要它】多选提示要随选中数实时变（「已选中 3 项」→「已选中 4 项」）。
    /// 关掉再新建会闪一下、还会打断入场动画 —— 直接改 TextBlock.Text 最干净。
    /// 句柄失效或条目已移除时什么也不做。
    /// </summary>
    public static void UpdateHandle(TipToastHandle? handle, string title, string? message = null)
    {
        if (handle is not { IsValid: true, Entry: { } entry } || entry.Removed)
        {
            return;
        }

        var host = handle.Entry?.Host;
        if (host?.DispatcherQueue is not { } dispatcher)
        {
            return;
        }

        if (!dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => UpdateHandle(handle, title, message));
            return;
        }

        entry.TitleBlock.Text = string.IsNullOrWhiteSpace(title) ? message ?? string.Empty : title;

        var showMessage = !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(message);
        entry.MessageBlock.Text = message ?? string.Empty;
        entry.MessageBlock.Visibility = showMessage ? Visibility.Visible : Visibility.Collapsed;
    }

    private static TipToastHandle? ShowCore(
        TipToastSeverity severity,
        string title,
        string? message,
        TimeSpan? duration,
        bool persistent,
        FrameworkElement? owner)
    {
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        var host = ResolveHost(owner);
        if (host is null)
        {
            // 没 Attach 就当没这回事：提示丢了不影响主流程（日志那边另有记录）。
            return null;
        }

        var dispatcher = host.DispatcherQueue;
        if (dispatcher is null)
        {
            return null;
        }

        if (!dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => ShowCore(severity, title, message, duration, persistent, owner));
            return null;
        }

        Trim(host);

        var root = BuildToast(
            severity,
            title,
            message,
            out var transform,
            out var titleBlock,
            out var messageBlock);
        var entry = new ToastEntry(host, root, titleBlock, messageBlock) { IsPersistent = persistent };
        host.Children.Add(root);
        Live.Add(entry);

        Play(transform, root);

        if (persistent)
        {
            // 常驻：不挂定时器，等 DismissHandle 来收。
            // 但没有定时器的条目永远不过期，所以 Trim 的优先级要把它排到最后
            //（见 Trim 里对 IsPersistent 的处理）——
            // 否则一堆普通提示会把它挤掉，用户就看不到"在等什么"了。
            return new TipToastHandle(entry);
        }

        var timer = dispatcher.CreateTimer();
        timer.Interval = duration ?? DefaultDuration(severity);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Dismiss(entry);
        };
        entry.Timer = timer;
        timer.Start();
        return new TipToastHandle(entry);
    }

    /// <summary>立刻清掉所有提示（切页面、退出前收尾用）。</summary>
    public static void Clear()
    {
        foreach (var entry in Live.ToArray())
        {
            Dismiss(entry, immediate: true);
        }
    }

    // ------------------------------------------------------------------
    // 内部实现
    // ------------------------------------------------------------------

    /// <summary>
    /// 一条提示的内部状态。
    ///
    /// 【为什么是 internal 而不是 private】<see cref="TipToastHandle"/> 是 public 的
    /// （调用方要拿着它去关），它的构造参数和属性必须**至少同样可见** ——
    /// 用 private 会报 CS0051 / CS0053（可访问性不一致）。
    /// 这里没有把句柄降成 internal，是因为别的项目/控件可能也要用这个组件。
    /// </summary>
    internal sealed class ToastEntry(
        StackPanel host,
        Border root,
        TextBlock titleBlock,
        TextBlock messageBlock)
    {
        /// <summary>这条提示住在哪个窗口的宿主里（关的时候要用它摘孩子）。</summary>
        public StackPanel Host { get; } = host;

        public Border Root { get; } = root;

        /// <summary>标题行：常驻提示改文案时直接改它的 Text。</summary>
        public TextBlock TitleBlock { get; } = titleBlock;

        /// <summary>副标题行（可能 Collapsed）。</summary>
        public TextBlock MessageBlock { get; } = messageBlock;
        public DispatcherQueueTimer? Timer { get; set; }
        public bool Removed { get; set; }

        /// <summary>常驻条目：不自动消失，只能由句柄关掉。</summary>
        public bool IsPersistent { get; init; }
    }

    /// <summary>
    /// 关闭常驻提示用的句柄。
    ///
    /// 【为什么不让调用方留着 Border】那是实现细节，将来换 UI 结构就断。
    /// 句柄只保证"能把它关掉"这一件事，并且**幂等** ——
    /// 拖拽这种场景可能因为取消、重入、页面切走而多次关闭，报错反而更麻烦。
    /// </summary>
    public sealed class TipToastHandle
    {
        internal static readonly TipToastHandle None = new(entry: null) { IsValid = false };

        internal TipToastHandle(ToastEntry? entry)
        {
            Entry = entry;
        }

        internal ToastEntry? Entry { get; }

        internal bool IsValid { get; set; } = true;
    }

    /// <summary>
    /// 超出上限时挤掉一条。
    ///
    /// 优先级：先挤**普通提示里最旧的**，再挤报错，**最后才考虑常驻提示** ——
    /// 报错往往才是用户要看的那条；常驻提示（比如"正在移动 xxx"）是当前操作的
    /// 状态指示，被挤掉会让人以为操作没在进行。
    /// 实在只剩常驻的，也挤掉最旧的 —— 总比堆满屏幕强。
    /// </summary>
    private static void Trim(StackPanel host)
    {
        // 只看**这个窗口**里的条目：主窗口堆着两条不该把独立窗口那条挤掉。
        bool InHost(ToastEntry item) => ReferenceEquals(item.Host, host);

        while (Live.Where(InHost).Count() >= MaxVisible)
        {
            var victim =
                Live.Find(item => InHost(item) && !item.Removed && !item.IsPersistent && item.Root.Tag as string != "error")
                ?? Live.Find(item => InHost(item) && !item.Removed && item.Root.Tag as string != "error")
                ?? Live.Find(item => InHost(item) && !item.Removed && !item.IsPersistent)
                ?? Live.Find(item => InHost(item) && !item.Removed);
            if (victim is null)
            {
                break;
            }

            Dismiss(victim, immediate: true);
        }
    }

    private static Border BuildToast(
        TipToastSeverity severity,
        string title,
        string? message,
        out ScaleTransform transform,
        out TextBlock titleBlock,
        out TextBlock messageBlock)
    {
        var titleColor = severity switch
        {
            TipToastSeverity.Warning => Color.FromArgb(0xFF, 0xFF, 0xD1, 0x66), // 黄
            TipToastSeverity.Error => Color.FromArgb(0xFF, 0xFF, 0x7B, 0x7B),   // 红
            _ => Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)                         // 白（普通 / 成功）
        };

        var content = new StackPanel { Spacing = 2 };
        titleBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? message : title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(titleColor)
        };
        content.Children.Add(titleBlock);

        // 副标题总是建出来（空时 Collapsed）：常驻提示要靠 UpdateHandle 改它，
        // 建不建取决于初始文案的话，之后就没法从"无副标题"变成"有副标题"。
        messageBlock = new TextBlock
        {
            Text = message ?? string.Empty,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 3,
            Foreground = new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)),
            Visibility = !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(message)
                ? Visibility.Visible
                : Visibility.Collapsed
        };
        content.Children.Add(messageBlock);

        // 入场**只有淡入 + 极轻微放大**，没有位移 —— 照 WinUI TeachingTip 的默认观感
        // （AX 工具箱那个提示就是 TeachingTip）。原先自己加的"从上滑下来"是多余的，
        // 2026-11-04 用户点名去掉了。
        transform = new ScaleTransform { ScaleX = 0.94, ScaleY = 0.94 };
        var border = new Border
        {
            Child = content,
            Padding = new Thickness(16, 10, 16, 10),
            CornerRadius = new CornerRadius(CornerRadiusValue),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1F, 0x1F, 0x1F)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Opacity = 0,
            // 从正上方那一点放大，看起来像"从顶上浮现"，而不是从中心胀开。
            RenderTransformOrigin = new Point(0.5, 0),
            RenderTransform = transform,
            Tag = severity == TipToastSeverity.Error ? "error" : null
        };

        return border;
    }

    private static void Play(ScaleTransform transform, Border root)
    {
        // 先把不透明度落到 1 再起动画：动画里 From=0 会盖住它。
        // 万一 Storyboard 因故没跑起来（目标不在树里等），提示至少"看得见"，
        // 而不是留一个 Opacity=0 的隐形块在那 —— 那种 bug 排查起来最费劲。
        root.Opacity = 1;

        var duration = new Duration(TimeSpan.FromMilliseconds(200));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, root);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var growX = new DoubleAnimation { From = 0.94, To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(growX, transform);
        Storyboard.SetTargetProperty(growX, "ScaleX");

        var growY = new DoubleAnimation { From = 0.94, To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(growY, transform);
        Storyboard.SetTargetProperty(growY, "ScaleY");

        var storyboard = new Storyboard();
        storyboard.Children.Add(fade);
        storyboard.Children.Add(growX);
        storyboard.Children.Add(growY);

        try
        {
            storyboard.Begin();
        }
        catch (Exception)
        {
            // 动画失败不影响功能：已经 Opacity=1，缩放落回 1，静态显示。
            transform.ScaleX = 1;
            transform.ScaleY = 1;
        }
    }

    private static void Dismiss(ToastEntry entry, bool immediate = false)
    {
        if (entry.Removed)
        {
            return;
        }

        entry.Removed = true;
        entry.Timer?.Stop();
        Live.Remove(entry);

        var host = entry.Host;

        if (immediate)
        {
            host.Children.Remove(entry.Root);
            return;
        }

        var fade = new DoubleAnimation
        {
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(120))
        };
        Storyboard.SetTarget(fade, entry.Root);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var storyboard = new Storyboard();
        storyboard.Children.Add(fade);
        // 动画走完再摘：直接从树里删会让退场变成"啪一下没了"。
        storyboard.Completed += (_, _) => host.Children.Remove(entry.Root);

        try
        {
            storyboard.Begin();
        }
        catch (Exception)
        {
            // 退场动画失败也必须摘掉，否则这条提示会永远挂在屏幕上。
            host.Children.Remove(entry.Root);
        }
    }

    private static TimeSpan DefaultDuration(TipToastSeverity severity) => severity switch
    {
        TipToastSeverity.Error => TimeSpan.FromSeconds(5),
        TipToastSeverity.Warning => TimeSpan.FromSeconds(3.2),
        _ => TimeSpan.FromSeconds(2.6)
    };
}
