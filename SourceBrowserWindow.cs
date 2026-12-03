using System;
using System.Runtime.InteropServices;
using GalExcleTools.Controls;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace GalExcleTools;

/// <summary>
/// 源文件区的独立窗口 —— 给双屏用：一屏主窗口（素材区），一屏这个。
///
/// 【为什么是"同进程多窗口"而不是"双开程序"】
/// 用户 2026-12-01：「我是有两个屏的」。双开两个 exe 会让它们各自持有一份状态，
/// 而项目下的 <c>Tools/*.json</c> 全是**全量写入** —— 谁后写谁覆盖，
/// A 窗口改的素材名会被 B 窗口的旧副本悄悄盖掉，<c>last-view.json</c> 还会互相打架。
/// 同一个进程里开第二个 Window 就没有这个问题：共享同一份内存状态。
///
/// 【它只管源文件区】左栏导航属于主窗口的壳。这个窗口不换分区，
/// 要换回主窗口 —— 正好符合"一个分区 = 一个工作台"的分法。
/// </summary>
internal sealed class SourceBrowserWindow
{
    private readonly Window _window;
    private readonly SourceBrowserView _view;
    private bool _closed;

    /// <param name="startRelativePath">
    /// 从哪一层开始（相对 <c>Assets/源文件</c>）。传主窗口当前停的那层 ——
    /// 拆出去的时候人正看着某个目录，新窗口要是回到根目录，等于白拆。
    /// </param>
    /// <param name="onClosed">窗口关掉时回调（主窗口据此把「已分离」换回内容）。</param>
    /// <param name="onNavigated">
    /// 用户在**这个窗口里**换了目录。主窗口拿它更新分区记忆 ——
    /// 不然在这个窗口走了一圈，回到主窗口还是老位置（2026-12-03）。
    /// </param>
    public SourceBrowserWindow(
        string projectRootPath,
        string? startRelativePath = null,
        Action? onClosed = null,
        Action<string>? onNavigated = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRootPath);

        _view = new SourceBrowserView();

        // 每次换层都回报：主窗口靠它写 last-view.json。
        if (onNavigated is not null)
        {
            _view.NavigationChanged += (_, _) => onNavigated(_view.RelativePath);
        }

        // 独立窗口铺那张壁纸；上面盖 50% 黑压暗，卡片和字才看得清。
        // 主窗口内嵌时用的是主窗口自己的背景，这块不参与。
        var root = new Grid
        {
            Background = new ImageBrush
            {
                ImageSource = new BitmapImage(
                    new Uri("ms-appx:///Assets/SeparatedPartitionBackground.png")),
                Stretch = Stretch.UniformToFill
            },
            Children =
            {
                new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x80, 0, 0, 0))
                },
                _view
            }
        };

        // 提示层：这个窗口也挂一份，不然在这儿点「移动到此处」的提示会飘到
        // 另一个屏的主窗口上去（用户 2026-12-02 要求改）。
        TipToast.Attach(root);
        _window = new Window
        {
            Title = "源文件区（独立窗口）",
            Content = root
        };

        // 文件选择器（比如"用 PS 打开"第一次要选 exe）要靠窗口句柄模态到本窗口。
        _view.HostWindow = _window;

        _window.Closed += (_, _) =>
        {
            _closed = true;
            // 常驻提示挂在窗口上的：这个窗口没了就得把宿主和里面的提示一起摘掉。
            _view.ResetTransientState();
            TipToast.Detach(root);
            // 主窗口那边据此把「已分离」的提示换回内容。
            onClosed?.Invoke();
        };

        // 打开就放在主窗口右边一点，方便拖到第二个屏上。
        TryPlaceOnSecondaryScreen();

        _view.Load(projectRootPath, startRelativePath);
        _window.Activate();
    }

    /// <summary>窗口是不是已经关掉了 —— 关了就得重新 new 一个。</summary>
    public bool IsClosed => _closed;

    /// <summary>用户又点了一次入口：把已有窗口提到前面，不重复开。</summary>
    public void BringToFront()    {
        if (_closed)
        {
            return;
        }

        _window.Activate();
    }

    /// <summary>主窗口关了，这个窗口也得跟着关，否则进程退不掉。</summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _window.Close();
        _closed = true;
    }

    private void TryPlaceOnSecondaryScreen()
    {
        try
        {
            var appWindow = _window.AppWindow;
            if (appWindow is null)
            {
                return;
            }

            var displays = DisplayArea.FindAll();
            // 有第二个屏就放第二个屏，没有就居中在第一个屏。
            var target = displays.Count > 1 ? displays[1] : DisplayArea.GetFromWindowId(
                appWindow.Id,
                DisplayAreaFallback.Primary);

            if (target is null)
            {
                return;
            }

            var work = target.WorkArea;
            var width = Math.Min(1280, Math.Max(720, work.Width - 160));
            var height = Math.Min(900, Math.Max(520, work.Height - 160));

            appWindow.MoveAndResize(new RectInt32(
                work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2,
                width,
                height));
        }
        catch (Exception)
        {
            // 摆不下就用系统默认位置 —— 摆设失败不该拦住窗口打开。
        }
    }
}
